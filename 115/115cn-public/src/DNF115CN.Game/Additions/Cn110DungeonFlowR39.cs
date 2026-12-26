#nullable enable
namespace DNF115CN.Game.Protocol;
public static class Cn110DungeonFlowR39
{
 public static bool CanConsumeRelicOnEntry(bool owned)=>owned;
 public static bool NabelSoloMovieAndReward(int bossClears)=>bossClears>=5;
 public static bool MistCurtainMemoryAndOrb(bool memory,bool orb)=>memory&&orb;
 public static int ApocalypseHpMultiplier(int extraPercent)=>1+extraPercent/100;
 public static bool TremblingEarthCanSettle(bool returnedCenter,bool monstersCleared)=>returnedCenter&&monstersCleared;
}
