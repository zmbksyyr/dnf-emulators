using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class AdventureStoreTests
{
    private static async Task BattlePassRecruit()
    {
        var setup=await Create("battlepass-gold-recruit",5000);
        var store=setup.Fixture.Store;
        var now=DateTimeOffset.UtcNow;
        var baseDefinition=BattlePassMissionTests.Definition();
        var definition=baseDefinition with {Schedule=new(1,int.MaxValue),
            Missions=baseDefinition.Missions.SetItem(3,new(3,1,200,60,"参加阿拉德冒险",-1))};
        store.BindBattlePassDefinition(definition,()=>now);
        var refresh=LocalBattlePassMissionRules.PlanRefresh(setup.Fixture.Account,setup.Fixture.Assets,definition,now);
        using(var write=await store.PrepareBattlePassMissionAsync(setup.Fixture.Account,setup.Fixture.Assets,refresh,default))
        {write.Commit();setup.Fixture.Account=write.ProposedAccount;setup.Fixture.Assets=write.ProposedAssets;}
        await store.ReleaseOwnerAsync(setup.Fixture.Account.OwnerGuid,default);
        var executor=new LocalAdventureExecutor(store,Rules,
            new LocalEntryExecutor(store,new LocalEntryTests.SyntheticTemplates()),()=>now);
        await using var session=new GameSession(16,executor);
        await session.SubmitAsync(new LocalLoginCommand());
        await session.SubmitAsync(new LocalSelectCommand(0));
        await session.SubmitAsync(new LocalTownSyncCommand());
        await session.SubmitAsync(new LocalTownSyncCommand());
        var handlers=LocalBattlePassModule.Routes(LocalAdventureModule.Routes(Rules),()=>definition)
            .ToDictionary(row=>row.Key.Opcode,row=>row.Value);
        var frames=new List<WirePacket>();
        var context=new RouteContext(session,(bytes,_)=>
        {frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        ushort sequence=0;
        RouteResult last=new("None",null);
        async Task Send(ushort op,byte[] body,ushort? number=null)
        {
            frames.Clear();
            var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,op,number??++sequence,body);
            last=await handlers[op].HandleAsync(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ClientToServer),context,default);
        }
        LocalAccountSnapshot Account()=>session.Snapshot.Get<LocalAccountSnapshot>()!;
        LocalAssetsSnapshot Assets()=>session.Snapshot.Get<LocalAssetsSnapshot>()!;
        int Progress()=>Account().Premium.BattlePass.MissionState.Daily.Single(row=>row.Id==3).Progress;
        WirePacket Ack()=>frames.Single(frame=>frame.Opcode==1801);
        byte[] MissionPush()=>frames.LastOrDefault(frame=>frame.Opcode==1851)?.Body
            ??throw new InvalidDataException("Missing N1851 mission projection");
        // Baseline projection mirrors the captured pre-recruit mission table.
        await Send(1800,[0]);
        var initial=MissionPush();
        Check.Equal(0,Progress());
        Check.Equal((byte)3,initial[24]);Check.Equal((byte)0,initial[28]);Check.Equal((byte)0,initial[32]);
        // The successful free eleven-recruit has no captured mission fact and pushes no N1851.
        await Send(1801,[1,0,0,0]);
        var debugAccount=Account();
        Check.True(Ack().Body[0]==1,$"Free eleven-recruit failed: {last.Outcome} {last.Detail} phase={debugAccount.Phase} "
            +$"channel={session.Snapshot.Get<LocalChannelState>()?.Kind} dungeon={session.Snapshot.Get<LocalDungeonState>()?.Phase} "
            +$"recovery={session.Snapshot.Get<LocalTownRecovery>()?.Current(debugAccount)}");
        Check.True(frames.All(frame=>frame.Opcode!=1851));
        Check.Equal(0,Progress());Check.Equal(5000L,Assets().Gold);
        // A failure while the mission update prepares rolls back the draw, wallet and progress.
        Sql(setup,"CREATE TRIGGER fail_adventure_battlepass BEFORE UPDATE ON s9a1_local_account_battle_pass BEGIN SELECT RAISE(ABORT,'adventure battle pass rollback'); END");
        await Send(1801,[2,0,0,0]);
        Check.Bytes(new byte[]{0,1,0},Ack().Body);
        Check.True(frames.All(frame=>frame.Opcode is not (1850 or 1851 or 1852)));
        Check.Equal(0,Progress());Check.Equal(5000L,Assets().Gold);
        var failedAdventure=await store.ReadAdventureAsync(Account(),false,default);
        Check.Equal(0,failedAdventure.Profile.Mercenary.GoldRecruits);
        Check.Equal(1,failedAdventure.Profile.Mercenary.Roles.Length);
        Check.Equal(10,failedAdventure.Profile.Mercenary.Capsules);
        Sql(setup,"DROP TRIGGER fail_adventure_battlepass");
        // A new sequence commits the gold debit, draw and mission progress together; the
        // existing Battle Pass projection pushes the authoritative 1851 rows only after ACK.
        await Send(1801,[2,0,0,0]);
        var successSequence=sequence;
        Check.Equal((byte)1,Ack().Body[0]);
        Check.Equal(3000L,Assets().Gold);
        Check.Equal(1,Progress());
        var pushed=MissionPush();
        Check.Equal((byte)3,pushed[24]);Check.Equal((byte)1,pushed[28]);Check.Equal((byte)1,pushed[32]);Check.Equal((byte)0,pushed[33]);
        Check.True(Account().Premium.BattlePass.MissionState.Daily.Where(row=>row.Id!=3).All(row=>row.Progress==0));
        Check.Equal(0,Account().Premium.BattlePass.Experience);
        var ackIndex=frames.ToList().FindIndex(frame=>frame.Opcode==1801);
        var pushIndex=frames.ToList().FindIndex(frame=>frame.Opcode==1851);
        Check.True(ackIndex>=0&&pushIndex>ackIndex);
        // Replaying the same request is rejected before any wallet, draw or progress change.
        await Send(1801,[2,0,0,0],successSequence);
        Check.Bytes(new byte[]{0,1,0},Ack().Body);
        Check.True(frames.All(frame=>frame.Opcode is not (1850 or 1851 or 1852)));
        Check.Equal(1,Progress());Check.Equal(3000L,Assets().Gold);
        // A new attempt now exceeds the weekly gold limit and likewise lacks a progress fact.
        await Send(1801,[2,0,0,0]);
        Check.Bytes(new byte[]{0,1,0},Ack().Body);
        Check.True(frames.All(frame=>frame.Opcode!=1851));
        Check.Equal(1,Progress());Check.Equal(3000L,Assets().Gold);
        var saved=await store.ReadLocalEntryAsync(Account().OwnerGuid,Account().Epoch,default);
        Check.Equal(Account().Premium.BattlePass,saved.Premium.BattlePass);
        Check.Equal(1,saved.Premium.BattlePass.MissionState.Daily.Single(row=>row.Id==3).Progress);
        var savedAssets=await store.ReadAssetsAsync(Account(),default);
        Check.Equal(3000L,savedAssets.Gold);
        var savedAdventure=await store.ReadAdventureAsync(Account(),false,default);
        Check.Equal((1,1,21),(savedAdventure.Profile.Mercenary.GoldRecruits,
            savedAdventure.Profile.Mercenary.Roles.Length,savedAdventure.Profile.Mercenary.Capsules));
    }
}
