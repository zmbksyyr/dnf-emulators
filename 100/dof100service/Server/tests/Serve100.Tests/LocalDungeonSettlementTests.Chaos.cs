using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static async Task ChaosReturn()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var quests=new LocalQuestCatalog(resources);quests.Prepare();
        var quest=quests.Get(LocalChaosStory.Quest)!;
        var d=new LocalDungeonCatalog(resources,quests).PreparedDefinitions()
            .Single(x=>x.Id==LocalChaosStory.Dungeon&&x.QuestConnections.Contains(quest.Id));
        var room=d.Rooms.Single(d.IsBossRoom);
        var layer=room.CinematicLayer!;
        Check.True(quest is {Kind:LocalQuestKind.ClearMap,Data:[100003323]}&&LocalChaosStory.IsRoom(d,room));
        Check.True(LocalChaosStory.IsInner(d,layer)&&d.Rooms.Count(r=>LocalChaosStory.IsRoom(d,r))==1);
        var f=await StoryActor(80,3,100,12423);
        f.Quests=quests;
        // 该支线只对男、女圣职者开放。仅修改本用例的临时数据库。
        Sql(f.Path,"UPDATE local_entry_characters SET job=4");
        f.Account=await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
        var hero=LocalQuestsRules.Accept(f.Account.Selected!,f.Assets,quest,quests);
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,hero,f.Assets,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        f.Run=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,hero.Id,LocalDungeonPhase.Ready,197,[d.Id],d,123)
            {RunId=Guid.NewGuid(),RewardLevel=100,Room=room,Visited=[(room.X,room.Y)],InitializedRooms=[(room.X,room.Y)]};
        var entry=new LocalDungeonExecutor(f.Store,new ExitTowns(),new ExitCatalog(d),new FoundationExecutor(),f.Store,quests,true);
        ushort first=LocalDungeonNavigation.ActorBase(f.Run);
        void Pending()
        {
            Check.True(!f.Run.DungeonCleared&&!f.Run.ClearedRooms.Contains((room.X,room.Y))
                &&f.Account.Selected!.Gameplay.Quests.Active[quest.Id].Remaining is [1],"Aventus cleared before the final removal");
        }
        async Task Navigate(SessionCommand command,LocalDungeonStatus expected)
        {
            var outcome=(LocalDungeonOutcome)f.Apply(await entry.ExecuteAsync(command,f.Context,default)).Outcome!;
            Check.True(outcome.Result==expected,$"Aventus {command}: {outcome.Reason??outcome.Status}");
            Pending();
        }
        async Task Remove(int slot)
        {
            var result=(LocalDungeonCombatOutcome)f.Apply(await Combat(f,CinematicReport(f,slot))).Outcome!;
            Check.True(result.Result==LocalDungeonCombatStatus.Accepted,result.Reason??$"Aventus actor {slot}");
            Check.True(result.ExperienceAward==0&&result.Drops.IsEmpty);
        }

        // 两次 C45 都先于死亡到达。尚未提交的战斗及错误序号不释放请求。
        var move=new LocalDungeonMoveCommand(room.X,room.Y){Layer=true,Sequence=11};
        await Navigate(move,LocalDungeonStatus.LayerDeferred);
        await Navigate(new LocalDungeonDrainWisdomLayerCommand(f.Run.RunId,11),LocalDungeonStatus.LayerSkipped);
        CombatRejected(await Combat(f,CinematicReport(f,1)),"Aventus early movie");
        await Kill(f,first);
        Pending();
        long revision=f.Assets.Revision;
        await Remove(5);
        await Remove(5);
        Check.Equal(revision,f.Assets.Revision);
        await Navigate(new LocalDungeonDrainWisdomLayerCommand(f.Run.RunId,12),LocalDungeonStatus.LayerSkipped);
        await Navigate(new LocalDungeonDrainWisdomLayerCommand(f.Run.RunId,11),LocalDungeonStatus.RoomStarted);
        Check.Equal(LocalChaosStory.Inner,f.Run.Scene!.MapId);
        await Remove(5);
        CombatRejected(await Combat(f,CinematicReport(f,1)),"Aventus early removal during load");
        await Navigate(new LocalDungeonLoadedCommand(),LocalDungeonStatus.Loaded);
        await Remove(5);
        Check.Equal(revision,f.Assets.Revision);
        ushort second=LocalDungeonNavigation.SceneActorBase(f.Run);
        Check.True(f.Run.InCinematicLayer&&second==first+7&&LocalWisdomStory.Room(f.Run)==layer);
        await Navigate(move with {Sequence=12},LocalDungeonStatus.LayerDeferred);
        await Navigate(new LocalDungeonDrainWisdomLayerCommand(f.Run.RunId,12),LocalDungeonStatus.LayerSkipped);
        await Kill(f,second);
        Pending();
        Check.True(!LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,f.Run,layer,second).RoomCleared);
        await Navigate(new LocalDungeonDrainWisdomLayerCommand(f.Run.RunId,12),LocalDungeonStatus.RoomStarted);
        Check.Equal(LocalChaosStory.Outer,f.Run.Scene!.MapId);
        Check.True(!LocalChaosStory.Returned(f.Run));
        await Navigate(new LocalDungeonLoadedCommand(),LocalDungeonStatus.Loaded);
        Check.True(LocalChaosStory.Returned(f.Run));
        await Navigate(move with {Sequence=13},LocalDungeonStatus.Rejected);
        CombatRejected(await Combat(f,Death((uint)(first+1),ushort.MaxValue)),"Aventus unattributed NPC death");
        // 玩家抢先打死结尾演员，与电影销毁同样零奖励退场。
        var killed=(LocalDungeonCombatOutcome)f.Apply(await Combat(f,Death((uint)(first+1),hero.Id,rows:1))).Outcome!;
        Check.True(killed.Result==LocalDungeonCombatStatus.Accepted&&killed.ExperienceAward==0&&killed.Drops.IsEmpty,killed.Reason??killed.Status);
        Pending();
        foreach(int slot in new[]{2,3}){await Remove(slot);Pending();}
        await Remove(4);
        Check.True(f.Run.DungeonCleared&&f.Account.Selected!.Gameplay.Quests.Active[quest.Id].Remaining is [0]);
        var cold=await f.Store.ReadAssetsAsync(f.Account,default);
        LocalChaosStory.ValidateReturn(f.Account,cold,f.Run);
        LocalQuestsRules.RequireCompletedDungeonObjective(f.Account.Selected!,cold,quest,quests,f.Run,f.Account);
        string dependency=LocalDungeonCombatRules.DeathKey(f.Run,layer,second);
        var missing=cold with {Receipts=cold.Receipts.Remove(dependency)};
        Check.Throws<InvalidDataException>(()=>LocalDungeonCombatRules.ReadCommittedDeath(f.Account,missing,f.Run,room,checked((ushort)(first+4))));
        var confirm=Confirmation(first,hero.Id);
        var entered=await Execute(f,confirm);
        Check.True(entered.Result==LocalDungeonSettlementStatus.Entered,entered.Reason??entered.Status);
        Check.Equal(LocalDungeonSettlementStatus.EntryReplay,(await Execute(f,confirm)).Result);
    }
}
