using System.Collections.Immutable;

namespace Serve100.Game;

// 裂缝注视者正式本：和智慧的引导同类型、同一套引导石和入场收据，但没有柱子，奖励由真领主掉落。
public static partial class LocalWisdomRules
{
    public const uint Watcher=100002511,WatcherMarker=109013272,WatcherCrystal=490022671;
    // 正式本的 PVF 选图条件与礼盒使用前的客户端判定都要求已交付前置剧情。
    public const ushort WatcherQuest=12483;
    public static bool WatcherUnlocked(LocalCharacter character)
        =>character.Gameplay.Quests.Cleared.GetValueOrDefault(WatcherQuest)!=0;
    public static bool Supported(uint? dungeon)=>dungeon is Dungeon or Watcher;
    public static string Name(uint dungeon)=>dungeon==Watcher?"裂缝注视者":"智慧的引导";
    // PVF 把真领主标为 [normal]，带 [boss] 的是打不死的占位目标 109013272。
    public static bool IsWatcherBoss(LocalDungeonDefinition? definition,LocalDungeonMonster monster)
        =>definition?.Id==Watcher&&monster is {Code:109013263 or 109013264,Dummy:false,AiScriptIndex:null};
    // 真领主死后占位目标由脚本自行销毁，客户端可能补报一次移除，不算击杀。
    public static bool IsWatcherMarker(LocalDungeonState run,LocalDungeonRoom room,uint actor)
    {
        if(run.Definition?.Id!=Watcher)return false;
        long index=actor-(long)LocalDungeonNavigation.ActorBase(run with {Room=room});
        return index>=0&&index<room.Monsters.Length&&room.Monsters[(int)index].Code==WatcherMarker;
    }
    // PVF 预览清单没有智慧产物，抽中那一档时只给材料。
    public static ImmutableArray<LocalDungeonDropReward> WatcherRewards(LocalWisdomReward reward)
        =>reward.Pool==1?PhaseRewards(reward,0,3).RemoveAt(0):PhaseRewards(reward,0,3);
}
