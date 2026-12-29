using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    // 保留 PVF 生成行顺序。敌对行按退场顺序列出，Battle 是必须实际击杀的行，Movie=0 表示 ACT 直接退场。
    private sealed record StoryTarget(ushort Quest,uint Dungeon,uint Source,uint Map,uint[] Codes,int[] Enemies,uint Movie,int? Battle=null);

    private static async Task StoryTargetLayers()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var quests=new LocalQuestCatalog(pvf);quests.Prepare();
        var routes=new LocalDungeonCatalog(pvf,quests).PreparedDefinitions();
        var failures=new List<Exception>();
        var current=TownRouteCatalogTests.Character(100,3877);
        Check.True(quests.Get(3878) is null);
        foreach(ushort orphan in new ushort[]{3879,3880})
            Check.True(quests.Get(orphan) is {Parent:3878} old&&LocalQuestsRules.AcceptanceIssue(current,old,quests) is not null);
        Check.True(quests.Get(3881)!.Required.Any(group=>group.SequenceEqual(new ushort[]{3877})));
        foreach(var row in new StoryTarget[]{
            new(3151,1000,76186,76187,[75100],[0],0),
            new(3675,77,313098,313099,[70216],[0],0),
            new(3881,195,70575,70574,[70208],[0],0,0),
            new(6032,291100319,59913,59914,[70215],[0],0),
            new(6305,9610,655507,655508,[107013248,109008518,107009976,63821,109008552],[3],4110),
            new(7900,42,655552,655553,[323],[0],0,0),
            new(7903,195,655566,655567,[6111],[0],0,0),
            new(7904,9611,655571,655572,[70216],[0],4155),
            new(7909,92,655627,655628,[63821],[0],4247),
            new(7924,36,655955,655956,[107000153],[0],4533),
            new(7951,9619,655642,655643,[75099],[0],0),
            new(7958,311,655666,655667,[63821,109008615],[0],0),
            new(7965,9613,655536,655577,[70216,107012139],[0],4130),
            new(7966,9613,655540,655576,[107012137,70216],[1,0],4133,0),
            new(7972,9616,655745,655744,[65488,109008602,109008623],[1],4345),
            new(7996,291100317,292105261,292105275,
                [107012880,107012892,107012889,107012890,107012890,107012889,107012882,107012893,107012894,107012895],[2,5,4,3],3006,3),
            new(12303,100000326,100001120,100001121,[109011598,109011599,109011600,109011598],[0,1,2,3],0),
            new(12307,100000326,100001167,100001168,[75100,109011616,109011615,109011064,109011617],[0],0),
            new(12319,100000336,100001302,100001303,[75100,109011650,109011616],[0],13952),
            new(12391,100000623,100002318,100002319,[109012510,109012530,109012533,109012536,75099],[4],12940),
            new(12401,100000629,100002508,100002509,[109012510,109012530,109012533,109012536,75099,75099],[4,5],12941)})
        {
            var definition=routes.Single(d=>d.Id==row.Dungeon&&d.QuestConnections.Contains(row.Quest));
            var source=definition.Rooms.Single(r=>r.MapId==row.Source);
            var stage=source.CinematicLayer??throw new Exception($"{row.Quest} missing layer {row.Map}");
            bool shared=row.Quest==6032,opening=row.Quest==12303;
            var goal=shared?definition.Rooms.Single(definition.IsBossRoom):stage;
            Check.True(quests.Get(row.Quest)!.Data[0]==(opening?100001127u:row.Map)&&stage.MapId==row.Map&&goal.MapId==row.Map
                &&definition.IsBossRoom(goal)==!opening&&!stage.PresentationOnly&&stage.IndependentStage==!shared&&stage.SharedDestination==shared,
                $"{row.Quest} wrong target layer {row.Source} -> {row.Map}");
            Check.True(!LocalDungeonCombatRules.QuestRoomMaps(definition,source).Contains(row.Map),
                $"{row.Quest} source room must not credit the layer");
            Check.True(stage.Monsters.Select(m=>m.Code).SequenceEqual(row.Codes)&&stage.Monsters.SequenceEqual(goal.Monsters),
                $"{row.Quest} actor projection on {row.Map}");
            var run=new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,162,[definition.Id],definition,123){Room=source};
            ushort first=LocalDungeonNavigation.ActorBase(run with {Room=goal});
            Check.Equal(first,LocalDungeonNavigation.SceneActorBase(run with {InCinematicLayer=true}));
            if(shared)Check.True(stage.CinematicDestroys.IsEmpty&&!definition.IsBossRoom(source));
            else Check.Equal((int)first,LocalDungeonNavigation.ActorBase(run)+source.Monsters.Length+source.Companions.Length);
            if(row.Quest==7924)Check.True(stage.Companions is [{Code:31111,Type:5,ScriptIndex:0,CreditsPlayerKills:false}]);
            if(row.Quest is 7900 or 7903)
                Check.True(stage.Companions.IsEmpty&&stage.Monsters is [{AiScriptIndex:0,Type:3,BlocksRoom:true,Dummy:false}]);
            if(opening)CheckMovieTeams(run,7,8,9,10);
            CheckMovieTeams(run with {Room=goal},row.Enemies);
            for(int i=0;i<goal.Monsters.Length;i++)
            {
                bool enemy=row.Enemies.Contains(i);
                var actor=goal.Monsters[i];
                Check.True(actor.BlocksRoom==enemy&&actor.StoryFriend==!enemy,$"{row.Quest} actor {i} team or blocking");
                if(!enemy)continue;
                var rule=LocalDungeonCinematicDestroy.Rule(goal,i);
                bool combat=opening||i==row.Battle;
                Check.True(combat?rule is null&&!actor.Dummy:rule is {Hash.Length:64}&&rule.Movie==row.Movie
                    &&(row.Movie==0?rule.ActionTarget==actor.Code:rule.ActionTarget is null),
                    $"{row.Quest} actor {i} expected {(combat?"combat":$"destroy {row.Movie}")}");
            }
            try{await ReplayStoryTarget(quests,definition,source,goal,row);}
            catch(Exception e){failures.Add(new InvalidOperationException($"Story {row.Quest}: {e.Message}",e));}
        }
        if(failures.Count>0)throw new AggregateException(failures);
    }

    private static async Task ReplayStoryTarget(LocalQuestCatalog quests,LocalDungeonDefinition definition,
        LocalDungeonRoom source,LocalDungeonRoom goal,StoryTarget row)
    {
        ushort id=row.Quest;
        var quest=quests.Get(id)!;
        var f=await StoryActor(80,3,100,quest.Required.SelectMany(group=>group).Distinct().ToArray());
        f.Quests=quests;
        if(id is 12401 or 12319)
        {
            Sql(f.Path,id==12401?"UPDATE local_entry_characters SET job=4":"UPDATE local_entry_characters SET job=13");
            f.Account=await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
            f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
        }
        var hero=f.Account.Selected!;
        if(id==12401)hero=hero with {Gameplay=hero.Gameplay with {Progression=hero.Gameplay.Progression with {GrowType=4}}};
        hero=LocalQuestsRules.Accept(hero,f.Assets,quest,quests);
        using(var save=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,hero,f.Assets,default))
        {save.Commit();f.Account=save.ProposedAccount;f.Assets=save.ProposedAssets;}
        int gate=id switch {6032 or 7996=>49,7900=>6,7951=>4,7966=>39,_=>162};
        f.Run=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,hero.Id,LocalDungeonPhase.Loading,gate,[definition.Id],definition,123)
            {RunId=Guid.NewGuid(),RewardLevel=100,Room=source,Visited=[(source.X,source.Y)]};
        void Pending()
        {
            Check.True(!f.Run.DungeonCleared&&LocalDungeonSettlementRules.ScriptedSettlementActor(f.Run) is null
                &&f.Account.Selected!.Gameplay.Quests.Active[id].Remaining is [1],$"{id} advanced before the last target");
        }
        var entry=new LocalDungeonExecutor(f.Store,new ExitTowns(),new ExitCatalog(definition),new FoundationExecutor(),f.Store,quests,true);
        async Task Navigate(SessionCommand command,LocalDungeonStatus expected)
        {
            var outcome=(LocalDungeonOutcome)f.Apply(await entry.ExecuteAsync(command,f.Context,default)).Outcome!;
            Check.True(outcome.Result==expected,$"{id} {command} {outcome.Reason??outcome.Status}");
            Pending();
        }
        async Task Report(int slot,bool battle)
        {
            Pending();
            var removal=CinematicReport(f,slot);
            var report=battle?Death(removal.ActorKey,hero.Id):removal;
            if(!battle&&f.Run.Room==goal)
                CombatRejected(await Combat(f,Death(removal.ActorKey,ushort.MaxValue)),$"{id} unowned death on movie slot {slot}");
            var result=(LocalDungeonCombatOutcome)f.Apply(await Combat(f,report)).Outcome!;
            Check.True(result.Result==LocalDungeonCombatStatus.Accepted,$"{id} map={f.Run.Room!.MapId} slot={slot} {result.Reason??result.Status}");
            if(f.Run.Room!.Monsters[slot].AiScriptIndex is not null)Check.True(result.ExperienceAward==0&&result.Drops.IsEmpty);
            Check.True(battle?result.ProvenanceVersion!=LocalDungeonCinematicDestroy.Version:
                result.ProvenanceVersion==LocalDungeonCinematicDestroy.Version&&result.ExperienceAward==0&&result.Drops.IsEmpty);
            long revision=f.Assets.Revision;
            Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,report)).Outcome!).Result);
            Check.Equal(revision,f.Assets.Revision);
        }
        await Navigate(new LocalDungeonLoadedCommand(),LocalDungeonStatus.Loaded);
        var move=new LocalDungeonMoveCommand(source.X,source.Y){Layer=true,Sequence=1};
        byte[] required=id switch
        {
            3151=>[0,1],3675 or 7904 or 7972 or 12307 or 12319=>[0],
            6305 or 7924=>[1],7903 or 7965=>[0,1,2,3,4],7996=>[0,1,2,3,4,5,6,7,8],
            12303=>[7,8,9,10],
            12391 or 12401=>[4],_=>[]
        };
        Check.True(source.TransitionDeaths.SequenceEqual(required),$"{id} wrong transition dependencies");
        if(required.Length!=0)
        {
            // 12920/12938 开场销毁 5、3，随后由 4 号首领的死亡电影切层。
            // 3003 只检查 0..8 号敌人，不能等待同房的其余演员。
            if(id is 12391 or 12401){await Report(5,false);await Report(3,false);}
            foreach(byte slot in required[..^1])await Report(slot,true);
            await Navigate(move,LocalDungeonStatus.LayerDeferred);
            var drain=new LocalDungeonDrainWisdomLayerCommand(f.Run.RunId,1);
            await Navigate(drain,LocalDungeonStatus.LayerSkipped);
            await Report(required[^1],true);
            if(id==12303)await Navigate(new LocalDungeonMoveCommand(1,1),LocalDungeonStatus.Rejected);
            await Navigate(drain,LocalDungeonStatus.RoomStarted);
        }
        else
        {
            Check.True(source.TransitionDeaths.IsEmpty);
            await Navigate(move,LocalDungeonStatus.RoomStarted);
        }
        ushort layerFirst=LocalDungeonNavigation.SceneActorBase(f.Run);
        Check.True(f.Run.InCinematicLayer&&f.Run.Scene!.MapId==row.Map);
        var early=Death((uint)(layerFirst+row.Enemies[0]),ushort.MaxValue);
        long before=f.Assets.Revision;
        f.Apply(await Combat(f,early with {CompleteBody=early.CompleteBody.SetItem(68,7)}));
        Check.True(f.Assets.Revision==before&&!f.Run.DeadActors.Contains((ushort)early.ActorKey));
        await Navigate(new LocalDungeonLoadedCommand(),LocalDungeonStatus.Loaded);
        Check.True(!f.Run.InCinematicLayer&&f.Run.Room==goal&&LocalDungeonNavigation.ActorBase(f.Run)==layerFirst);
        await Navigate(move with {Sequence=2},LocalDungeonStatus.Rejected);
        if(id==12303)
        {
            var next=new LocalDungeonMoveCommand(1,1);
            foreach(int slot in row.Enemies[..^1])await Report(slot,true);
            await Navigate(next,LocalDungeonStatus.Rejected);
            await Report(row.Enemies[^1],true);
            await Navigate(next,LocalDungeonStatus.RoomStarted);
            await Navigate(new LocalDungeonLoadedCommand(),LocalDungeonStatus.Loaded);
            Check.Equal(100001122u,f.Run.Room!.MapId);
            foreach(int slot in Enumerable.Range(0,f.Run.Room!.Monsters.Length))await Report(slot,true);
            await Navigate(new LocalDungeonMoveCommand(source.X,source.Y),LocalDungeonStatus.RoomStarted);
            await Navigate(new LocalDungeonLoadedCommand(),LocalDungeonStatus.Loaded);
            Check.True(f.Run.Room==goal&&LocalDungeonNavigation.ActorBase(f.Run)==layerFirst
                &&LocalDungeonCombatRules.RoomCleared(f.Run,goal));
            return;
        }
        // 12941 第 4 行消失后仍有同码的第 5 行。3006 的 POS 3 不能当作 MONSTER 3。
        int[] order=id==12401?[1,4,3,2,0,5]:row.Enemies;
        foreach(int slot in order)await Report(slot,slot==row.Battle);
        Check.True(f.Run.DungeonCleared&&f.Account.Selected!.Gameplay.Quests.Active[id].Remaining is [0],$"{id} did not clear {row.Map}");
        var cold=await f.Store.ReadAssetsAsync(f.Account,default);
        LocalQuestsRules.RequireCompletedDungeonObjective(f.Account.Selected!,cold,quest,quests,f.Run,f.Account);
        ushort target=LocalDungeonSettlementRules.ScriptedSettlementActor(f.Run)??throw new Exception($"{id} missing settlement actor");
        Check.True(row.Enemies.Contains(target-LocalDungeonNavigation.ActorBase(f.Run)));
        var confirm=Confirmation(target,hero.Id);
        var entered=await Execute(f,confirm);
        Check.True(entered.Result==LocalDungeonSettlementStatus.Entered,$"{id} {entered.Reason??entered.Status}");
        Check.Equal(LocalDungeonSettlementStatus.EntryReplay,(await Execute(f,confirm)).Result);
    }
}
