#nullable enable
using System;
using System.Collections.Generic;
namespace DNF115CN.Game.Protocol;
public static class Cn110MarketSpiralR40
{
 private static readonly HashSet<string> Entries=new(StringComparer.OrdinalIgnoreCase){"CN-1.0.7-L807", "CN-1.0.7-L809", "CN-1.0.7-L815", "CN-1.0.7-L820", "CN-1.0.7-L824", "CN-1.0.7-L825", "CN-1.0.7-L826", "CN-1.0.7-L827", "CN-1.0.7-L828"};
 public static bool Covers(string id)=>Entries.Contains(id);
 public static bool MarketConfirmValid(bool serverItemMatches)=>serverItemMatches;
 public static bool SpiralEntryAllowed(int floor)=>floor>=1&&floor<=15;
 public static bool HigherFloorBackfillsRewards(int selectedFloor,int priorClaimed)=>selectedFloor>priorClaimed;
 public static bool ResumeKeepsCurrentFloor(bool disconnected)=>disconnected;
 public static bool SeasonActivationValid(bool accountCharacterActive)=>accountCharacterActive;
}
