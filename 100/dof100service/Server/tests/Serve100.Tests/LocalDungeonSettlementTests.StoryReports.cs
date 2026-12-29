using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static async Task RogerHandIn()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var quests=new LocalQuestCatalog(pvf);quests.Prepare();
        var items=new LocalPvfItemTemplates(pvf);items.Prepare([10164787,10164789]);
        var towns=new LocalTownRoutes(pvf);
        foreach(bool alreadyAccepted in new[]{false,true})
        {
            var f=await StoryActor(40,3,20,3156,3159,3161,3169,3170,3171,3172);
            var q=quests.Get(3173)!;
            var hero=f.Account.Selected!;
            if(alreadyAccepted)hero=LocalQuestsRules.Accept(hero,f.Assets,q,quests);
            var bag=LocalAssetsRules.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(items.Get(10164789)!,1,DateTimeOffset.UtcNow));
            using(var save=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,hero,bag,default))
            {save.Commit();f.Account=save.ProposedAccount;f.Assets=save.ProposedAssets;}
            var executor=new LocalQuestsExecutor(f.Store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),items.Get,new FoundationExecutor(),towns);
            async Task Quest(SessionCommand command,LocalGameplayStatus expected)
            {
                var result=(LocalGameplayOutcome)f.Apply(await executor.ExecuteAsync(command,f.Context,default)).Outcome!;
                Check.True(result.Result==expected,result.Reason??result.Status);
            }
            if(!alreadyAccepted)
            {
                await Quest(new LocalQuestAcceptCommand(3173),LocalGameplayStatus.Accepted);
                await Quest(new LocalQuestAcceptCommand(3173),LocalGameplayStatus.Accepted);
                Check.True(LocalQuestAcceptanceItems.Project(q,f.Assets) is [{Count:1},{Count:1}]);
            }
            var near=f.Account.Selected! with {X=265,Y=160};
            var meeting=LocalQuestsModule.NearbyHandIn(near,f.Assets,quests,towns);
            Check.True(LocalQuestsModule.NearbyHandIn(near with {X=900},f.Assets,quests,towns) is null);
            Check.True(LocalQuestsModule.NearbyHandIn(near with {Area=1},f.Assets,quests,towns) is null);
            if(alreadyAccepted)Check.True(meeting is null); // 缺一件材料时只能走原生 C33 结转。
            else Check.True(meeting is {Id:3173,Trigger:0x10});
            await Quest(meeting??new LocalQuestTriggerCommand(3173,0x10,0){HasExplicitTrigger=true},LocalGameplayStatus.Progressed);
            Check.True(LocalQuestsModule.NearbyHandIn(f.Account.Selected! with {X=265,Y=160},f.Assets,quests,towns) is null);
            Check.Equal(1u,f.Assets.Items.Single(i=>i.Template.TemplateId==10164787).Count);
            Check.Equal(1u,f.Assets.Items.Single(i=>i.Template.TemplateId==10164789).Count);
            await Quest(new LocalQuestCompleteCommand(3173),LocalGameplayStatus.Completed);
            Check.True(f.Account.Selected!.Gameplay.Quests.Cleared.ContainsKey(3173));
            Check.True(!(await f.Store.ReadAssetsAsync(f.Account,default)).Items.Any(i=>i.Template.TemplateId is 10164787 or 10164789));
        }
    }

    private static async Task ReportedStoryGates()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var quests=new LocalQuestCatalog(pvf);quests.Prepare();
        var towns=new LocalTownRoutes(pvf);var catalog=new LocalDungeonCatalog(pvf,quests);
        foreach(var (id,pre,town,area,gate,dungeon,first) in new (ushort,ushort,ushort,ushort,int,uint,uint)[]{
            (12430,12392,80,3,162,400001383,400004000),
            (12376,12375,92,1,191,100000556,100002024),
            (12483,12196,78,0,182,100002576,100003453)})
        {
            var f=await StoryActor(town,area,100,pre);
            Check.True(towns.DungeonGate(town,area)==gate,$"{id} gate mismatch");
            Check.True(!catalog.AvailableForCharacter(gate,f.Account.Selected!).Contains(dungeon));
            var story=new LocalQuestsExecutor(f.Store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),_=>null,new FoundationExecutor(),towns);
            var result=(LocalGameplayOutcome)f.Apply(await story.ExecuteAsync(new LocalQuestAcceptCommand(id),f.Context,default)).Outcome!;
            Check.True(result.Result==LocalGameplayStatus.Accepted,$"{id} {result.Reason}");
            var entry=new LocalDungeonExecutor(f.Store,towns,catalog,story,f.Store,quests,true);
            async Task Do(SessionCommand command,LocalDungeonStatus expected)
            {
                var action=(LocalDungeonOutcome)f.Apply(await entry.ExecuteAsync(command,f.Context,default)).Outcome!;
                Check.True(action.Result==expected,$"{id} {expected} {action.Reason??action.Status}");
            }
            await Do(new LocalDungeonSelectCommand(0),LocalDungeonStatus.SelectorOpened);
            Check.True(f.Run.Permissions.Contains(dungeon),$"{id} missing N5 grant");
            await Do(new LocalDungeonSelectCommand(dungeon),LocalDungeonStatus.SelectorAcknowledged);
            await Do(new LocalDungeonEnterCommand(dungeon,true,0),LocalDungeonStatus.EntryStarted);
            await Do(new LocalDungeonLoadedCommand(),LocalDungeonStatus.Loaded);
            Check.True(f.Run.Room?.MapId==first&&f.Run.Definition!.QuestConnections.SetEquals([id]));
            if(id==12430)await OzmaStoryChain(f,quests,entry,story);
        }
    }

    // 同时核对房间生成顺序、原生队伍和随行位。阵营不应由演员是否阻塞房间反推。
    private static void CheckMovieTeams(LocalDungeonState run,params int[] enemies)
    {
        var d=run.Definition!;var room=run.Room!;
        var wire=LocalDungeonFlow.WireMonsters(d,room);
        var projection=new LocalDungeonWireRun(d.Id,d.MazeIndex,d.BossX,d.BossY,room.X,room.Y,room.MapId,run.Seed,
            wire,LocalDungeonNavigation.ActorBase(run));
        bool native=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            var body=LocalDungeonPackets.Start(projection);
            Check.Equal(room.Monsters.Length,wire.Length);
            for(int i=0;i<wire.Length;i++)
            {
                bool friendly=!enemies.Contains(i);
                Check.True(wire[i].FriendlyFollower==friendly,$"{room.MapId} slot {i} team");
                int at=19+22*i;
                Check.Equal((uint)i,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(at+2)));
                Check.Equal((ushort)(projection.ActorBase+i),BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(at+6)));
                Check.Equal(room.Monsters[i].Code,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(at+8)));
                Check.Equal(friendly?0U:100U,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(at+17)));
                Check.Equal(friendly?(byte)1:(byte)0,body[at+21]);
            }
        }
        finally{NativeGameCodec.Enabled=native;}
    }

    private static async Task StoryCinematicTerminals()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var quests=new LocalQuestCatalog(pvf);quests.Prepare();
        var routes=new LocalDungeonCatalog(pvf,quests).PreparedDefinitions();
        foreach(var (id,gate,dungeon,movie,slot) in new (ushort,int,uint,uint,int)[]{
            (12137,184,291100428,4674,2),(12386,162,100000619,12905,5),
            (12394,162,100000624,12923,0),(12398,162,100000627,12932,0),
            (12109,184,291100422,4622,0),(7964,162,9613,4128,0)})
        {
            var definition=routes.Single(d=>d.Id==dungeon&&d.QuestConnections.Contains(id));
            var room=definition.Rooms.Single(definition.IsBossRoom);
            var quest=quests.Get(id)!;
            var goal=room.CinematicLayer??room;
            Check.True(quest.Data[0]==goal.MapId&&goal.MovieTerminal==slot&&goal.Monsters[slot].Code==(id==7964?70216:75099)
                &&LocalDungeonCinematicDestroy.Rule(goal,slot)?.Movie==movie,$"Missing movie {movie} in {goal.MapId}");
            var f=await StoryActor(80,3,100,quest.Required.SelectMany(group=>group).ToArray());
            f.Quests=quests;
            // 黑鸦之境的复仇者分支只对圣职者第四转职开放。保留 PVF 的职业校验。
            if(id is 12394 or 12398)
            {
                Sql(f.Path,"UPDATE local_entry_characters SET job=4");
                f.Account=await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
                f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
            }
            var hero=f.Account.Selected!;
            if(id is 12394 or 12398)hero=hero with {Gameplay=hero.Gameplay with {Progression=hero.Gameplay.Progression with {GrowType=4}}};
            hero=LocalQuestsRules.Accept(hero,f.Assets,quest,quests);
            using(var save=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,hero,f.Assets,default))
            {save.Commit();f.Account=save.ProposedAccount;f.Assets=save.ProposedAssets;}
            f.Run=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,hero.Id,LocalDungeonPhase.Ready,gate,[dungeon],definition,123)
                {RunId=Guid.NewGuid(),RewardLevel=100,Room=room,Visited=[(room.X,room.Y)],InitializedRooms=[(room.X,room.Y)]};
            if(room!=goal)
            {
                Check.True(room.Monsters.IsEmpty&&goal.IndependentStage);
                var entry=new LocalDungeonExecutor(f.Store,new ExitTowns(),new ExitCatalog(definition),new FoundationExecutor(),f.Store,quests,true);
                async Task Navigate(SessionCommand command,LocalDungeonStatus expected)
                {
                    var outcome=(LocalDungeonOutcome)f.Apply(await entry.ExecuteAsync(command,f.Context,default)).Outcome!;
                    Check.True(outcome.Result==expected,$"{id} {command} {outcome.Reason??outcome.Status}");
                    Check.True(!f.Run.DungeonCleared&&f.Account.Selected!.Gameplay.Quests.Active[id].Remaining is [1]);
                }
                f.Run=f.Run with {Phase=LocalDungeonPhase.Loading,InitializedRooms=[]};
                await Navigate(new LocalDungeonLoadedCommand(),LocalDungeonStatus.Loaded);
                await Navigate(new LocalDungeonMoveCommand(room.X,room.Y){Layer=true,Sequence=1},LocalDungeonStatus.RoomStarted);
                await Navigate(new LocalDungeonLoadedCommand(),LocalDungeonStatus.Loaded);
                Check.True(f.Run.Room==goal);
            }
            CheckMovieTeams(f.Run,id switch {12386=>[0,5],12394=>[0,1],_=>[slot]});
            async Task Remove(int index)
            {
                var outcome=(LocalDungeonCombatOutcome)f.Apply(await Combat(f,CinematicReport(f,index))).Outcome!;
                Check.True(outcome.Result==LocalDungeonCombatStatus.Accepted,$"{id} slot={index} {outcome.Reason??outcome.Status}");
                Check.True(outcome.ProvenanceVersion==LocalDungeonCinematicDestroy.Version&&outcome.ExperienceAward==0&&outcome.Drops.IsEmpty);
            }
            if(id==12386)foreach(int i in new[]{2,1,3,0,4})await Remove(i);
            if(id==12394)await Kill(f,checked((ushort)(LocalDungeonNavigation.ActorBase(f.Run)+1)));
            Check.True(!f.Run.DungeonCleared&&f.Account.Selected!.Gameplay.Quests.Active[id].Remaining is [1]);
            var terminal=CinematicReport(f,slot);
            CombatRejected(await Combat(f,Death(terminal.ActorKey,ushort.MaxValue)),"An unowned death cannot destroy the scene controller");
            // 全屏伤害抢在电影之前打死 75099 时，客户端只报这一条玩家击杀。
            var hit=id is 12386?Death(terminal.ActorKey,hero.Id,rows:1):terminal;
            var ended=(LocalDungeonCombatOutcome)f.Apply(await Combat(f,hit)).Outcome!;
            Check.True(ended.Result==LocalDungeonCombatStatus.Accepted&&ended.ProvenanceVersion==LocalDungeonCinematicDestroy.Version
                &&ended.ExperienceAward==0&&ended.Drops.IsEmpty,$"{id} terminal {ended.Reason??ended.Status}");
            Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)(await Combat(f,hit)).Outcome!).Result);
            Check.True(f.Run.DungeonCleared&&f.Account.Selected!.Gameplay.Quests.Active[id].Remaining is [0]);
            var target=LocalDungeonSettlementRules.ScriptedSettlementActor(f.Run);
            Check.Equal((ushort?)terminal.ActorKey,target);
            var entered=await Execute(f,Confirmation(target!.Value,hero.Id));
            Check.True(entered.Result==LocalDungeonSettlementStatus.Entered,$"{id} {entered.Reason??entered.Status}");
        }
    }

    private static async Task OzmaStoryChain(Fixture f,LocalQuestCatalog quests,LocalDungeonExecutor entry,LocalQuestsExecutor story)
    {
        f.Quests=quests;
        var revival=new LocalRevivalExecutor(f.Store,entry);
        var flow=new LocalDungeonSettlementExecutor(f.Store,f.Store,revival);
        async Task Navigate(SessionCommand command,LocalDungeonStatus expected)
        {
            var action=(LocalDungeonOutcome)f.Apply(await flow.ExecuteAsync(command,f.Context,default)).Outcome!;
            Check.True(action.Result==expected,$"{command} expected {expected}, got {action.Status} {action.Reason}");
        }
        async Task Quest(SessionCommand command,LocalGameplayStatus expected)
        {
            var action=(LocalGameplayOutcome)f.Apply(await story.ExecuteAsync(command,f.Context,default)).Outcome!;
            Check.True(action.Result==expected,$"{command} {action.Status} {action.Reason}");
        }
        async Task Remove(int index)
        {
            var removal=(LocalDungeonCombatOutcome)f.Apply(await Combat(f,CinematicReport(f,index))).Outcome!;
            Check.True(removal.Result==LocalDungeonCombatStatus.Accepted,
                $"map={f.Run.Room!.MapId} slot={index} {removal.Reason??removal.Status}");
            Check.True(removal.ExperienceAward==0&&removal.Drops.IsEmpty);
        }
        foreach(var (id,dungeon,start,goal) in new (ushort,uint,uint,uint)[]{
            (12430,400001383,400004000,400004001),(12431,400001384,400004002,400004004),(12432,400001385,400004005,400004007)})
        {
            if(id!=12430)
            {
                await Quest(new LocalQuestAcceptCommand(id),LocalGameplayStatus.Accepted);
                await Navigate(new LocalDungeonSelectCommand(0),LocalDungeonStatus.SelectorOpened);
                Check.True(f.Run.Permissions.Contains(dungeon));
                await Navigate(new LocalDungeonSelectCommand(dungeon),LocalDungeonStatus.SelectorAcknowledged);
                await Navigate(new LocalDungeonEnterCommand(dungeon,true,0),LocalDungeonStatus.EntryStarted);
                await Navigate(new LocalDungeonLoadedCommand(),LocalDungeonStatus.Loaded);
            }
            Check.True(f.Run.Room!.MapId==start&&f.Run.Definition!.QuestConnections.SetEquals([id]));
            CheckMovieTeams(f.Run);
            // 按 15001、15003、15006 的销毁顺序回报。15006 两次引用同一演员。
            int[] opening=id switch
            {
                12430=>[2,3,1,0,5,6,4],
                12431=>[12,11,13,14,16,15,18,17,0,3,4,6,5,7,1,2,10,8,9,22,26,25,21,20,24,23,19],
                _=>[4]
            };
            foreach(int index in opening)await Remove(index);
            if(id==12432)
                Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,CinematicReport(f,4))).Outcome!).Result);
            await Navigate(new LocalDungeonMoveCommand(1,0){Sequence=1},LocalDungeonStatus.RoomStarted);
            await Navigate(new LocalDungeonLoadedCommand(),LocalDungeonStatus.Loaded);
            if(id==12430)
            {
                // 实际 C39 顺序。呼啸峡谷中九只杂兵先退场，剧情首领约 18 秒后才销毁。
                Check.True(f.Run.Room is {MapId:400004001,Monsters.Length:13}
                    &&LocalDungeonCinematicDestroy.Rule(f.Run.Room,2) is {Movie:15002,TriggerIndex:null});
                CheckMovieTeams(f.Run,2,4,5,6,7,8,9,10,11,12);
                foreach(int index in new[]{4,6,7,9,12,11,8,10,5})await Remove(index);
            }
            else
            {
                var stage=f.Run.Room!;
                Check.True(stage.MapId==goal-1&&stage.CinematicLayer?.MapId==goal&&!f.Run.DungeonCleared);
                CheckMovieTeams(f.Run,id==12431?7:2);
                foreach(int index in id==12431?new[]{1,2,3,4,5,0,6}:new[]{0,1})await Remove(index);
                Check.True(!f.Run.DungeonCleared&&LocalDungeonSettlementRules.ScriptedSettlementActor(f.Run) is null);
                Check.True(f.Account.Selected!.Gameplay.Quests.Active[id].Remaining is [1]);
                await Navigate(new LocalDungeonLoadedCommand(),LocalDungeonStatus.LoadReplay);
                var flip=new LocalDungeonMoveCommand(stage.X,stage.Y){Layer=true,Sequence=2};
                ushort first=LocalDungeonNavigation.ActorBase(f.Run);
                await Navigate(flip,LocalDungeonStatus.RoomStarted);
                ushort layerFirst=LocalDungeonNavigation.SceneActorBase(f.Run);
                Check.True(f.Run.Scene!.MapId==goal&&layerFirst>=first+stage.Monsters.Length);
                var early=Death((uint)(layerFirst+2),ushort.MaxValue);
                long beforeLoad=f.Assets.Revision;
                f.Apply(await Combat(f,early with {CompleteBody=early.CompleteBody.SetItem(68,7)}));
                Check.True(f.Assets.Revision==beforeLoad&&!f.Run.DeadActors.Contains((ushort)(layerFirst+2)));
                await Navigate(new LocalDungeonLoadedCommand(),LocalDungeonStatus.Loaded);
                Check.True(!f.Run.InCinematicLayer&&f.Run.Room!.MapId==goal&&LocalDungeonNavigation.ActorBase(f.Run)==layerFirst);
                CheckMovieTeams(f.Run,2);
                await Navigate(flip with {Sequence=3},LocalDungeonStatus.Rejected);
                if(id==12432)foreach(int index in new[]{4,3,5,0,1})await Remove(index);
            }
            Check.True(!f.Run.DungeonCleared&&LocalDungeonSettlementRules.ScriptedSettlementActor(f.Run) is null);
            Check.True(f.Run.Room!.Monsters[2].Code==75099&&f.Account.Selected!.Gameplay.Quests.Active[id].Remaining is [1],
                $"Quest {id} advanced before cinematic removal");
            var terminal=CinematicReport(f,2);
            await Remove(2);
            Check.True(f.Run.DungeonCleared&&f.Account.Selected!.Gameplay.Quests.Active[id].Remaining is [0],
                $"Quest {id} did not advance on target {goal}");
            long revision=f.Assets.Revision;
            Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,terminal)).Outcome!).Result);
            CombatRejected(await Combat(f,terminal with {CompleteBody=terminal.CompleteBody.SetItem(73,1)}),"Changed terminal replay");
            Check.Equal(revision,f.Assets.Revision);
            ushort target=LocalDungeonSettlementRules.ScriptedSettlementActor(f.Run)??throw new Exception($"Missing movie terminal for {id}");
            Check.Equal(terminal.ActorKey,(uint)target);
            var cold=await f.Store.ReadAssetsAsync(f.Account,default);
            var proof=LocalDungeonCombatRules.ReadCommittedDeath(f.Account,cold,f.Run,f.Run.Room!,target);
            Check.True(proof.DungeonCleared&&proof.ExperienceAward==0&&proof.Drops.IsEmpty);
            LocalQuestsRules.RequireCompletedDungeonObjective(f.Account.Selected!,cold,quests.Get(id)!,quests,f.Run,f.Account);
            var confirm=Confirmation(target,f.Account.Selected!.Id);
            var entered=await Execute(f,confirm);
            Check.True(entered.Result==LocalDungeonSettlementStatus.Entered,entered.Reason??entered.Status);
            revision=f.Assets.Revision;
            if(id==12430)foreach(int index in new[]{3,0,1})await Remove(index);
            if(id==12432)await Remove(6);
            Check.Equal(LocalDungeonSettlementStatus.EntryReplay,(await Execute(f,confirm)).Result);
            Check.Equal(revision,f.Assets.Revision);
            Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,Play())).Result);
            Check.Equal(LocalDungeonSettlementStatus.Exited,(await Execute(f,ExitCommand(2,1))).Result);
            Check.True(f.Apply(await flow.ExecuteAsync(new LocalTownRecoveryConfirmedCommand(),f.Context,default)).Outcome
                is LocalTownRecoveryOutcome {Restored:true});
            Check.True(f.Run.Phase==LocalDungeonPhase.Idle&&f.Account.Selected!.Gameplay.Quests.Active[id].Remaining is [0]);
            var next=id==12432?null:quests.Get((ushort)(id+1));
            if(next is not null)Check.True(LocalQuestsRules.AcceptanceIssue(f.Account.Selected!,next,quests) is not null);
            await Quest(new LocalQuestCompleteCommand(id),LocalGameplayStatus.Completed);
            Check.True(f.Account.Selected!.Gameplay.Quests.Cleared.ContainsKey(id));
            revision=f.Assets.Revision;
            await Quest(new LocalQuestCompleteCommand(id),LocalGameplayStatus.Completed);
            Check.Equal(revision,f.Assets.Revision);
            if(next is not null)Check.True(LocalQuestsRules.AcceptanceIssue(f.Account.Selected!,next,quests) is null);
        }
    }
}
