using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class SkillMaterialConsumptionTests
{
    private sealed class Items:ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>id==3037
            ?new(3037,LocalItemKind.Stackable,121,176,ushort.MaxValue,999999,0,1,ushort.MaxValue,new('A',64)):null;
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
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Skill material captured native18 request and operation2 acknowledgement",Wire);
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
        executor.Inner=new LocalCommerceExecutor(f.Store,CommerceTests.FixtureCatalog(),items,new FoundationExecutor());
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
        f.Sql("DROP TRIGGER fail_skill_material");
        await Send(Body(),91);
        Check.Bytes(Convert.FromHexString("010D0000000800120708EF02100218021800"),frames[0].Body);
        Check.True(frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{18,14}));
        Check.Bytes(LocalAssetsPackets.OrdinaryBagDelta(null,[LocalAssetsModule.ItemView(f.Assets.Items.Single())],[]),frames[1].Body);
        Check.Equal(3u,LocalItemRules.All(f.Assets).Single().Count);Check.Equal(1,Progress());
        var accepted=f.Assets;await Send(Body(),91);Check.True(LocalItemRules.SameAssets(accepted,f.Assets));Check.Equal(1,Progress());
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
        var stale=await executor.Inner.ExecuteAsync(new LocalSkillMaterialConsumeCommand(95,0,0,1,[new(2,367,3037,1)]),
            new(old.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),old).Add(typeof(LocalAssetsSnapshot),empty).Add(typeof(LocalDungeonState),run))),default);
        Check.Equal(LocalCommerceStatus.LeaseLost,((LocalCommerceOutcome)stale.Outcome!).Result);
    }
}
