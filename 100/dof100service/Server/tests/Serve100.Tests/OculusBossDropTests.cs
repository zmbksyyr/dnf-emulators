using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class OculusBossDropTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Oculus guide Boss freezes two material stacks and pickup preserves split grants and cold-read quantities",()=>DropsAndPickup(2));
        yield return("Oculus single authorized GM Boss shares ground qualification with late native death and pickup",()=>DropsAndPickup(6,true));
        yield return("Oculus Boss weekly allowance is shared across modes survives relog rejects orphan facts and renews Thursday",Quota);
        yield return("Oculus Boss death SQL rollback keeps the same two stable draws and leaves weekly qualification unconsumed",Rollback);
        yield return("Oculus real TCP ground stacks publish both round counts and every actual split pickup row",Native);
    }
    private static LocalItemTemplate Template=>new(10312874,LocalItemKind.Stackable,121,176,ushort.MaxValue,28,0,1,ushort.MaxValue,new('D',64));
    private static LocalDungeonState Run(OculusPartyTests.Fixture f)=>f.Owner.Snapshot.Get<LocalDungeonState>()!;
    private static LocalAssetsSnapshot Assets(OculusPartyTests.Fixture f)=>f.Owner.Snapshot.Get<LocalAssetsSnapshot>()!;
    private static uint Count(LocalAssetsSnapshot assets)=>checked((uint)LocalItemRules.All(assets).Where(row=>row.Template.TemplateId==10312874).Sum(row=>(long)row.Count));
    private static ushort Actor(OculusPartyTests.Fixture f)=>LocalDungeonNavigation.ActorBase(Run(f));
    private static LocalDungeonDeathCommand Death(OculusPartyTests.Fixture f)
    {
        ushort actor=Actor(f);var body=new byte[88];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),f.Account.Selected!.Id);body[30]=1;
        return new(actor,f.Account.Selected.Id,body.ToImmutableArray());
    }
    private static async Task<LocalDungeonCombatOutcome> Kill(OculusPartyTests.Fixture f)
        =>(LocalDungeonCombatOutcome)(await f.Owner.SubmitAsync(Death(f),f.Token)).Outcome!;
    private static async Task FinalRoom(OculusPartyTests.Fixture f,ushort mode)
    {
        uint dungeon=f.Catalog.Get(mode)!.Dungeon.Id;
        Check.Equal(LocalOculusStatus.Created,((LocalOculusOutcome)(await f.Owner.SubmitAsync(new LocalOculusCreateCommand(mode,8,[65],7,true),f.Token)).Outcome!).Result);
        await f.Owner.SubmitAsync(new LocalTownChangeCommand(81,2,700,260,5,81,1),f.Token);
        Check.Equal(LocalOculusStatus.StartArmed,((LocalOculusOutcome)(await f.Owner.SubmitAsync(new LocalOculusStartCommand(),f.Token)).Outcome!).Result);
        await f.Owner.SubmitAsync(new LocalDungeonSelectCommand(dungeon),f.Token);
        Check.Equal(LocalDungeonStatus.EntryStarted,((LocalDungeonOutcome)(await f.Owner.SubmitAsync(new LocalDungeonEnterCommand(dungeon,true,0){Difficulty=4},f.Token)).Outcome!).Result);
        await f.Owner.SubmitAsync(new LocalDungeonLoadedCommand(),f.Token);
        var normal=await Kill(f);Check.Equal(LocalDungeonCombatStatus.Accepted,normal.Result);Check.True(normal.Drops.IsEmpty);
        Check.Equal(LocalDungeonStatus.RoomStarted,((LocalDungeonOutcome)(await f.Owner.SubmitAsync(new LocalDungeonMoveCommand(1,0),f.Token)).Outcome!).Result);
        await f.Owner.SubmitAsync(new LocalDungeonLoadedCommand(),f.Token);
    }
    private static async Task<LocalDungeonPickupOutcome> Pickup(OculusPartyTests.Fixture f,uint key)
    {
        var body=new byte[20];BinaryPrimitives.WriteUInt32LittleEndian(body,key);
        return (LocalDungeonPickupOutcome)(await f.Owner.SubmitAsync(new LocalDungeonPickupCommand(key,body.ToImmutableArray()),f.Token)).Outcome!;
    }
    private static void Configure(OculusPartyTests.Fixture f)
    {
        f.BossDropItems=id=>id==10312874?Template:null;
        OculusSettlementTests.BindSoloRewards(f);
    }
    private static async Task<LocalAssetsSnapshot> Cold(OculusPartyTests.Fixture f)
    {
        var store=new SqliteStateStore(f.Database);var account=await store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,f.Token);
        return await store.ReadAssetsAsync(account,f.Token);
    }
    private static async Task Relog(OculusPartyTests.Fixture f)
    {
        var old=f.Owner;await old.DisposeAsync();await f.Store.ReleaseOwnerAsync(old.Id,f.Token);await f.EnterOwner();
    }
    private static LocalOculusBossDropPlan? Plan(OculusPartyTests.Fixture f,LocalAssetsSnapshot? assets=null,
        Func<uint,LocalItemTemplate?>? items=null,Func<uint,uint>? random=null)
    {
        var run=Run(f);var room=run.Room!;
        return LocalOculusBossDropRules.Plan(f.Account,assets??Assets(f),f.Owner.Snapshot.Get<LocalChannelState>(),f.Party,f.Catalog,
            run,room,Actor(f),room.Monsters[0],items??f.BossDropItems!,f.Clock,"",0,random);
    }

    private static async Task DropsAndPickup(ushort mode,bool gm=false)
    {
        await using var f=await OculusPartyTests.Fixture.Create(admission:true,delegatedCombat:true,settlementRooms:true);
        Configure(f);int draws=0;f.BossDropRandom=upper=>{Check.Equal(6U,upper);return draws++==0?0U:5U;};
        if(gm)f.WrapGameplay=inner=>new LocalGmExecutor(f.Store,new LocalGameplayRulesTests.QuestCatalog(),_=>null,new LocalGmPolicy(["local"]),inner);
        await f.EnterOwner();await FinalRoom(f,mode);Check.Equal(0,draws);
        var command=Death(f);LocalDungeonCombatOutcome death;
        if(gm)
        {
            var plan=(LocalGmOutcome)(await f.Owner.SubmitAsync(new LocalGmKillPlanCommand(),f.Token)).Outcome!;
            Check.Equal(LocalGmStatus.KillPlanned,plan.Result);Check.Equal(1,plan.KillActors.Length);
            death=(LocalDungeonCombatOutcome)(await f.Owner.SubmitAsync(new LocalGmKillActorCommand(plan.KillRunId,plan.KillActors[0]),f.Token)).Outcome!;
        }
        else death=await Kill(f);
        Check.Equal(LocalDungeonCombatStatus.Accepted,death.Result);Check.Equal(2,draws);Check.True(death.Run.DungeonCleared);
        Check.True(death.Drops.Select(drop=>drop.Reward.StackCount).SequenceEqual(new uint[]{23,28}));Check.Equal(0U,Count(Assets(f)));
        var saved=await Cold(f);long week=LocalOculusEntryRules.Periods(f.Clock).Week;
        Check.True(saved.Receipts.ContainsKey(LocalOculusBossDropRules.Key(week)));
        Check.Equal((byte)0,LocalOculusRewardEntitlements.Used(saved,f.Clock));
        var permanent=LocalDungeonCombatRules.ReadCommittedDeath(f.Account,saved,Run(f),Run(f).Room!,death.Actor);
        Check.Equal(2,permanent.OculusBossPolicy!.Rounds.Length);
        var replay=(LocalDungeonCombatOutcome)(await f.Owner.SubmitAsync(command,f.Token)).Outcome!;
        Check.Equal(LocalDungeonCombatStatus.Replay,replay.Result);Check.Equal(2,draws);
        var first=await Pickup(f,death.Drops[0].ObjectKey);Check.Equal(LocalDungeonPickupStatus.Accepted,first.Result);
        var uid=first.Granted!.InstanceId;Check.Equal(23U,Count(await Cold(f)));
        var second=await Pickup(f,death.Drops[1].ObjectKey);Check.Equal(LocalDungeonPickupStatus.Accepted,second.Result);
        saved=await Cold(f);Check.Equal(51U,Count(saved));
        var items=LocalItemRules.All(saved).Where(row=>row.Template.TemplateId==10312874).OrderBy(row=>row.Slot).ToArray();
        Check.Equal(2,items.Length);Check.Equal(uid,items[0].InstanceId);Check.Equal(28U,items[0].Count);Check.Equal(23U,items[1].Count);
        string key=LocalDungeonDropRules.PickupKey(Run(f),Run(f).Room!,death.Drops[1].ObjectKey);
        var grants=saved.Receipts[key].Grants;Check.Equal(2,grants.Length);Check.True(grants.Select(row=>row.Granted).SequenceEqual(new uint[]{5,23}));
        long revision=f.Account.Selected!.Revision;
        Check.Equal(LocalDungeonPickupStatus.Replay,(await Pickup(f,death.Drops[1].ObjectKey)).Result);
        Check.Equal(revision,f.Account.Selected.Revision);Check.Equal(51U,Count(await Cold(f)));Check.Equal(2,draws);
        Check.True(Run(f).GroundDrops.IsEmpty);
    }

    private static async Task Quota()
    {
        await using var f=await OculusPartyTests.Fixture.Create(admission:true,delegatedCombat:true,settlementRooms:true);
        Configure(f);int draws=0;f.BossDropRandom=upper=>{Check.Equal(6U,upper);draws++;return 0;};
        f.Clock=new(2026,10,19,0,0,0,TimeSpan.Zero);await f.EnterOwner();await FinalRoom(f,2);
        var first=await Kill(f);Check.Equal(2,first.Drops.Length);Check.Equal(2,draws);
        string firstDeath=first.Drops[0].DeathKey,marker=LocalOculusBossDropRules.Key(20261015);
        f.Clock=f.Clock.AddDays(1);await Relog(f);await FinalRoom(f,6);var before=Assets(f);
        foreach(var changed in new[]{before with {Receipts=before.Receipts.Remove(marker)},before with {Receipts=before.Receipts.Remove(firstDeath)},
            before with {Receipts=before.Receipts.SetItem(marker,before.Receipts[marker] with {Result="{}"})}})
            Check.Throws<InvalidDataException>(()=>Plan(f,changed));
        Check.True(Plan(f,items:_=>null) is null);
        var spent=await Kill(f);Check.Equal(LocalDungeonCombatStatus.Accepted,spent.Result);Check.True(spent.Drops.IsEmpty);Check.Equal(2,draws);
        Check.Equal((byte)0,LocalOculusRewardEntitlements.Used(await Cold(f),f.Clock));
        f.Clock=new(2026,10,22,0,0,0,TimeSpan.Zero);await Relog(f);await FinalRoom(f,2);
        Check.Throws<InvalidDataException>(()=>Plan(f,items:_=>null));
        Check.Throws<InvalidDataException>(()=>Plan(f,random:_=>6));
        var next=await Kill(f);Check.Equal(2,next.Drops.Length);Check.Equal(4,draws);
        var saved=await Cold(f);Check.True(saved.Receipts.ContainsKey(marker));Check.True(saved.Receipts.ContainsKey(LocalOculusBossDropRules.Key(20261022)));
        Check.Throws<InvalidDataException>(()=>Plan(f));
    }

    private static void Sql(string path,string sql)
    {using var db=OculusPartyTests.Database(path);using var command=db.CreateCommand();command.CommandText=sql;command.ExecuteNonQuery();}
    private static async Task Rollback()
    {
        await using var f=await OculusPartyTests.Fixture.Create(admission:true,delegatedCombat:true,settlementRooms:true);
        Configure(f);await f.EnterOwner();await FinalRoom(f,2);var account=f.Account;var before=Assets(f);var run=Run(f);
        var expected=Plan(f)!;Check.True(expected.Rewards.All(row=>row.StackCount is >=23 and <=28));
        Sql(f.Database,"CREATE TRIGGER abort_oculus_boss BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'boss rollback'); END");
        Check.Equal(LocalDungeonCombatStatus.Rejected,(await Kill(f)).Result);Check.Equal(account,f.Account);Check.Equal(before,Assets(f));Check.Equal(run,Run(f));
        Check.True(!before.Receipts.ContainsKey(LocalOculusBossDropRules.Key(expected.Proof.Week)));Check.Equal(before.Receipts.Count,(await Cold(f)).Receipts.Count);
        Sql(f.Database,"DROP TRIGGER abort_oculus_boss");
        var actual=await Kill(f);Check.Equal(LocalDungeonCombatStatus.Accepted,actual.Result);
        Check.True(actual.Drops.Select(drop=>drop.Reward.StackCount).SequenceEqual(expected.Proof.Rounds));
        var source=JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(Assets(f).Receipts[actual.Drops[0].DeathKey].Result)!;
        Check.Equal(expected.Proof.Policy,source.OculusBossPolicy!.Policy);
    }

    private static async Task Native()
    {
        await using var f=await OculusPartyTests.Fixture.Create(network:true,admission:true,delegatedCombat:true,settlementRooms:true);
        Configure(f);int draws=0;f.BossDropRandom=_=>draws++==0?0U:5U;
        var socket=await f.Open();await f.EnterTcp(socket);var client=new OculusSettlementTests.Client(socket);
        await client.Request(12,Convert.FromHexString("08000300000041424301000000000500000006020007"));
        await client.Request(36,Convert.FromHexString("5100000002BC020401055100000001000000000000"));await client.Request(1736,[]);
        await client.Request(15,Convert.FromHexString("8585D7170000"));await client.Request(16,Convert.FromHexString("8585D7170400000000FFFF0000000000000000000000000000"));
        await client.Request(37,new byte[8]);await client.Request(39,Death(f).CompleteBody.ToArray());
        var move=new byte[64];move[0]=1;await client.Request(45,move);await client.Request(37,new byte[8]);
        var frames=await client.Request(39,Death(f).CompleteBody.ToArray());
        byte[] ground=frames.Single(frame=>frame.Class==0&&frame.Opcode==38).Body;
        Check.Equal(262,ground.Length);Check.Equal((ushort)2,BinaryPrimitives.ReadUInt16LittleEndian(ground.AsSpan(2)));
        Check.Equal(10312874U,BinaryPrimitives.ReadUInt32LittleEndian(ground.AsSpan(10)));
        Check.Equal(23U,BinaryPrimitives.ReadUInt32LittleEndian(ground.AsSpan(14)));
        Check.Equal(10312874U,BinaryPrimitives.ReadUInt32LittleEndian(ground.AsSpan(137)));
        Check.Equal(28U,BinaryPrimitives.ReadUInt32LittleEndian(ground.AsSpan(141)));
        uint[] keys=[BinaryPrimitives.ReadUInt32LittleEndian(ground.AsSpan(4)),BinaryPrimitives.ReadUInt32LittleEndian(ground.AsSpan(131))];
        byte[] pickup=new byte[20];
        for(int i=0;i<2;i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(pickup,keys[i]);frames=await client.Request(43,pickup);
            Check.True(frames.Select(frame=>(frame.Class,frame.Opcode)).SequenceEqual(new (byte,ushort)[]{(1,43),(0,39),(0,14),(0,13)}));
            Check.Bytes([1],frames[0].Body);Check.Equal(19,frames[1].Body.Length);
            Check.Equal((ushort)121,BinaryPrimitives.ReadUInt16LittleEndian(frames[1].Body.AsSpan(16)));
            var update=frames[2].Body;Check.Equal(i==0?122:241,update.Length);
            Check.Equal(i==0?23U:28U,BinaryPrimitives.ReadUInt32LittleEndian(update.AsSpan(9)));
            if(i==1)Check.Equal(23U,BinaryPrimitives.ReadUInt32LittleEndian(update.AsSpan(128)));
        }
        Check.Equal(51U,Count(await Cold(f)));long revision=f.Account.Selected!.Revision;
        frames=await client.Request(43,pickup);Check.True(frames.All(frame=>frame.Opcode!=39));
        Check.Equal(revision,f.Account.Selected.Revision);Check.Equal(51U,Count(await Cold(f)));Check.Equal(2,draws);
        Check.Equal(0,f.Sink.Count("ConnectionFailure"));
    }
}
