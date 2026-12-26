using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class SkillMaterialConsumptionTests
{
    private sealed class Items:ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>id is 3036 or 3037
            ?new(id,LocalItemKind.Stackable,121,176,ushort.MaxValue,999999,0,1,ushort.MaxValue,new('A',64)):null;
    }
    private sealed record Set(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,LocalDungeonState Run):SessionCommand;
    private sealed record SetOutcome(Set Value):IModuleOutcome
    {
        public string Status=>"SyntheticOnly";
        public ImmutableArray<IModuleState> StateChanges=>[Value.Account,Value.Assets,Value.Run];
    }
    private sealed class Executor:ICommandExecutor
    {
        public ICommandExecutor Inner {get;set;}=new FoundationExecutor();
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is Set set?ValueTask.FromResult(new CommandEffect("SyntheticOnly",new SetOutcome(set))):Inner.ExecuteAsync(command,context,token);
    }
    private sealed class ObservedStore(ILocalAssetsStore store):ILocalAssetsStore
    {
        public int Reads {get;private set;}
        public int Debits {get;private set;}
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot account,CancellationToken token)
        {
            Reads++;
            return store.ReadAssetsAsync(account,token);
        }
        public ValueTask<IPreparedLocalAssetsWrite> PrepareSkillMaterialConsumeAsync(LocalAccountSnapshot account,
            LocalAssetsSnapshot before,LocalSkillMaterialConsumePlan plan,ILocalItemTemplates templates,CancellationToken token)
        {
            Debits++;
            return store.PrepareSkillMaterialConsumeAsync(account,before,plan,templates,token);
        }
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot account,
            LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)=>throw new InvalidOperationException("Unexpected inventory move");
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Skill material captured native18 request and operation2 acknowledgement",Wire);
        yield return("Equipment effect captured native18 operation3 acknowledgement and crystal whitelist",EffectWire);
        yield return("Equipment effect operation3 and5 debit crystals silently without a skill mission",EffectTransaction);
        yield return("Skill material native route SQLite debit mission rollback replay rejection and reconnect",Transaction);
    }
    private static byte[] Body(byte count=2)=>Convert.FromHexString($"1000000010001A0A080210EF0218DD1720{count:X2}200001");
    private static Task Wire()
    {
        var request=LocalInventoryDiscardPackets.Read(Body(1));
        Check.Equal(0u,request.List);Check.Equal(0u,request.Context);Check.Equal((byte)1,request.State);
        Check.Equal(new LocalDiscardRow(2,367,3037,1),request.Rows.Single());
        Check.Bytes(Convert.FromHexString("010D0000000800120708EF02100118021800"),LocalInventoryDiscardPackets.SkillMaterialAccepted(request.Rows));
        Check.Throws<ProtocolException>(()=>LocalInventoryDiscardPackets.Accepted(request.Rows));
        Check.Throws<ProtocolException>(()=>LocalInventoryDiscardPackets.SkillMaterialAccepted([new(1,367,3037,1)]));
        Check.Throws<ProtocolException>(()=>LocalInventoryDiscardPackets.SkillMaterialAccepted([new(2,366,3037,1)]));
        Check.Throws<ProtocolException>(()=>LocalInventoryDiscardPackets.SkillMaterialAccepted([new(2,367,3037,0)]));
        return Task.CompletedTask;
    }
    private static async Task Transaction()
    {
        var executor=new Executor();await using var session=new GameSession(16,executor);
        var f=await QuestCinematicTests.Fixture.Create("skill-material",session.Id);var items=new Items();
        var seeded=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[new(items.Get(3037)!,5,new(0,0))],new());
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,seeded,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        Check.Equal((ushort)367,LocalItemRules.All(f.Assets).Single().Slot);
        var now=new DateTimeOffset(2026,10,19,6,0,0,TimeSpan.FromHours(8));
        var definition=BattlePassMissionTests.Definition();
        definition=definition with {Missions=definition.Missions.SetItem(1,new(1,5,200,15,"colorless skill",3037))};
        f.Store.BindBattlePassDefinition(definition,()=>now);
        var refresh=LocalBattlePassMissionRules.PlanRefresh(f.Account,f.Assets,definition,now);
        using(var write=await f.Store.PrepareBattlePassMissionAsync(f.Account,f.Assets,refresh,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var room=new LocalDungeonRoom(0,0,100,[new(200,20,3)]);
        var dungeon=new LocalDungeonDefinition(10,1,0,0,0,room){ResourceHash=new('A',64)};
        var run=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Ready,0,[],dungeon)
            {RunId=Guid.NewGuid(),RewardLevel=22,InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        var observed=new ObservedStore(f.Store);
        executor.Inner=new LocalCommerceExecutor(observed,CommerceTests.FixtureCatalog(),items,new FoundationExecutor());
        await session.SubmitAsync(new Set(f.Account,f.Assets,run));
        var handler=LocalCommerceModule.Routes().Single(r=>r.Key.Opcode==18).Value;
        var frames=new List<WirePacket>();
        var context=new RouteContext(session,(bytes,_)=>{frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        async Task Send(byte[] body,ushort seq)
        {
            frames.Clear();var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,18,seq,body),TransportKind.Game,PacketDirection.ClientToServer);
            await handler.HandleAsync(packet,context,default);
            f.Account=session.Snapshot.Get<LocalAccountSnapshot>()!;f.Assets=session.Snapshot.Get<LocalAssetsSnapshot>()!;
        }
        int Progress()=>f.Account.Premium.BattlePass.MissionState.Daily.Single(r=>r.Id==1).Progress;
        var before=f.Assets;string facts=f.Facts();
        var planned=LocalSkillMaterialConsumeRules.Plan(f.Account,before,new(89,0,0,1,[new(2,367,3037,2)]),run,items);
        var initial=new CommandContext(session.Id,session.Snapshot);
        await Check.ThrowsAsync<OperationCanceledException>(()=>executor.Inner.ExecuteAsync(planned.Request,initial,new CancellationToken(true)).AsTask());
        Check.Equal(0,observed.Reads);Check.Equal(0,observed.Debits);
        using(var generic=await f.Store.PrepareGameplayChangeAsync(f.Account,before,f.Account.Selected!,planned.Assets,default))
        {Check.Equal(0,generic.ProposedAccount.Premium.BattlePass.MissionState.Daily.Single(r=>r.Id==1).Progress);}
        try
        {
            using var forged=await f.Store.PrepareSkillMaterialConsumeAsync(f.Account,before,planned with {Assets=planned.Assets with {Cera=planned.Assets.Cera+1}},items,default);
            throw new InvalidOperationException("Forged skill wallet accepted");
        }
        catch(InvalidDataException){ }
        Check.Throws<InvalidDataException>(()=>LocalSkillMaterialConsumeRules.RequireRun(f.Account,run with {Phase=LocalDungeonPhase.Loading}));
        Check.Throws<InvalidDataException>(()=>LocalSkillMaterialConsumeRules.RequireRun(f.Account,run with {InitializedRooms=ImmutableHashSet<(byte,byte)>.Empty}));
        var dead=f.Account with {Selected=f.Account.Selected! with {Gameplay=f.Account.Selected!.Gameplay with {Progression=f.Account.Selected.Gameplay.Progression with {Hp=0}}}};
        Check.Throws<InvalidDataException>(()=>LocalSkillMaterialConsumeRules.RequireRun(dead,run));
        Check.Equal(room,LocalSkillMaterialConsumeRules.RequireRun(f.Account,run with {DungeonCleared=true}));
        f.Sql("CREATE TRIGGER fail_skill_material BEFORE UPDATE ON local_account_battle_pass BEGIN SELECT RAISE(ABORT,'skill material rollback'); END");
        await Send(Body(),90);Check.Bytes(LocalInventoryDiscardPackets.Rejected(),frames.Single().Body);
        Check.Equal(facts,f.Facts());Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));Check.Equal(0,Progress());
        Check.True(f.Account.Selected!.Gameplay.TitleQuestRemaining is null);
        f.Sql("DROP TRIGGER fail_skill_material");
        await Send(Body(),91);
        Check.Equal(0,observed.Reads);Check.Equal(2,observed.Debits);
        Check.Bytes(Convert.FromHexString("010D0000000800120708EF02100218021800"),frames[0].Body);
        Check.True(frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{18,14}));
        Check.Bytes(LocalAssetsPackets.OrdinaryBagDelta(null,[LocalAssetsModule.ItemView(f.Assets.Items.Single())],[]),frames[1].Body);
        Check.Equal(3u,LocalItemRules.All(f.Assets).Single().Count);Check.Equal(1,Progress());
        var accepted=f.Assets;await Send(Body(),91);Check.True(LocalItemRules.SameAssets(accepted,f.Assets));Check.Equal(1,Progress());
        Check.Equal(1,observed.Reads);Check.Equal(2,observed.Debits);
        Check.Equal((ushort)9998,f.Account.Selected!.Gameplay.TitleQuestRemaining![6532]);
        foreach(var invalid in new[]{Body(9),Body(0),Body()[..^1].Append((byte)0).ToArray(),
            Convert.FromHexString("1000000010021A0A080210EF0218DD172002200001"),
            Convert.FromHexString("1000000010001A0A080210EE0218DD172002200001")})
        {await Send(invalid,92);Check.Bytes(LocalInventoryDiscardPackets.Rejected(),frames.Single().Body);Check.True(LocalItemRules.SameAssets(accepted,f.Assets));}
        await session.SubmitAsync(new Set(f.Account,f.Assets,run with {Phase=LocalDungeonPhase.Idle}));
        await Send(Body(),93);Check.Bytes(LocalInventoryDiscardPackets.Rejected(),frames.Single().Body);
        await session.SubmitAsync(new Set(f.Account,f.Assets,run));
        await Send(Body(3),94);Check.Equal(0,LocalItemRules.All(f.Assets).Length);Check.Equal(2,Progress());
        Check.True(frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{18,14}));
        Check.Bytes(LocalAssetsPackets.OrdinaryBagDelta(null,[],[367]),frames[1].Body);
        var empty=f.Assets;await Send(Body(3),94);Check.True(LocalItemRules.SameAssets(empty,f.Assets));Check.Equal(2,Progress());
        Check.Equal(before.Gold,f.Assets.Gold);Check.Equal(before.Cera,f.Assets.Cera);
        var old=f.Account;await f.Reconnect(Guid.NewGuid());Check.Equal(0,LocalItemRules.All(f.Assets).Length);Check.Equal(2,Progress());
        Check.Equal((ushort)9995,f.Account.Selected!.Gameplay.TitleQuestRemaining![6532]);
        int reads=observed.Reads,debits=observed.Debits;
        var staleReplay=await executor.Inner.ExecuteAsync(new LocalSkillMaterialConsumeCommand(94,0,0,1,[new(2,367,3037,3)]),
            new(session.Id,session.Snapshot),default);
        Check.Equal(LocalCommerceStatus.LeaseLost,((LocalCommerceOutcome)staleReplay.Outcome!).Result);
        Check.Equal(reads+1,observed.Reads);Check.Equal(debits,observed.Debits);
        var staleDebit=await executor.Inner.ExecuteAsync(planned.Request,initial,default);
        Check.Equal(LocalCommerceStatus.LeaseLost,((LocalCommerceOutcome)staleDebit.Outcome!).Result);
        Check.Equal(reads+1,observed.Reads);Check.Equal(debits+1,observed.Debits);
        var stale=await executor.Inner.ExecuteAsync(new LocalSkillMaterialConsumeCommand(95,0,0,1,[new(2,367,3037,1)]),
            new(old.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),old).Add(typeof(LocalAssetsSnapshot),empty).Add(typeof(LocalDungeonState),run))),default);
        Check.Equal(LocalCommerceStatus.LeaseLost,((LocalCommerceOutcome)stale.Outcome!).Result);
    }
    // Captured 2026-12-23: worn [consume item] equipment effect, state0, padded tail.
    private const string Effect3="1000000010001A0A080310EF0218DD172001200000";
    private static Task EffectWire()
    {
        var request=LocalInventoryDiscardPackets.Read(Convert.FromHexString(Effect3));
        Check.Equal((byte)0,request.State);Check.Equal(new LocalDiscardRow(3,367,3037,1),request.Rows.Single());
        Check.Bytes(Convert.FromHexString("010D0000000800120708EF02100118031800"),LocalInventoryDiscardPackets.SkillMaterialAccepted(request.Rows));
        Check.Throws<ProtocolException>(()=>LocalInventoryDiscardPackets.Accepted(request.Rows));
        for(int i=0;i<LocalCrystalContractRules.Crystals.Length;i++)foreach(uint action in new uint[]{3,5})
        {
            uint id=LocalCrystalContractRules.Crystals[i];ushort slot=(ushort)(363+i);
            LocalSkillMaterialConsumeRules.RequireRequest(new(1,0,0,0,[new(action,slot,id,1)]));
            _=LocalInventoryDiscardPackets.SkillMaterialAccepted([new(action,slot,id,1)]);
        }
        foreach(var (action,slot,id,count) in new (uint,ushort,uint,uint)[]{(3,366,3037,1),(3,369,10100115,1),(3,367,3037,0),(4,367,3037,1),(1,367,3037,1),(2,366,3036,1)})
        {
            Check.Throws<InvalidDataException>(()=>LocalSkillMaterialConsumeRules.RequireRequest(new(1,0,0,(byte)(action==2?1:0),[new(action,slot,id,count)])));
            Check.Throws<ProtocolException>(()=>LocalInventoryDiscardPackets.SkillMaterialAccepted([new(action,slot,id,count)]));
        }
        Check.Throws<InvalidDataException>(()=>LocalSkillMaterialConsumeRules.RequireRequest(new(1,0,0,0,[new(2,367,3037,1)])));
        return Task.CompletedTask;
    }
    private static async Task EffectTransaction()
    {
        var executor=new Executor();await using var session=new GameSession(16,executor);
        var f=await QuestCinematicTests.Fixture.Create("effect-material",session.Id);var items=new Items();
        var seeded=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[new(items.Get(3037)!,5,new(0,0)),new(items.Get(3036)!,5,new(0,0))],new());
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,seeded,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var now=new DateTimeOffset(2026,10,19,6,0,0,TimeSpan.FromHours(8));
        var definition=BattlePassMissionTests.Definition();
        definition=definition with {Missions=definition.Missions.SetItem(1,new(1,5,200,15,"colorless skill",3037))};
        f.Store.BindBattlePassDefinition(definition,()=>now);
        var refresh=LocalBattlePassMissionRules.PlanRefresh(f.Account,f.Assets,definition,now);
        using(var write=await f.Store.PrepareBattlePassMissionAsync(f.Account,f.Assets,refresh,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var room=new LocalDungeonRoom(0,0,100,[new(200,20,3)]);
        var dungeon=new LocalDungeonDefinition(10,1,0,0,0,room){ResourceHash=new('A',64)};
        var run=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Ready,0,[],dungeon)
            {RunId=Guid.NewGuid(),RewardLevel=22,InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        executor.Inner=new LocalCommerceExecutor(f.Store,CommerceTests.FixtureCatalog(),items,new FoundationExecutor());
        await session.SubmitAsync(new Set(f.Account,f.Assets,run));
        var handler=LocalCommerceModule.Routes().Single(r=>r.Key.Opcode==18).Value;var frames=new List<WirePacket>();
        var context=new RouteContext(session,(bytes,_)=>{frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        async Task Send(string body,ushort seq)
        {
            frames.Clear();var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,18,seq,Convert.FromHexString(body)),TransportKind.Game,PacketDirection.ClientToServer);
            await handler.HandleAsync(packet,context,default);
            f.Account=session.Snapshot.Get<LocalAccountSnapshot>()!;f.Assets=session.Snapshot.Get<LocalAssetsSnapshot>()!;
        }
        uint Count(uint id)=>LocalItemRules.All(f.Assets).Single(r=>r.Template.TemplateId==id).Count;
        int Progress()=>f.Account.Premium.BattlePass.MissionState.Daily.Single(r=>r.Id==1).Progress;
        await Send(Effect3,90);
        Check.Bytes(Convert.FromHexString("010D0000000800120708EF02100118031800"),frames[0].Body);
        Check.True(frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{18,14}));
        Check.Equal(4u,Count(3037));Check.Equal(5u,Count(3036));Check.Equal(0,Progress());
        await Send(Effect3,90);Check.Equal(4u,Count(3037));
        await Send(Effect3,91);Check.Equal(3u,Count(3037));
        await Send("1000000010001A0A080510EE0218DC172001200000",92);
        Check.True(frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{18,14}));
        Check.Equal(3u,Count(3037));Check.Equal(4u,Count(3036));Check.Equal(0,Progress());
        // A skill use on the same stack still advances the mission.
        await Send("1000000010001A0A080210EF0218DD172001200001",93);Check.Equal(2u,Count(3037));Check.Equal(1,Progress());
        var kept=f.Assets;
        async Task Silent(string body,ushort seq)
        {
            await Send(body,seq);Check.Bytes(LocalInventoryDiscardPackets.Rejected(),frames.Single().Body);
            Check.True(LocalItemRules.SameAssets(kept,f.Assets));
        }
        await Silent("1000000010001A0A080310EF0218DD172009200000",94);
        await Silent("1000000010001A0A080310EE0218DD172001200000",95);
        // Between rooms or after leaving, the effect is refused without the discard announcement.
        await session.SubmitAsync(new Set(f.Account,f.Assets,run with {Phase=LocalDungeonPhase.Loading}));await Silent(Effect3,96);
        await session.SubmitAsync(new Set(f.Account,f.Assets,run with {Phase=LocalDungeonPhase.Idle}));await Silent(Effect3,97);
    }
}
