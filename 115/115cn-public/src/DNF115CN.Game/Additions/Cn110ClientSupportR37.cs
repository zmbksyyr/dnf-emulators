#nullable enable
using System;
using System.Collections.Generic;

namespace DNF115CN.Game.Protocol;

public static class Cn110ClientSupportR37
{
    static readonly HashSet<string> TreasureWords=new(StringComparer.Ordinal){"????","????"};
    public static bool TriggerTownTreasureEffect(string text)=>TreasureWords.Contains(text);
    public static TimeSpan BeastPurifierCooldown=>TimeSpan.FromMinutes(5);
    public static bool KeyRepeatProfessionSelectable(bool dropdownVisible,bool settingsOverlay)=>dropdownVisible && !settingsOverlay;
    public static (string intelligence,string clone,string sun) BundledScriptVersions() => ("1.0.0","1.2.2","1.0.7");
    public static bool SameLayoutCanCheckUpdate(Version version)=>version>=new Version(1,0,4);
    public static bool AutomatedCheckEqualsFullLiveCoverage=>false;
    public static bool IsExplicitlyUnimplemented(string feature)=>feature is "transfer-stone-mail" or "anniversary-gold-stone-cooldown" or "deleted-name-retention";
}
