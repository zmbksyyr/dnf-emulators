#nullable enable
namespace DNF115CN.Game.Protocol;
public static class Cn110QuestEventR39
{
 public static bool SharedEffectUsable(bool owned)=>owned;
 public static bool WarmNestExchange(bool costMet)=>costMet;
 public static bool MainQuestRoomCleared(bool monstersCleared)=>monstersCleared;
 public static bool PioneerDialogueOnce(bool alreadySeen)=>!alreadySeen;
 public static string GoToTown(string town)=>town;
 public static bool PartyPlayTaskComplete(bool allyClear)=>allyClear;
 public static int TrainingPassPoints(params int[] clears){var n=0;foreach(var x in clears)n+=x;return n;}
}
