using System.Diagnostics;

namespace Serve100.Game;

// 入场已经通过任务目录选择迷宫。判定依据保留到本局结束，避免交任务后丢失结算资格。
public static class LocalStoryDungeonRules
{
    public static bool IsStory(LocalDungeonState run)
        =>run.Definition is {QuestConnections.IsEmpty:false,Tournament:null,Hope:null,SpiritHeaven:null,
            GriefFloor:0,GraveFloor:0,Abaddon:false,LegacyStage:null,WeiyangDrops:null,RubyFloor:null,
            ClassicReward:null,SirocoRewards:null,OzmaRewards:null,Aeterna:null,GuildOwner:0} d
            &&run.Gate is not (LocalTutorialRules.Gate or LocalSirocoChallenge.Gate)
            &&!LocalRaid.IsGate(run.Gate)&&!LocalWisdomRules.Supported(d.Id)&&!LocalRubyCurse.Supported(d.Id)
            &&!LocalDarkDimension.Courtyard(d.Id)&&!LocalOculusRewardRules.Supported(d.Id);

    // PVF 的 condition under clear / 11 指定本次迷宫的清场条件。
    // 在入口阻止跳过沿途房间，保留回头路，不把角色以前进图的任务计数当成这局的清图。
    public static bool CanEnterTerminal(LocalDungeonState run,LocalCharacter player,ILocalQuestCatalog? quests,
        LocalDungeonRoom destination)
    {
        if(quests is null||!IsStory(run)||!run.Definition!.IsBossRoom(destination))return true;
        var d=run.Definition!;
        foreach(ushort id in d.QuestConnections)
        {
            if(!player.Gameplay.Quests.Active.TryGetValue(id,out var active)||quests.Get(id) is not {UnsupportedReason:null} quest)continue;
            if(quest.Kind==LocalQuestKind.ClearMap&&quest.Data is [>0,..]&&active.Remaining is [>0])
            {
                uint map=(uint)quest.Data[0];
                // 目标位于早先的房间时仍能折返。终点自己的过场层必须允许进入。
                if(!LocalQuestRoute.ContainsMap(destination,map)&&LocalDungeonNavigation.OrderedRooms(d).Any(r=>LocalQuestRoute.ContainsMap(r,map)))return false;
            }
            if(quest is not {Kind:LocalQuestKind.ClearCondition,Subtype:11,Data:[var dungeon,var difficulty,var count]}
                ||dungeon!=d.Id||difficulty>d.Difficulty)continue;
            var preceding=LocalDungeonNavigation.OrderedRooms(d).Where(r=>!d.IsBossRoom(r)).ToArray();
            int required=count>0?count-1:preceding.Length;
            if(preceding.Count(r=>run.ClearedRooms.Contains((r.X,r.Y)))<required)return false;
        }
        return true;
    }

    // 由加载、击杀、最后一个任务物件三种事件调用。房间完成可早于副本完成。
    internal static LocalDungeonState Record(LocalDungeonState run,LocalDungeonRoom room,bool roomClear,bool dungeonClear)
    {
        if(roomClear)run=run with {ClearedRooms=run.ClearedRooms.Add((room.X,room.Y))};
        if(!dungeonClear)return run;
        long now=Stopwatch.GetTimestamp();
        uint elapsed=run.StartedAtTimestamp<=0||now<run.StartedAtTimestamp?0
            :(uint)Math.Min(uint.MaxValue,(now-run.StartedAtTimestamp)*1000d/Stopwatch.Frequency);
        return run with {DungeonCleared=true,ClearElapsedMilliseconds=elapsed};
    }

    internal static LocalCharacter Advance(LocalCharacter character,LocalAssetsSnapshot assets,LocalDungeonState run,
        LocalDungeonRoom room,ILocalQuestCatalog quests,bool roomClear,bool dungeonClear)
    {
        if(roomClear)character=LocalDungeonCombatRules.AdvanceRoom(character,assets,run,room,quests);
        return dungeonClear?LocalQuestsRules.AdvanceDungeon(character,assets,
            new($"dungeon-clear:{run.RunId:N}",checked((int)run.Definition!.Id),LocalQuestDungeonEventKind.DungeonCleared,
                MapId:room.MapId,Difficulty:run.Definition.Difficulty),quests):character;
    }

    public static bool StageReady(LocalDungeonState run,LocalDungeonRoom room)
    {
        if(room.TransitionDeaths.IsEmpty)return true;
        int first=LocalDungeonNavigation.ActorBase(run with {Room=room});
        return room.TransitionDeaths.All(index=>run.DeadActors.Contains(checked((ushort)(first+index))));
    }
    internal static bool AwaitingStage(LocalDungeonDefinition definition,LocalDungeonRoom room)
        =>room.CinematicLayer is {IndependentStage:true}||LocalDungeonNavigation.ThroneFinale(definition,room)
            ||LocalWeiyangStory.Layer(definition,room);

    internal static bool CanFinish(LocalDungeonState run,LocalDungeonRoom room,bool pendingObjective)
        =>!run.DungeonCleared&&!pendingObjective&&run.Definition!.IsBossRoom(room)
            &&!LocalChaosStory.IsInner(run.Definition,room)
            &&(!AwaitingStage(run.Definition,room)||LocalChaosStory.Returned(run))
            &&(!LocalDungeonStoryScene.IsEnding(run)||run.EndingActorRemoved);

    // 只选取已死亡的当前战斗层首领。空房、假首领及专属副本沿用各自的证据规则。
    internal static ushort? DefeatedBoss(LocalDungeonState run)
    {
        if(!IsStory(run)||!run.DungeonCleared||run.Phase!=LocalDungeonPhase.Ready||run.AwaitingEndingLoad)return null;
        var room=LocalWisdomStory.Room(run);
        if(!run.Definition!.IsBossRoom(room)||!run.InitializedRooms.Contains((room.X,room.Y))
            ||!run.ClearedRooms.Contains((room.X,room.Y))||!LocalDungeonCombatRules.RoomCleared(run,room)
            ||LocalDungeonCombatRules.ForgottenForestRoom(run.Definition,room))return null;
        int first=LocalDungeonNavigation.ActorBase(run with {Room=room});
        for(int i=0;i<room.Monsters.Length;i++)
        {
            ushort actor=checked((ushort)(first+i));
            if(room.Monsters[i] is {Type:3,Dummy:false}&&run.DeadActors.Contains(actor))return actor;
        }
        return null;
    }
}
