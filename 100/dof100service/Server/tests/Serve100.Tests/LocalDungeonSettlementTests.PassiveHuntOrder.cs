using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static async Task<Fixture> PassiveHuntRoomFixture(string name,LocalQuestCatalog catalog,LocalDungeonDefinition definition,
        LocalDungeonRoom room,ImmutableDictionary<ushort,LocalActiveQuest> active)
    {
        var fixtures=new LocalGameplayRulesTests.QuestCatalog(active.Keys.Select(id=>catalog.Get(id)!).ToArray());
        var f=await Seed(name,room,quests:fixtures,dungeonId:definition.Id);
        var selected=f.Account.Selected!;
        var character=selected with {Gameplay=selected.Gameplay with
            {Quests=selected.Gameplay.Quests with {Active=active}}};
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,character,f.Assets,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        f.Run=f.Run with {Definition=definition,Room=room,Gate=4,RewardLevel=selected.Level,
            Visited=ImmutableHashSet.Create((room.X,room.Y)),InitializedRooms=ImmutableHashSet.Create((room.X,room.Y))};
        return f;
    }
    private static LocalActiveQuest ActiveQuest(LocalQuestDefinition q,params uint[] remaining)
        =>new(q.Hash,remaining.ToImmutableArray(),ImmutableHashSet<string>.Empty);
    // 3455 破坏蚁穴：157/maze2 的 70229 是真正的阻塞 Boss 房，18568 两个放置都在本房，
    // 任务还需 5 个计数。这里假定前 3 个已在别房收走，只剩最后 2 个，模拟“先杀 Boss、
    // 后收被动物件”的真实次序。修复前 Boss 死亡立刻 DungeonCleared，余下 C39 全被拒。
    private static async Task BossRoomPassiveHuntOrder()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalQuestCatalog(resources);catalog.Prepare();
        var definitions=new LocalDungeonCatalog(resources,catalog).PreparedDefinitions();
        var quest=catalog.Get(3455)!;
        var definition=definitions.Single(d=>d.Id==157&&d.MazeIndex==2);
        var room=definition.Rooms.Single(r=>r.MapId==70229);
        Check.Equal(2,room.PassiveObjectCodes.Count(code=>code==18568));
        var active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(quest.Id,ActiveQuest(quest,2));
        var f=await PassiveHuntRoomFixture("boss-passive-hunt-order",catalog,definition,room,active);
        ushort first=LocalDungeonNavigation.ActorBase(f.Run with {Room=room});
        for(int i=0;i<room.Monsters.Length;i++)
        {
            if(!room.Monsters[i].BlocksRoom)continue;
            var effect=await Combat(f,Death((uint)(first+i),f.Account.Selected!.Id));
            Check.True(effect.Prepared is not null,((LocalDungeonCombatOutcome?)effect.Outcome)?.Reason??"blocking death was not prepared");
            var blocked=(LocalDungeonCombatOutcome)f.Apply(effect).Outcome!;
            Check.Equal(LocalDungeonCombatStatus.Accepted,blocked.Result);
        }
        Check.True(!f.Run.DungeonCleared,"boss room cleared while a passive hunt target was still pending");
        Check.True(f.Run.ClearedRooms.Contains((room.X,room.Y)));
        Check.Equal(2U,f.Account.Selected!.Gameplay.Quests.Active[quest.Id].Remaining[0]);
        for(byte n=1;n<=2;n++)
        {
            var effect=await Combat(f,Death(18568,ushort.MaxValue,opaque:n));
            Check.True(effect.Prepared is not null,((LocalDungeonCombatOutcome?)effect.Outcome)?.Reason??$"passive report {n} was not prepared");
            var outcome=(LocalDungeonCombatOutcome)f.Apply(effect).Outcome!;
            Check.Equal(LocalDungeonCombatStatus.Accepted,outcome.Result);
            Check.Equal((uint?)18568,outcome.PassiveObjectCode);
            Check.Equal(2U-n,f.Account.Selected.Gameplay.Quests.Active[quest.Id].Remaining[0]);
            if(n==1)Check.True(!f.Run.DungeonCleared,"run cleared before the last passive hunt target");
        }
        Check.True(f.Run.DungeonCleared,"last passive hunt target did not establish the withheld clear");
        Check.True(f.Run.ClearedRooms.Contains((room.X,room.Y)));
        ushort target=LocalDungeonSettlementRules.ScriptedSettlementActor(f.Run)??throw new Exception("missing defeated boss");
        var confirmation=Confirmation(target,f.Account.Selected!.Id);
        var last=f.Assets.Receipts.Values.Where(r=>r.Key.StartsWith(LocalDungeonCombatRules.PassiveKey(f.Run,room,18568)+":",StringComparison.Ordinal))
            .MaxBy(r=>r.Revision)!;
        var missing=f.Assets with {Receipts=f.Assets.Receipts.Remove(last.Key)};
        Check.Throws<InvalidDataException>(()=>LocalDungeonSettlementRules.Proof(f.Account,missing,f.Run,target,confirmation.CompleteBody));
        Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,confirmation)).Result);
        Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,Play())).Result);
        long revision=f.Assets.Revision;
        Check.Equal(LocalDungeonSettlementStatus.ResultReplay,(await Execute(f,Play())).Result);
        Check.Equal(revision,f.Assets.Revision);
    }
    // 3347 把治疗剂交给诺诺拉：3425 是它的首个子任务。61/maze5 的 76331 只连接 3425
    // （不连接父任务 3347），3425 要打掉的 109001851 是宽被动物件。修复前该 C39 因
    // “父任务不在 QuestConnections”被静默跳过，3347→3348 主线永远差一步。
    private static async Task MinettePassiveChildCredits()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalQuestCatalog(resources);catalog.Prepare();
        var definitions=new LocalDungeonCatalog(resources,catalog).PreparedDefinitions();
        var parent=catalog.Get(3347)!;var child=catalog.Get(3425)!;
        var definition=definitions.Single(d=>d.Id==61&&d.MazeIndex==5);
        var room=definition.Rooms.Single(r=>r.MapId==76331);
        Check.True(definition.QuestConnections.Contains(child.Id));
        Check.True(!definition.QuestConnections.Contains(parent.Id));
        Check.True(room.PassiveObjectCodes.Contains(109001851u));
        var active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty
            .Add(parent.Id,ActiveQuest(parent,1)).Add(child.Id,ActiveQuest(child,1));
        var f=await PassiveHuntRoomFixture("minette-passive-child",catalog,definition,room,active);
        var effect=await Combat(f,Death(109001851,ushort.MaxValue));
        Check.True(effect.Prepared is not null,((LocalDungeonCombatOutcome?)effect.Outcome)?.Reason??"3425 passive report was not prepared");
        var outcome=(LocalDungeonCombatOutcome)f.Apply(effect).Outcome!;
        Check.Equal(LocalDungeonCombatStatus.Accepted,outcome.Result);
        Check.Equal((uint?)109001851,outcome.PassiveObjectCode);
        Check.True(outcome.QuestChanged);
        Check.Equal(0U,f.Account.Selected!.Gameplay.Quests.Active[child.Id].Remaining[0]);
        Check.True(f.Account.Selected.Gameplay.Quests.Active[parent.Id].Remaining.Length==1);
        Check.True(!f.Run.DungeonCleared,"3425 room cleared while its blocking boss is alive");
        ushort first=LocalDungeonNavigation.ActorBase(f.Run with {Room=room});
        for(int i=0;i<room.Monsters.Length;i++)
        {
            if(!room.Monsters[i].BlocksRoom)continue;
            var blocked=await Combat(f,Death((uint)(first+i),f.Account.Selected.Id));
            Check.True(blocked.Prepared is not null,((LocalDungeonCombatOutcome?)blocked.Outcome)?.Reason??"3425 blocking death was not prepared");
            var ended=(LocalDungeonCombatOutcome)f.Apply(blocked).Outcome!;
            Check.Equal(LocalDungeonCombatStatus.Accepted,ended.Result);
        }
        Check.True(f.Run.DungeonCleared,"3425 room did not clear after both its object and blocking boss died");

        // 反向次序：先杀 76331 的 Type3 dummy 75099，再报宽被动物件 109001851。
        // 修复前 Boss 先写 DungeonCleared，3425 的 C39 永远被拒。
        var second=await PassiveHuntRoomFixture("minette-passive-child-boss-first",catalog,definition,room,active);
        ushort boss=LocalDungeonNavigation.ActorBase(second.Run with {Room=room});
        int bossIndex=room.Monsters.IndexOf(room.Monsters.Single(m=>m.BlocksRoom));
        var firstBoss=await Combat(second,Death((uint)(boss+bossIndex),second.Account.Selected!.Id));
        Check.True(firstBoss.Prepared is not null,((LocalDungeonCombatOutcome?)firstBoss.Outcome)?.Reason??"3425 dummy boss death was not prepared");
        var bossOutcome=(LocalDungeonCombatOutcome)second.Apply(firstBoss).Outcome!;
        Check.Equal(LocalDungeonCombatStatus.Accepted,bossOutcome.Result);
        Check.True(!second.Run.DungeonCleared,"3425 cleared while its passive object was pending");
        var late=await Combat(second,Death(109001851,ushort.MaxValue));
        Check.True(late.Prepared is not null,((LocalDungeonCombatOutcome?)late.Outcome)?.Reason??"3425 late passive report was not prepared");
        var lateOutcome=(LocalDungeonCombatOutcome)second.Apply(late).Outcome!;
        Check.Equal(LocalDungeonCombatStatus.Accepted,lateOutcome.Result);
        Check.Equal(0U,second.Account.Selected!.Gameplay.Quests.Active[child.Id].Remaining[0]);
        Check.True(second.Run.DungeonCleared,"3425 did not clear after its late passive object died");
    }
    private static Task HuntResumeShapes()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalQuestCatalog(resources);catalog.Prepare();
        foreach(var (parent,child) in new (ushort Parent,ushort Child)[]{(3458,3472),(3640,3687),(3748,3767)})
        {
            var parentQuest=catalog.Get(parent)!;var childQuest=catalog.Get(child)!;
            Check.True(parentQuest.Kind==LocalQuestKind.QuestClear&&parentQuest.Subtype==2);
            Check.True(parentQuest.Children.Contains(child));
            Check.True(childQuest.Parent==parent);
            Check.True(LocalQuestsRules.IsResumableHuntChild(childQuest),$"{parent}->{child}");
        }
        foreach(ushort id in new ushort[]{3473,3686,3688,3766,3425,3457})
            if(catalog.Get(id) is {} quest)
                Check.True(!LocalQuestsRules.IsResumableHuntChild(quest),$"unexpected hunt resume child {id}");
        return Task.CompletedTask;
    }
    private static Task DailyCollectionsSupported()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalQuestCatalog(resources);catalog.Prepare();
        foreach(ushort id in new ushort[]{4111,4112,8557})
        {
            var quest=catalog.Get(id);
            Check.True(quest is not null,$"daily collection {id} is absent");
            Check.True(quest!.UnsupportedReason is null,$"daily collection {id}: {quest.UnsupportedReason}");
            Check.True(quest.Kind==LocalQuestKind.Seeking&&LocalDailyQuestRules.Supported(quest));
        }
        var daily=catalog.Get(4111)!;
        var material=daily.Materials.Single();
        var template=new LocalItemTemplate(material.Template,LocalItemKind.Stackable,104,135,ushort.MaxValue,999,0,1,ushort.MaxValue,new('A',64));
        LocalItemAsset Stack(ushort slot,uint count,bool locked=false,byte location=0)
            =>new(Guid.NewGuid(),template,count,location,slot,new(0,0,Locked:locked),[],[]);
        var bag=new LocalAssetsSnapshot(Guid.NewGuid(),1,1,1,[])
            {Items=[Stack(104,3),Stack(105,2),Stack(106,6,true),Stack(0,50,location:2)]};
        Check.Equal((material.Template,5UL,6UL),LocalQuestsRules.DailyShortages(bag,daily).Single());
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.Materials(bag,daily));
        Check.True(!LocalQuestsRules.DailyShortages(bag,daily with {Grade="epic"}).Any());
        bag=bag with {Items=bag.Items.Add(Stack(107,5))};
        Check.True(!LocalQuestsRules.DailyShortages(bag,daily).Any());
        Check.Equal(3,LocalQuestsRules.Materials(bag,daily).Length);
        return Task.CompletedTask;
    }
}
