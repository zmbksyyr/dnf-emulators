using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    internal static IEnumerable<(string,Func<Task>)> HopeCases()
    {
        yield return ("Operation Hope: PVF eight room combat, rollback, replay, settlement and durable fatigue",HopeRun);
        yield return ("Operation Hope: four fatigue minimum, 6 daily / 30 weekly and Thursday 06:00 reset",HopeLimits);
    }
    private sealed class HopeTowns:ILocalTownRoutes
    {
        public bool IsRoom(ushort t,ushort a)=>false;
        public bool AllowsPosition(ushort t,ushort a,byte l,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint a,LocalTownPoint b,byte l)=>true;
        public LocalTownPoint? RoomExit(ushort t,ushort a,byte l)=>null;
        public int? DungeonGate(ushort t,ushort a)=>77;
    }
    private sealed class HopeCatalog(LocalDungeonDefinition d):ILocalDungeonCatalog
    {
        public ImmutableArray<uint> Available(int gate,byte level)=>gate==77&&level>=95?[8523]:[];
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>Available(gate,level).Contains(id)?d:null;
    }
    private static async Task<Fixture> HopeFixture(ushort fatigue)
    {
        var f=await Seed("hope");
        var actor=f.Account.Selected!;
        var character=actor with {Level=100,Gameplay=actor.Gameplay with
            {Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(6170,1)},
                Progression=actor.Gameplay.Progression with {Fatigue=fatigue,FatigueDay=LocalProgressionRules.DayKey(DateTimeOffset.UtcNow)}}};
        using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,character,f.Assets,default);
        write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
        f.Run=new(f.Account.OwnerGuid,f.Account.Epoch,actor.Id,LocalDungeonPhase.Selecting,77,[8523]);
        return f;
    }
    private static async Task HopeLimits()
    {
        var d=OperationHopeRouteTests.LoadLayouts()[0];var f=await HopeFixture(3);
        var entry=new LocalDungeonExecutor(f.Store,new HopeTowns(),new HopeCatalog(d),new FoundationExecutor(),f.Store,f.Quests,true);
        var rejected=(LocalDungeonOutcome)f.Apply(await entry.ExecuteAsync(new LocalDungeonEnterCommand(8523,true,0){Difficulty=2},f.Context,default)).Outcome!;
        Check.Equal(LocalDungeonRejection.FatigueUnavailable,rejected.Rejection);
        var now=new DateTimeOffset(2026,12,24,6,0,0,TimeSpan.FromHours(8));
        f=await HopeFixture(4);
        LocalDungeonRejection Enter(DateTimeOffset time)
        {
            var run=f.Run with {RunId=Guid.NewGuid(),Definition=d};
            var status=LocalHopeAdmission.Enter(f.Account,f.Assets,f.Account.Selected!,time,ref run,out var next);
            if(status==LocalDungeonRejection.None)Check.True(LocalHopeAdmission.HasEntry(next,run));
            f.Assets=next;return status;
        }
        for(int day=0;day<5;day++)
        {
            for(int i=0;i<6;i++)Check.Equal(LocalDungeonRejection.None,Enter(now.AddDays(day)));
            Check.Equal(day<4?LocalDungeonRejection.DailyEntriesExhausted:LocalDungeonRejection.WeeklyEntriesExhausted,Enter(now.AddDays(day)));
        }
        Check.Equal(LocalDungeonRejection.WeeklyEntriesExhausted,Enter(now.AddDays(7).AddSeconds(-1)));
        Check.Equal(LocalDungeonRejection.None,Enter(now.AddDays(7)));
        Check.Equal(((byte)5,(byte)29),LocalHopeAdmission.Remaining(f.Assets,now.AddDays(7)));
    }
    private sealed class HopeDrops(LocalOperationHopeDrops source):ILocalDungeonDropCatalog
    {
        public string Hash=>source.Hash;
        public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)
            =>throw new InvalidOperationException("A Hope drop needs a character");
        public LocalDungeonDropPlan Plan(LocalDungeonState run,ushort actor,LocalDungeonMonster monster,LocalCharacter character)
            =>new(source.Roll(run,actor,monster,character,null));
    }
    private static async Task HopeRun()
    {
        var d=OperationHopeRouteTests.LoadLayouts()[0];var f=await HopeFixture(156);
        using var pvf=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var items=new LocalPvfItemTemplates(pvf);
        var drops=new HopeDrops(OperationHopeDropTests.ReadDrops(pvf,items));
        var entry=new LocalDungeonExecutor(f.Store,new HopeTowns(),new HopeCatalog(d),new FoundationExecutor(),f.Store,f.Quests,true);
        async Task<LocalDungeonOutcome> Do(SessionCommand c)=>(LocalDungeonOutcome)f.Apply(await entry.ExecuteAsync(c,f.Context,default)).Outcome!;
        var enter=new LocalDungeonEnterCommand(8523,true,0);
        Sql(f.Path,"CREATE TRIGGER abort_hope_entry BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'hope rollback'); END");
        try{Check.Equal(LocalDungeonStatus.Rejected,(await Do(enter)).Result);}catch(LocalEntryPersistenceException){}
        Sql(f.Path,"DROP TRIGGER abort_hope_entry");
        Check.Equal(LocalDungeonPhase.Selecting,f.Run.Phase);
        Check.Equal(LocalDungeonStatus.EntryStarted,(await Do(enter)).Result);
        Check.Equal(LocalDungeonStatus.EntryReplay,(await Do(enter with {Difficulty=2})).Result);
        Check.Equal((1,1),LocalHopeAdmission.Used(f.Assets,f.Run.HopePeriod!.Value));
        ushort expected=156,boss=0;
        for(int step=0;step<8;step++)
        {
            Check.Equal(LocalDungeonStatus.Loaded,(await Do(new LocalDungeonLoadedCommand())).Result);
            var room=f.Run.Room!;
            var first=LocalDungeonNavigation.ActorBase(f.Run);
            for(int i=0;i<room.Monsters.Length;i++)
            {
                var actor=checked((ushort)(first+i));
                var effect=await Combat(f,Death(actor,f.Account.Selected!.Id),drops:drops);
                Check.True(effect.Prepared is not null,((LocalDungeonCombatOutcome?)effect.Outcome)?.Reason??"Missing Hope combat preparation");
                f.Apply(effect);
                if(room.Monsters[i].Type==3)boss=actor;
            }
            Check.Equal(step==7,f.Run.DungeonCleared);
            if(step==7)break;
            var next=d.Rooms.Single(r=>r.MapId==d.Hope!.Cells[room.MapId].Exits[0]);
            var move=new LocalDungeonMoveCommand(next.X,next.Y);
            Check.Equal(LocalDungeonStatus.RoomStarted,(await Do(move)).Result);
            Check.Equal(LocalDungeonStatus.RoomReplay,(await Do(move)).Result);
            if(LocalOperationHope.Paid(d,next))expected-=4;
            Check.Equal(expected,f.Account.Selected!.Gameplay.Progression.Fatigue);
        }
        Check.Equal((ushort)140,expected);
        var gear=f.Run.GroundDrops.Values.Single(o=>o.Reward.Template?.Kind is LocalItemKind.Equipment or LocalItemKind.Weapon);
        var pickup=new LocalDungeonPickupExecutor(f.Store,new FoundationExecutor());
        var body=new byte[20];System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(body,gear.ObjectKey);
        var request=new LocalDungeonPickupCommand(gear.ObjectKey,body.ToImmutableArray());
        var picked=(LocalDungeonPickupOutcome)f.Apply(await pickup.ExecuteAsync(request,f.Context,default)).Outcome!;
        Check.True(picked.Result==LocalDungeonPickupStatus.Accepted,picked.Reason??"Hope equipment was not picked up");
        Check.Equal(LocalDungeonPickupStatus.Replay,((LocalDungeonPickupOutcome)f.Apply(await pickup.ExecuteAsync(request,f.Context,default)).Outcome!).Result);
        Check.True(LocalHopeAdmission.CanClear(f.Assets,f.Run));
        var proof=f.Assets.Receipts.Keys.First(k=>k.StartsWith("hope-area:",StringComparison.Ordinal));
        Check.True(!LocalHopeAdmission.CanClear(f.Assets with {Receipts=f.Assets.Receipts.Remove(proof)},f.Run));
        Check.Equal(boss,LocalDungeonSettlementRules.ScriptedSettlementActor(f.Run)!.Value);
        Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,Confirmation(boss,f.Account.Selected!.Id))).Result);
        Check.Equal(LocalDungeonSettlementStatus.EntryReplay,(await Execute(f,Confirmation(boss,f.Account.Selected!.Id,7))).Result);
        var cards=new LocalDungeonCardRewardCatalog(pvf,items);cards.Prepare();
        Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,Play(),rewards:cards)).Result);
        await Execute(f,new LocalDungeonCardLayoutCommand());
        Check.Equal(LocalDungeonSettlementStatus.FreeCard,(await Execute(f,Free())).Result);
        var count=f.Assets.Items.Single(i=>i.Template.TemplateId==10307917).Count;
        Check.True(count is 130 or 140 or 200);
        await Execute(f,Free());
        var cold=new SqliteStateStore(f.Path);var account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        var assets=await cold.ReadAssetsAsync(account,default);
        Check.Equal(expected,account.Selected!.Gameplay.Progression.Fatigue);
        Check.Equal(count,assets.Items.Single(i=>i.Template.TemplateId==10307917).Count);
        Check.Equal(1,assets.Items.Count(i=>i.Template.TemplateId==gear.Reward.Template!.TemplateId));
        Check.Equal((1,1),LocalHopeAdmission.Used(assets,f.Run.HopePeriod!.Value));
        Check.True(LocalHopeAdmission.CanClear(assets,f.Run));
    }
}
