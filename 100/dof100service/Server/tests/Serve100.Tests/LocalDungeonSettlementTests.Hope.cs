using System.Collections.Immutable;
using Microsoft.Extensions.Configuration;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    internal static IEnumerable<(string,Func<Task>)> HopeCases()
    {
        yield return ("Solo lesson C17 accepts exact phrases beside Aisha only",SoloLessonChat);
        yield return ("Operation Hope Harlem: PVF story replacement and C21 box purchase 1280 to 780",HopeMarket);
        yield return ("Operation Hope Harlem: 6170 hand-in and skipped story C36 C15 C16 C37",HopeGate);
        yield return ("Operation Hope missions: PVF nine areas, ACT controller, C39 and C34 replay",HopeMissions);
        yield return ("Pet quest PVF binds thirteen QST CRE EQU rows and excludes eggs",PetQuestForms);
        yield return ("Pet quest SQLite serial binding, rollback, replay and second owner",PetQuestCommit);
        yield return ("Operation Hope: PVF eight room combat, rollback, replay, settlement and durable fatigue",HopeRun);
        yield return ("Operation Hope: hidden East Slumber to Keeper Cliff without a death for the map controller",HopeCliff);
        yield return ("Operation Hope: four fatigue minimum, 6 daily / 30 weekly and Thursday 06:00 reset",HopeLimits);
    }
    private static Task<Fixture> HopeHarlem(params ushort[] cleared)=>StoryActor(54,1,100,cleared);
    private static async Task<Fixture> StoryActor(ushort town,ushort area,byte level,params ushort[] cleared)
    {
        var f=await Seed("story-actor");
        var c=f.Account.Selected! with {Town=town,Area=area,X=65,Y=585,Revision=f.Account.Selected!.Revision+1};
        using(var save=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Selected=c,Characters=[c]},false,default))
        {save.Commit();f.Account=save.Proposed;}
        f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
        c=f.Account.Selected! with {Level=level,Gameplay=c.Gameplay with
            {Quests=LocalQuestState.Empty with {Cleared=cleared.ToImmutableDictionary(q=>q,_=>(byte)1)},
                Progression=c.Gameplay.Progression with {FatigueDay=LocalProgressionRules.DayKey(DateTimeOffset.UtcNow)}}};
        using(var save=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,c,f.Assets,default))
        {save.Commit();f.Account=save.ProposedAccount;f.Assets=save.ProposedAssets;}
        f.Run=LocalDungeonState.Empty;
        return f;
    }

    private static LocalCommerceCatalog HopeShops(PvfResourceProvider pvf,IConfiguration settings)
    {
        var shops=new LocalCommerceCatalog(pvf);bool strict=ResourcePins.Strict;
        try{ResourcePins.Strict=settings.GetValue("Resources:StrictContentPins",true);shops.Prepare();}
        finally{ResourcePins.Strict=strict;}
        return shops;
    }
    private static async Task HopeMarket()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var pvf=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var shops=HopeShops(pvf,config.Settings);
        var f=await HopeHarlem(5936,5962,6045,6356);
        var hero=f.Account.Selected!;
        const uint npc=100000175,shop=100000065,box=10307918,fragment=10307438;
        var earlier=hero with {Gameplay=hero.Gameplay with {Quests=hero.Gameplay.Quests with
            {Cleared=hero.Gameplay.Quests.Cleared.Remove(6356)}}};
        shops.RequirePurchaseShop(earlier,611,100000000);

        foreach(uint item in new uint[]{10307549,10307548,10307684,10307685,box})
            Check.True(shops.ResolveNpc(hero,npc,shop,item).Purchase?.Payments is [{Count:500,Template.TemplateId:fragment}]);
        var material=shops.ResolveNpc(hero,npc,shop,box).Purchase!.Payments.Single().Template;
        var seed=LocalAssetsRules.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(material,1280,DateTimeOffset.UtcNow));
        using(var save=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,hero,seed,default))
        {save.Commit();f.Account=save.ProposedAccount;f.Assets=save.ProposedAssets;}
        var commerce=new LocalCommerceExecutor(f.Store,shops,new LocalPvfItemTemplates(pvf),new FoundationExecutor());
        async Task<LocalCommerceOutcome> Buy(ushort seq,uint count)
        {
            var buy=LocalCommercePackets.ReadBuy(new PacketWriter(17).U32(box).U32(count).U32(shop).U32(npc).U8(0).Bytes());
            var command=new LocalNpcBuyCommand(seq,buy.TemplateId,buy.Count,buy.Npc,buy.Shop){Kind=buy.Kind};
            return (LocalCommerceOutcome)f.Apply(await commerce.ExecuteAsync(command,f.Context,default)).Outcome!;
        }
        var result=await Buy(1,1);
        Check.True(result.Result==LocalCommerceStatus.Bought,result.Reason??result.Status);
        Check.Equal(LocalCommerceStatus.Rejected,(await Buy(2,2)).Result);
        var durable=await f.Store.ReadAssetsAsync(f.Account,default);
        Check.Equal(780u,durable.Items.Single(i=>i.Template.TemplateId==fragment).Count);
        Check.Equal(1u,durable.Items.Single(i=>i.Template.TemplateId==box).Count);
    }

    private static async Task HopeGate()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var quests=new LocalQuestCatalog(pvf);quests.Prepare();
        var towns=new LocalTownRoutes(pvf);var catalog=new LocalDungeonCatalog(pvf,quests);
        Check.True(towns.DungeonGate(54,4)==77);
        var normal=await HopeHarlem(5936,5962,6045);
        var ordinary=normal.Account.Selected!;
        Check.True(!LocalOperationHope.Allowed(ordinary));
        var story=new LocalQuestsExecutor(normal.Store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),_=>null,new FoundationExecutor(),towns);
        async Task Quest(SessionCommand command,LocalGameplayStatus status)
        {
            var result=(LocalGameplayOutcome)normal.Apply(await story.ExecuteAsync(command,normal.Context,default)).Outcome!;
            Check.True(result.Result==status,result.Reason??result.Status);
        }
        await Quest(new LocalQuestAcceptCommand(6170),LocalGameplayStatus.Accepted);
        await Quest(new LocalQuestTriggerCommand(6170,0x10,0){HasExplicitTrigger=true},LocalGameplayStatus.Progressed);
        await Quest(new LocalQuestCompleteCommand(6170),LocalGameplayStatus.Completed);
        Check.True(LocalOperationHope.Allowed(normal.Account.Selected!));
        var f=await HopeHarlem(5936,5962,6045,6356);
        Check.True(LocalRaid.EntryFlags(f.Account.Selected!,true).ContainsKey(6170));
        var session=new LocalEntryExecutor(f.Store,new LocalEntryTests.SyntheticTemplates(),towns);
        var moved=f.Apply(await session.ExecuteAsync(new LocalTownChangeCommand(54,4,1080,210,5,54,1),f.Context,default));
        Check.True(moved.Outcome is LocalEntryOutcome {Status:LocalEntryStatus.TownAreaChanged});
        var entry=new LocalDungeonExecutor(f.Store,towns,catalog,session,f.Store,quests,true);
        async Task<LocalDungeonOutcome> Do(SessionCommand command)=>(LocalDungeonOutcome)f.Apply(await entry.ExecuteAsync(command,f.Context,default)).Outcome!;
        var selected=await Do(new LocalDungeonSelectCommand(0));
        Check.True(selected.Result==LocalDungeonStatus.SelectorOpened&&selected.Run.Permissions.Contains(8523u),selected.Reason??selected.Status);
        var entered=await Do(new LocalDungeonEnterCommand(8523,true,0));
        Check.True(entered.Result==LocalDungeonStatus.EntryStarted,entered.Reason??entered.Status);
        Check.Equal(LocalDungeonStatus.Loaded,(await Do(new LocalDungeonLoadedCommand())).Result);
        Check.True(f.Run is {Gate:77,Room.MapId:550040,Definition.Difficulty:2});
        Check.True(!f.Account.Selected!.Gameplay.Quests.Cleared.ContainsKey(6170));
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
    private static async Task HopeCliff()
    {
        var d=OperationHopeRouteTests.LoadLayouts()[1];
        var f=await HopeFixture(156);
        var entry=new LocalDungeonExecutor(f.Store,new HopeTowns(),new HopeCatalog(d),new FoundationExecutor(),f.Store,f.Quests,true);
        async Task<LocalDungeonStatus> Do(SessionCommand c)
            =>((LocalDungeonOutcome)f.Apply(await entry.ExecuteAsync(c,f.Context,default)).Outcome!).Result;
        Check.Equal(LocalDungeonStatus.EntryStarted,await Do(new LocalDungeonEnterCommand(8523,true,0)));
        Check.Equal(LocalDungeonStatus.Loaded,await Do(new LocalDungeonLoadedCommand()));
        for(ushort actor=402;actor<=422;actor++)await Kill(f,actor);
        Check.Equal(LocalDungeonStatus.RoomStarted,await Do(new LocalDungeonMoveCommand(0,0)));
        Check.Equal(LocalDungeonStatus.Loaded,await Do(new LocalDungeonLoadedCommand()));
        var room=f.Run.Room!;
        Check.Equal(550064u,room.MapId);
        Check.Equal(107002931u,room.Monsters[22].Code);
        for(ushort actor=423;actor<=442;actor++)await Kill(f,actor);
        var removal=f.Apply(await Combat(f,Report(443,ushort.MaxValue,7)));
        Check.True(removal.Outcome is LocalDungeonCombatOutcome {Result:LocalDungeonCombatStatus.Accepted,ExperienceAward:0});
        var cliff=new LocalDungeonMoveCommand(1,1);
        Check.Equal(LocalDungeonStatus.Rejected,await Do(cliff));
        Check.True((await Combat(f,Death(445,f.Account.Selected!.Id))).Outcome is LocalDungeonCombatOutcome {Result:LocalDungeonCombatStatus.Rejected});
        await Kill(f,444);
        Check.True(!f.Run.DeadActors.Contains(445)&&!f.Assets.Receipts.ContainsKey(LocalDungeonCombatRules.DeathKey(f.Run,room,445)));
        Check.Equal(LocalDungeonStatus.RoomStarted,await Do(cliff));
        Check.Equal(550043u,f.Run.Room!.MapId);
        Check.Equal((ushort)152,f.Account.Selected!.Gameplay.Progression.Fatigue);
        Check.True(!f.Run.DungeonCleared);
    }
    private static async Task HopeMissions()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var quests=new LocalQuestCatalog(pvf);
        quests.Prepare([6170,6171,6172,6173,6174,6175,6176,6177,6178,6179]);
        var items=new LocalPvfItemTemplates(pvf);items.Prepare([10307438]);
        var layouts=OperationHopeRouteTests.LoadLayouts();
        var missions=quests.All.Where(q=>q.HopeMission is not null).ToArray();
        Check.Equal(9,missions.Length);
        Check.Equal(4,missions.Count(q=>!q.HopeMission!.Arms.IsEmpty));
        var f=await HopeFixture(156);f.Quests=quests;
        var selecting=f.Run;f.Run=LocalDungeonState.Empty;
        var hero=f.Account.Selected!;
        foreach(var q in missions)
        {
            Check.True(q.Rewards is [{Template:10307438,Count:60}]);
            Check.True(LocalQuestsRules.AcceptanceIssue(hero with {Gameplay=hero.Gameplay with {Quests=LocalQuestState.Empty}},q,quests) is not null);
            Check.True(LocalQuestsRules.AcceptanceIssue(hero,q,quests) is null);
            foreach(var d in layouts)
                Check.True(d.Rooms.Any(r=>d.Hope!.Cells.TryGetValue(r.MapId,out var cell)&&cell.Mission==q.Id
                    &&cell.Area==q.HopeMission!.Area&&r.Monsters.Any(m=>m.Code==q.Data[2])));
        }
        var owner=new LocalQuestsExecutor(f.Store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),items.Get,new FoundationExecutor());
        async Task Quest(SessionCommand command,LocalGameplayStatus expected)
        {
            var result=(LocalGameplayOutcome)f.Apply(await owner.ExecuteAsync(command,f.Context,default)).Outcome!;
            Check.True(result.Result==expected,result.Reason??result.Status);
        }
        await Quest(new LocalQuestAcceptCommand(6171),LocalGameplayStatus.Accepted);
        await Quest(new LocalQuestCompleteCommand(6171),LocalGameplayStatus.Rejected);
        Check.Equal(1,f.Account.Selected!.Gameplay.Quests.Active.Count);
        f.Run=selecting;
        var entry=new LocalDungeonExecutor(f.Store,new HopeTowns(),new HopeCatalog(layouts[1]),new FoundationExecutor(),f.Store,quests,true);
        async Task<LocalDungeonStatus> Do(SessionCommand c)
            =>((LocalDungeonOutcome)f.Apply(await entry.ExecuteAsync(c,f.Context,default)).Outcome!).Result;
        Check.Equal(LocalDungeonStatus.EntryStarted,await Do(new LocalDungeonEnterCommand(8523,true,0)));
        Check.Equal(LocalDungeonStatus.Loaded,await Do(new LocalDungeonLoadedCommand()));
        for(ushort actor=402;actor<=422;actor++)await Kill(f,actor);
        Check.Equal(LocalDungeonStatus.RoomStarted,await Do(new LocalDungeonMoveCommand(0,0)));
        Check.Equal(LocalDungeonStatus.Loaded,await Do(new LocalDungeonLoadedCommand()));
        Check.Equal(550064u,f.Run.Room!.MapId);
        var marker=Report(443,ushort.MaxValue,7);
        Check.True(f.Apply(await Combat(f,marker)).Outcome is LocalDungeonCombatOutcome {Result:LocalDungeonCombatStatus.Accepted});
        for(ushort actor=423;actor<442;actor++)await Kill(f,actor);
        LocalActiveQuest Progress()=>f.Account.Selected!.Gameplay.Quests.Active[6171];
        Check.True(Progress().Remaining is [1]);
        var last=Death(442,hero.Id);
        (await Combat(f,last)).Prepared!.Dispose();
        Check.True(Progress().Remaining is [1]);
        await Kill(f,442);
        Check.True(Progress().Remaining is [0]&&Progress().Receipts.SetEquals([LocalDungeonCombatRules.DeathKey(f.Run,f.Run.Room!,442)]));
        Check.True(f.Apply(await Combat(f,last)).Outcome is LocalDungeonCombatOutcome {Result:LocalDungeonCombatStatus.Replay});
        Check.Equal(1,Progress().Receipts.Count);
        f.Run=LocalDungeonState.Empty;
        await Quest(new LocalQuestCompleteCommand(6171),LocalGameplayStatus.Completed);
        await Quest(new LocalQuestCompleteCommand(6171),LocalGameplayStatus.Completed);
        var saved=await f.Store.ReadAssetsAsync(f.Account,default);
        Check.True(saved.Items.Single(i=>i.Template.TemplateId==10307438).Count==60);
    }
    private static async Task HopeRun()
    {
        var layouts=OperationHopeRouteTests.LoadLayouts();
        var d=layouts[0];var f=await HopeFixture(156);
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var pvf=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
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
        // 一条路线不会经过所有分支，先核对四种检查器在 PVF 里的实际出生位。
        var checks=new HashSet<uint>();
        var checkerMaps=new HashSet<uint>();
        foreach(var layout in layouts)
        foreach(var map in layout.Rooms)
        for(int i=0;i<map.Monsters.Length;i++)
        {
            if(map.Monsters[i].Code is <109006519 or >109006522)continue;
            checks.Add(map.Monsters[i].Code);
            checkerMaps.Add(map.MapId);
            var run=f.Run with {Definition=layout,Room=map};
            var first=LocalDungeonNavigation.ActorBase(run);
            var actor=checked((ushort)(first+i));
            ushort Cleanup(ushort key,byte reason)=>LocalDungeonCombatRules.CommittedCleanupBoss(
                f.Account,f.Assets,run,map,cleanupActor:key,endingReport:Report(key,ushort.MaxValue,reason));
            Check.Equal(actor,Cleanup(actor,7));
            Check.True(!LocalDungeonCombatRules.RoomCleared(run with {DeadActors=[actor]},map));
            Check.Throws<InvalidDataException>(()=>Cleanup(actor,6));
            Check.Throws<InvalidDataException>(()=>Cleanup(first,7));
        }
        Check.Equal(4,checks.Count);
        Check.Equal(12,checkerMaps.Count);
        ushort expected=156,boss=0;
        int removals=0;
        for(int step=0;step<8;step++)
        {
            Check.Equal(LocalDungeonStatus.Loaded,(await Do(new LocalDungeonLoadedCommand())).Result);
            var room=f.Run.Room!;
            var first=LocalDungeonNavigation.ActorBase(f.Run);
            for(int i=0;i<room.Monsters.Length;i++)
            {
                var actor=checked((ushort)(first+i));
                bool checker=LocalOperationHope.Controller(d,room.Monsters[i]);
                var report=checker?Report(actor,ushort.MaxValue,7):Death(actor,f.Account.Selected!.Id);
                var effect=await Combat(f,report,drops:drops);
                Check.True(effect.Prepared is not null,((LocalDungeonCombatOutcome?)effect.Outcome)?.Reason??"Missing Hope combat preparation");
                var result=(LocalDungeonCombatOutcome)f.Apply(effect).Outcome!;
                if(checker)
                {
                    removals++;
                    Check.True(result.Result==LocalDungeonCombatStatus.Accepted&&result.ExperienceAward==0&&result.Drops.IsEmpty);
                    var receipt=LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,f.Run,room,actor);
                    Check.True(receipt.CleanupBossActor==actor&&receipt.ExperienceAward==0&&receipt.Drops.IsEmpty&&receipt.QuestDrop is null);
                    var replay=(LocalDungeonCombatOutcome)f.Apply(await Combat(f,report,drops:drops)).Outcome!;
                    Check.True(replay.Result==LocalDungeonCombatStatus.Replay&&replay.ExperienceAward==0&&replay.Drops.IsEmpty);
                }
                if(room.Monsters[i].Type==3)boss=actor;
            }
            Check.True(f.Run.ClearedRooms.Contains((room.X,room.Y)));
            Check.Equal(step==7,f.Run.DungeonCleared);
            if(step==7)break;
            var next=d.Rooms.Single(r=>r.MapId==d.Hope!.Cells[room.MapId].Exits[0]);
            var move=new LocalDungeonMoveCommand(next.X,next.Y);
            Check.Equal(LocalDungeonStatus.RoomStarted,(await Do(move)).Result);
            Check.Equal(LocalDungeonStatus.RoomReplay,(await Do(move)).Result);
            if(LocalOperationHope.Paid(d,next))expected-=4;
            Check.Equal(expected,f.Account.Selected!.Gameplay.Progression.Fatigue);
        }
        Check.True(removals>0);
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
        var shops=HopeShops(pvf,config.Settings);
        foreach(var layout in layouts)
        foreach(var terminal in layout.Rooms.Where(layout.IsBossRoom))
            shops.RequireDungeonShop(f.Account.Selected!,layout,terminal,1000,1000);
        var sell=new LocalCommerceExecutor(f.Store,shops,items,new FoundationExecutor());
        var item=assets.Items.Single(i=>i.Template.TemplateId==gear.Reward.Template!.TemplateId);
        var sale=new LocalSellCommand(452,1000,1000,[new(0,item.Slot,1)]);
        var sold=(LocalCommerceOutcome)f.Apply(await sell.ExecuteAsync(sale,f.Context,default)).Outcome!;
        Check.True(sold.Result==LocalCommerceStatus.Sold,sold.Reason??sold.Status);
        var after=await cold.ReadAssetsAsync(f.Account,default);
        Check.Equal(assets.Gold+shops.SalePrice(item.Template.TemplateId,f.Account.Selected!.Id),after.Gold);
        Check.True(!after.Items.Any(i=>i.InstanceId==item.InstanceId));
        Check.True(f.Run.DungeonCleared&&LocalHopeAdmission.CanClear(after,f.Run));
    }
}
