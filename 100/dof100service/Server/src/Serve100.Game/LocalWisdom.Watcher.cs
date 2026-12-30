using System.Collections.Immutable;

namespace Serve100.Game;

// 裂缝注视者正式本：和智慧的引导同类型、同一套引导石和入场收据，但没有柱子，奖励由真领主掉落。
public static partial class LocalWisdomRules
{
    public const uint Watcher=100002511,EndGuide=100002512,WatcherMarker=109013272,EndGuideMarker=109013275,WatcherCrystal=490022671;
    // 正式本的 PVF 选图条件与礼盒使用前的客户端判定都要求已交付前置剧情。
    public const ushort WatcherQuest=12483;
    public static bool WatcherUnlocked(LocalCharacter character)
        =>character.Gameplay.Quests.Cleared.GetValueOrDefault(WatcherQuest)!=0;
    public static bool IsWatcher(uint? dungeon)=>dungeon is Watcher or EndGuide;
    public static LocalDungeonDefinition BindEndGuide(LocalDungeonDefinition dungeon,LocalWisdomReward plan)
    {
        if(dungeon.Id!=EndGuide||dungeon.VisitorPlacement!=null)throw new InvalidDataException("Expected the original End Guide route");
        Validate(plan);
        if(plan.EndGuideGuest is {} guest)
            dungeon=dungeon.WithVisitor(dungeon.Rooms.Single(dungeon.IsBossRoom),new(guest.Code,guest.Level,0){EndGuideGuest=true});
        return dungeon with {WisdomReward=plan};
    }
    public static bool Supported(uint? dungeon)=>dungeon==Dungeon||IsWatcher(dungeon);
    public static string Name(uint dungeon)=>dungeon switch {Watcher=>"裂缝注视者",EndGuide=>"终末的引导",_=>"智慧的引导"};
    // 两图真领主均为 [normal]，带 [boss] 的是各自的脚本占位目标。
    public static bool IsWatcherBoss(uint? dungeon,uint code)
        =>(dungeon,code) is (Watcher,109013263 or 109013264) or (EndGuide,109013262);
    public static bool IsWatcherBoss(LocalDungeonDefinition? definition,LocalDungeonMonster monster)
        =>monster is {Dummy:false,AiScriptIndex:null}&&IsWatcherBoss(definition?.Id,monster.Code);
    // 真领主死后占位目标由脚本自行销毁，客户端可能补报一次移除，不算击杀。
    public static bool IsWatcherMarker(LocalDungeonState run,LocalDungeonRoom room,uint actor)
    {
        if(!IsWatcher(run.Definition?.Id))return false;
        long index=actor-(long)LocalDungeonNavigation.ActorBase(run with {Room=room});
        return index>=0&&index<room.Monsters.Length&&room.Monsters[(int)index] is {Dummy:true,Code:WatcherMarker or EndGuideMarker};
    }
    // PVF 预览清单没有智慧产物，抽中那一档时只给材料。
    public static ImmutableArray<LocalDungeonDropReward> WatcherRewards(LocalWisdomReward reward)
        =>reward.Pool==1?PhaseRewards(reward,0,3).RemoveAt(0):PhaseRewards(reward,0,3);
}
