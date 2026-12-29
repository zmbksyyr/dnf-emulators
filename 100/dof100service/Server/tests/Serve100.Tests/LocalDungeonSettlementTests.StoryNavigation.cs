using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static async Task StoryNavigation()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var quests=new LocalQuestCatalog(resources);quests.Prepare();
        var definitions=new LocalDungeonCatalog(resources,quests).PreparedDefinitions();
        LocalDungeonDefinition Route(uint id,ushort quest)
            =>definitions.SingleOrDefault(d=>d.Id==id&&d.QuestConnections.Contains(quest))
                ??throw new InvalidDataException($"Missing story route {quest} / {id}");
        await StoryObjectiveChecks(quests,Route(400000186,8720));
        foreach(bool early in new[]{false,true})
        {
            var d=Route(100002482,12421);
            var room=d.Rooms.Single(d.IsBossRoom);
            var finale=room.CinematicLayer!;
            Check.True(finale is {MapId:100003347,Monsters:[{Code:109010981,BlocksRoom:false},{Code:75099,BlocksRoom:false}]});
            var f=await Seed("throne-finale",room,quests:new LocalGameplayRulesTests.QuestCatalog(quests.Get(12421)!),dungeonId:d.Id);
            var player=f.Account.Selected!;
            using(var setup=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,player with {Level=100,
                Gameplay=player.Gameplay with {Quests=player.Gameplay.Quests with {Cleared=player.Gameplay.Quests.Cleared.Add(12420,1)}}},f.Assets,default))
            {setup.Commit();f.Account=setup.ProposedAccount;f.Assets=setup.ProposedAssets;}
            f.Run=f.Run with {Gate=197,RewardLevel=100,Definition=d,Room=room,InitializedRooms=[(room.X,room.Y)],Visited=[(room.X,room.Y)]};
            var executor=new LocalDungeonExecutor(f.Store,new ExitTowns(),new ExitCatalog(d),new FoundationExecutor(),f.Store,f.Quests,true);
            async Task<LocalDungeonStatus> Navigate(SessionCommand command)
                =>((LocalDungeonOutcome)f.Apply(await executor.ExecuteAsync(command,f.Context,default)).Outcome!).Result;
            Check.Equal(1U,f.Account.Selected!.Gameplay.Quests.Active[12421].Remaining[0]);
            ushort first=LocalDungeonNavigation.ActorBase(f.Run);
            // 现场停在 309 的 C39。直接切层会遗漏战斗与战令共用的 SQLite 提交。
            Check.Equal(9,room.Monsters.Length);
            for(int i=0;i<room.Monsters.Length;i++)
            {
                ushort victim=checked((ushort)(first+i));
                await Kill(f,victim);
                var death=LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,f.Run,room,victim);
                Check.True(!death.RoomCleared&&!death.DungeonCleared);
                Check.True(!f.Run.ClearedRooms.Contains((room.X,room.Y))&&!f.Run.DungeonCleared);
                Check.Equal(1U,f.Account.Selected!.Gameplay.Quests.Active[12421].Remaining[0]);
            }
            Check.Equal(LocalDungeonStatus.RoomStarted,await Navigate(new LocalDungeonMoveCommand(0,0){Layer=true,Sequence=2}));
            ushort actor=LocalDungeonNavigation.SceneActorBase(f.Run);
            Check.True(actor>=first+room.Monsters.Length);
            async Task<LocalDungeonCombatOutcome> Remove(ushort id,byte reason=7)
            {
                var report=Death(id,ushort.MaxValue);
                report=report with {CompleteBody=report.CompleteBody.SetItem(68,reason)};
                return (LocalDungeonCombatOutcome)f.Apply(await Combat(f,report)).Outcome!;
            }
            ushort terminal=checked((ushort)(actor+1));
            Check.Equal(LocalDungeonCombatStatus.Rejected,(await Remove(first)).Result);
            Check.Equal(LocalDungeonCombatStatus.Rejected,(await Remove(terminal,5)).Result);
            if(early)Check.Equal(LocalDungeonCombatStatus.Accepted,(await Remove(terminal)).Result);
            Check.True(!f.Run.DungeonCleared);
            Check.Equal(LocalDungeonStatus.Loaded,await Navigate(new LocalDungeonLoadedCommand()));
            Check.Equal(actor,LocalDungeonNavigation.ActorBase(f.Run));
            if(!early)
            {
                Check.Equal(LocalDungeonCombatStatus.Accepted,(await Remove(actor)).Result);
                Check.Equal(1U,f.Account.Selected!.Gameplay.Quests.Active[12421].Remaining[0]);
                Check.True(!f.Run.DungeonCleared);
                Check.Equal(LocalDungeonStatus.LoadReplay,await Navigate(new LocalDungeonLoadedCommand()));
                var result=await Remove(terminal,0);
                Check.Equal(LocalDungeonCombatStatus.Accepted,result.Result);
                Check.True(result.QuestChanged&&result.DungeonClearCommitted&&result.ExperienceAward==0&&result.Drops.IsEmpty);
            }
            Check.True(f.Run.DungeonCleared);
            Check.Equal(0U,f.Account.Selected!.Gameplay.Quests.Active[12421].Remaining[0]);
            var quest=quests.Get(12421)!;
            LocalQuestsRules.RequireCompletedDungeonObjective(f.Account.Selected,f.Assets,quest,f.Quests,f.Run,f.Account);
            LocalQuestsRules.RequireCompletedDungeonObjective(f.Account.Selected,f.Assets,quest,f.Quests);
            Check.Throws<InvalidDataException>(()=>LocalQuestsRules.RequireCompletedDungeonObjective(f.Account.Selected,
                f.Assets with {Receipts=f.Assets.Receipts.Remove(LocalDungeonCombatRules.RoomKey(f.Run,finale))},
                quest,f.Quests,f.Run,f.Account));
            Check.Equal((ushort?)0,LocalDungeonSettlementRules.ScriptedSettlementActor(f.Run));
            Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,Confirmation(0,f.Account.Selected!.Id))).Result);
            long revision=f.Assets.Revision;
            Check.Equal(LocalDungeonCombatStatus.Replay,(await Remove(terminal)).Result);
            Check.Equal(LocalDungeonStatus.LoadReplay,await Navigate(new LocalDungeonLoadedCommand()));
            Check.Equal(revision,f.Assets.Revision);
            Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,Play())).Result);
            Check.Equal(LocalDungeonSettlementStatus.ResultReplay,(await Execute(f,Play())).Result);
            // 分别验证副本内交付和掉线后从持久化进度交付。C34 重放不重发奖励，C31 可以接下一环。
            if(early)
            {
                f.Store=new(f.Path);
                f.Account=await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
                f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
                f.Run=LocalDungeonState.Empty;
                f.Settlement=null;
            }
            var handIn=new LocalQuestsExecutor(f.Store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),_=>null,new FoundationExecutor());
            async Task<LocalGameplayOutcome> Submit(SessionCommand command)
                =>(LocalGameplayOutcome)f.Apply(await handIn.ExecuteAsync(command,f.Context,default)).Outcome!;
            var claim=await Submit(new LocalQuestCompleteCommand(12421));
            Check.True(claim.Result==LocalGameplayStatus.Completed,claim.Reason??"12421 completion failed");
            Check.True(f.Account.Selected!.Gameplay.Quests.Cleared.ContainsKey(12421));
            revision=f.Assets.Revision;
            Check.Equal(LocalGameplayStatus.Completed,(await Submit(new LocalQuestCompleteCommand(12421))).Result);
            Check.Equal(revision,f.Assets.Revision);
            var next=await Submit(new LocalQuestAcceptCommand(12422));
            Check.True(next.Result==LocalGameplayStatus.Accepted,next.Reason??"12422 acceptance failed");
        }
        foreach(var (quest,id,map,scene) in new (ushort,uint,uint,uint)[]{
            (3204,24,53480,53501),(3214,26,53530,53544),(3444,148,53654,53662),
            (3599,96,76114,76113),(12147,291100432,292106830,100000294),
            (12165,100000006,292106929,100000295),(12368,100000497,100001824,100001965)})
        {
            var definition=Route(id,quest);
            var room=LocalDungeonNavigation.OrderedRooms(definition).Single(r=>r.MapId==map);
            var layer=room.CinematicLayer??throw new InvalidDataException($"Missing cinematic scene for {quest}");
            Check.Equal(scene,layer.MapId);
            Check.True(layer.Monsters.All(m=>!m.BlocksRoom));
            Check.True(layer.Companions.All(c=>!c.CreditsPlayerKills));
            if(quest==3214)Check.True(layer.Companions.Select(c=>c.Code).SequenceEqual(new uint[]{2010,2001}));
            if(quest==3444)Check.Equal(4,layer.Monsters.Length);
            if(quest==3599)Check.Equal(9,layer.Monsters.Length);
            var f=await Seed($"story-scene-{quest}",room,dungeonId:id);
            f.Run=f.Run with {Definition=definition,Room=room,InitializedRooms=[],Visited=[(room.X,room.Y)]};
            var executor=new LocalDungeonExecutor(f.Store,new ExitTowns(),new ExitCatalog(definition),new FoundationExecutor());
            async Task<LocalDungeonOutcome> Navigate(SessionCommand command)
                =>(LocalDungeonOutcome)f.Apply(await executor.ExecuteAsync(command,f.Context,default)).Outcome!;
            LocalDungeonMoveCommand Flip(ushort sequence)=>new(room.X,room.Y){Layer=true,Sequence=sequence};
            Check.Equal(LocalDungeonStatus.Rejected,(await Navigate(Flip(1))).Result);
            f.Run=f.Run with {InitializedRooms=[(room.X,room.Y)],DungeonCleared=quest==3599};
            Check.Equal(LocalDungeonStatus.RoomStarted,(await Navigate(Flip(2))).Result);
            Check.Equal(scene,f.Run.Scene!.MapId);
            Check.True(f.Run.CreateCurrentRoom);
            Check.Equal((byte)1,f.Run.TransitionMode);
            Check.Equal(LocalDungeonStatus.Loaded,(await Navigate(new LocalDungeonLoadedCommand())).Result);
            Check.Equal(LocalDungeonStatus.Rejected,(await Navigate(Flip(2))).Result);
            Check.Equal(LocalDungeonStatus.RoomStarted,(await Navigate(Flip(3))).Result);
            Check.Equal(map,f.Run.Scene!.MapId);
            Check.True(!f.Run.CreateCurrentRoom);
            var n29=LocalDungeonPackets.Start(new(id,definition.MazeIndex,definition.BossX,definition.BossY,
                room.X,room.Y,map,f.Run.Seed,[],CreateRoom:f.Run.CreateCurrentRoom){TransitionMode=f.Run.TransitionMode});
            Check.Equal(16,n29.Length);Check.Equal((byte)2,n29[2]);Check.Equal((byte)0,n29[13]);
            Check.Equal(LocalDungeonStatus.Loaded,(await Navigate(new LocalDungeonLoadedCommand())).Result);
            f.Run=f.Run with {DungeonCleared=true};
            Check.Equal(LocalDungeonStatus.Rejected,(await Navigate(Flip(4))).Result);
            Check.Equal(LocalDungeonStatus.Rejected,(await Navigate(new LocalDungeonMoveCommand(0,1))).Result);
            Check.True(f.Run.DungeonCleared&&!f.Run.InCinematicLayer&&f.Run.Phase==LocalDungeonPhase.Ready);
        }
        foreach(var (quest,id,ending) in new (ushort,uint,uint[])[]{
            (3275,239,[70171]),(3508,165,[91698,91699]),(3851,193,[70485,70486])})
        {
            var d=Route(id,quest);
            var room=d.Rooms.Single(d.IsBossRoom);
            var f=await Seed($"story-after-win-{quest}",room,dungeonId:id);
            f.Run=f.Run with {Definition=d,Room=room,InitializedRooms=[(room.X,room.Y)],Visited=[(room.X,room.Y)],
                ClearedRooms=[(room.X,room.Y)],DungeonCleared=true,ClearElapsedMilliseconds=900};
            ushort boss=LocalDungeonNavigation.ActorBase(f.Run);
            f.Run=f.Run with {DeadActors=[boss]};
            var settlement=new LocalDungeonSettlementState(f.Run.Owner,f.Run.Epoch,f.Run.CharacterId,f.Run.RunId,boss);
            f.Settlement=settlement;
            var executor=new LocalDungeonExecutor(f.Store,new ExitTowns(),new ExitCatalog(d),new FoundationExecutor());
            async Task<LocalDungeonStatus> Navigate(SessionCommand command)
                =>((LocalDungeonOutcome)f.Apply(await executor.ExecuteAsync(command,f.Context,default)).Outcome!).Result;
            ushort seq=0;
            LocalDungeonMoveCommand Flip()=>new(room.X,room.Y){Layer=true,Sequence=++seq};
            Check.Equal(LocalDungeonStatus.Rejected,await Navigate(new LocalDungeonMoveCommand(d.Start.X,d.Start.Y)));
            foreach(uint scene in ending)
            {
                Check.Equal(LocalDungeonStatus.RoomStarted,await Navigate(Flip()));
                Check.Equal(scene,f.Run.Scene!.MapId);
                Check.True(f.Run.AwaitingEndingLoad&&f.Run.Phase==LocalDungeonPhase.Ready&&f.Run.DungeonCleared);
                Check.Equal(LocalDungeonStatus.Rejected,await Navigate(Flip()));
                Check.Equal(LocalDungeonStatus.Loaded,await Navigate(new LocalDungeonLoadedCommand()));
                Check.True(!f.Run.AwaitingEndingLoad);
                Check.Equal(LocalDungeonStatus.LoadReplay,await Navigate(new LocalDungeonLoadedCommand()));
                Check.Equal(settlement,f.Settlement!);
            }
            Check.Equal(LocalDungeonStatus.Rejected,await Navigate(Flip()));
            Check.Equal(ending[^1],f.Run.Scene!.MapId);
        }
        foreach(var (quest,id,movie) in new (ushort,uint,uint)[]{(3599,96,2406),(3984,312,2843)})
        {
            var d=Route(id,quest);
            var room=d.Rooms.Single(d.IsBossRoom);
            var q=quests.Get(quest)!;
            var target=q.DungeonCinematicTarget??throw new InvalidDataException($"No cinematic target for {quest}");
            Check.Equal(movie,target.Movie);
            var f=await Seed($"story-callback-{quest}",room,quests:new LocalGameplayRulesTests.QuestCatalog(q),dungeonId:id);
            f.Run=f.Run with {Definition=d,Room=room,InitializedRooms=[(room.X,room.Y)],Visited=[(room.X,room.Y)],
                InitializedLayers=[(room.X,room.Y)],InCinematicLayer=target.Map==room.CinematicLayer!.MapId,
                ClearedRooms=[(room.X,room.Y)],DungeonCleared=true,ClearElapsedMilliseconds=900};
            var character=f.Account.Selected!;
            Check.True(LocalDungeonCombatModule.HasPendingStoryMovie(character,f.Quests,d,room));
            Check.Throws<InvalidDataException>(()=>LocalQuestCinematic.Trigger(character,f.Assets,q,0,
                f.Run with {InCinematicLayer=!f.Run.InCinematicLayer},f.Account,false));
            var progressed=LocalQuestCinematic.Trigger(character,f.Assets,q,0,f.Run,f.Account,false);
            Check.True(!LocalDungeonCombatModule.HasPendingStoryMovie(progressed,f.Quests,d,room));
            if(quest==3599)
            {
                Check.True(!f.Run.InCinematicLayer);
                Check.Equal((ushort?)0,LocalDungeonSettlementRules.ScriptedSettlementActor(f.Run));
                Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,Confirmation(0,character.Id))).Result);
            }
            else Check.True(LocalDungeonSettlementRules.ScriptedSettlementActor(f.Run) is null);
        }
        foreach(var (quest,id,map,later) in new (ushort,uint,uint,uint[])[]{
            (3560,82,92247,[92250,92249,92251]),(3649,74,91935,[91938,91936,91937]),(3753,104,76648,[76649])})
        {
            var d=Route(id,quest);
            var q=quests.Get(quest)!;
            Check.True(q.Kind==LocalQuestKind.ClearMap&&q.Data[0]==map);
            var target=d.Rooms.Single(r=>r.MapId==map);
            var f=await Seed($"story-objective-{quest}",target,quests:new LocalGameplayRulesTests.QuestCatalog(q),dungeonId:id);
            var run=f.Run with {Definition=d,Room=target,InitializedRooms=[(target.X,target.Y)],ClearedRooms=[]};
            var clear=run with {ClearedRooms=[(target.X,target.Y)]};
            var character=f.Account.Selected!;
            var state=character.Gameplay.Quests;
            var ready=LocalDungeonCombatRules.AdvanceRoom(character,f.Assets,clear,target,f.Quests).Gameplay.Quests;
            Check.True(ready.Active[quest].Remaining is [0]);
            var claimed=state with {Active=state.Active.Remove(quest),Cleared=state.Cleared.SetItem(quest,1)};
            foreach(var to in later)
            {
                var room=d.Rooms.Single(r=>r.MapId==to);
                Check.True(!LocalDungeonNavigation.StoryObjectiveAllowsMove(run,ready,room));
                Check.True(!LocalDungeonNavigation.StoryObjectiveAllowsMove(clear,state,room));
                Check.True(LocalDungeonNavigation.StoryObjectiveAllowsMove(clear,ready,room));
                Check.True(LocalDungeonNavigation.StoryObjectiveAllowsMove(clear,claimed,room));
            }
            Check.True(LocalDungeonNavigation.StoryObjectiveAllowsMove(run,state,d.Start));
        }
    }
}
