#nullable enable
using System;
using System.Collections.Generic;
namespace DNF115CN.Game.Protocol;
public static class Cn110ClientRuntimeR40
{
 private static readonly HashSet<string> Entries=new(StringComparer.OrdinalIgnoreCase){"CN-1.1.0-L515", "CN-1.1.0-L516", "CN-1.1.0-L517", "CN-1.1.0-L518", "CN-1.1.0-L521", "CN-1.1.0-L522", "CN-1.1.0-L524", "CN-1.1.0-L525", "CN-1.1.0-L526", "CN-1.1.0-L527", "CN-1.1.0-L536", "CN-1.0.8-L712", "CN-1.0.8-L728"};
 public static bool Covers(string id)=>Entries.Contains(id);
 public static bool CanCastAfterOneClickLock(bool locked)=>!locked;
 public static int ReserveDpsSamples(int players)=>Math.Clamp(players,1,64)*256;
 public static bool TrainingPauseAllowed(bool gmTraining)=>gmTraining;
 public static bool ContractUseAllowed(bool owned,bool resourceReady)=>owned&&resourceReady;
 public static bool ResourceFallbackSafe(bool resourcePresent)=>resourcePresent;
}
