using System.Text.Json;

namespace Serve100.Game;

internal static class LocalDungeonStoryScene
{
    // Ozma_Act_11.qst 要求 347，12969 在 309 切层，12998 最后移除 75099。
    internal static bool IsEnding(LocalDungeonState run)
        =>run.Definition is {Id:100002482} dungeon&&dungeon.QuestConnections.Contains(12421)
            &&run.Scene is {MapId:100003347,Monsters:[{Code:109010981,BlocksRoom:false},{Code:75099,BlocksRoom:false}]};

    internal static async ValueTask<CommandEffect> RemoveActorAsync(ILocalAssetsStore store,ILocalQuestCatalog quests,
        LocalAccountSnapshot account,LocalAssetsSnapshot? assets,LocalDungeonState run,LocalDungeonDeathCommand report,CancellationToken token)
    {
        CommandEffect Reject(string reason)=>new("LocalDungeonCombat",
            new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Rejected,account,assets,run,Reason:reason));
        var scene=run.Scene!;
        if(run.RunId==Guid.Empty||run.Phase is not (LocalDungeonPhase.Loading or LocalDungeonPhase.Ready)
            ||run.Death is not null||account.Selected is not {Gameplay.Initialized:true} player||player.Gameplay.Progression.Hp==0
            ||!run.DungeonCleared&&!player.Gameplay.Quests.Active.ContainsKey(12421)
            ||report.GmAuthorized||!LocalDungeonCombatRules.BodyMatches(report)
            ||report.CompleteBody[68+14*report.CompleteBody[30]] is not (0 or 7))
            return Reject("Invalid story scene removal");
        int first=LocalDungeonNavigation.SceneActorBase(run);
        if(report.ActorKey<first||report.ActorKey>=first+scene.Monsters.Length)return Reject("Unknown story scene actor");
        ushort actor=checked((ushort)report.ActorKey);
        // 过场移除不进入战斗击杀、掉落、经验或战令。提前上报只记在本局，等待加载完成。
        if(scene.Monsters[actor-first].Code!=75099||run.EndingActorRemoved)
            return new("LocalDungeonCombat",new LocalDungeonCombatOutcome(
                run.EndingActorRemoved?LocalDungeonCombatStatus.Replay:LocalDungeonCombatStatus.Accepted,account,assets,run,actor));
        if(assets is null||!assets.Current(account))assets=await store.ReadAssetsAsync(account,token);
        var ended=run with {EndingActorRemoved=true};
        if(run.Phase==LocalDungeonPhase.Loading)
            return new("LocalDungeonCombat",new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Accepted,account,assets,ended,actor,Apply:true));
        if(!run.InitializedLayers.Contains((scene.X,scene.Y)))return Reject("Ending map was not loaded");
        try
        {
            var (write,cleared)=await PrepareClearAsync(store,quests,account,assets,ended,scene,token);
            var success=new CommandEffect("LocalDungeonCombat",new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Accepted,
                write.ProposedAccount,write.ProposedAssets,cleared,actor,QuestChanged:true,Apply:true){DungeonClearCommitted=cleared.DungeonCleared});
            return new("LocalDungeonCombat",Prepared:new LocalDungeonPreparedEffect(write,success,Reject("Scene commit rolled back")));
        }
        catch(LocalEntryPersistenceException){return Reject("Scene preparation rolled back");}
    }

    internal static string ClearInput(LocalAccountSnapshot account,LocalCharacter character,LocalDungeonState run,LocalDungeonRoom room)
        =>JsonSerializer.Serialize(new {Source="ServerGeneratedEmptyRoom",Version=LocalDungeonCombatRules.Version,
            account.Account,account.OwnerGuid,account.Epoch,Character=character.Id,run.RunId,run.Definition!.Id,
            run.Definition.MazeIndex,room.X,room.Y,room.MapId,Maps=LocalDungeonCombatRules.RoomMaps(room),
            run.Definition.ResourceHash,Spawns=room.Monsters});

    // 非战斗房间的加载和电影退场共用清图事务及回执，交任务时按实际地图校验。
    internal static async ValueTask<(IPreparedLocalAssetsWrite Write,LocalDungeonState Cleared)> PrepareClearAsync(
        ILocalAssetsStore store,ILocalQuestCatalog quests,LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalDungeonState ready,LocalDungeonRoom room,CancellationToken token)
    {
        var character=account.Selected!;
        string key=LocalDungeonCombatRules.RoomKey(ready,room);
        string input=ClearInput(account,character,ready,room);
        var nextAssets=LocalAssetMutations.PlanChange(account,assets,[],[],new(),new(key,input,"room-cleared:no-blocking-spawns"));
        bool finish=!LocalRaid.IsGate(ready.Gate)&&ready.Definition!.Hope is null
            &&LocalStoryDungeonRules.CanFinish(ready,room,LocalQuestsRules.HasPendingPassiveHuntInRoom(character,quests,ready,room));
        ready=LocalStoryDungeonRules.Record(ready,room,true,finish);
        var nextCharacter=LocalStoryDungeonRules.Advance(character,assets,ready,room,quests,true,finish);
        var write=await store.PrepareGameplayChangeAsync(account,assets,nextCharacter,nextAssets,token);
        try{LocalPreparedGameplayProof.Validate(write,account,assets,nextCharacter,nextAssets);return (write,ready);}
        catch{write.Dispose();throw;}
    }
}
