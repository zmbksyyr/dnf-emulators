#nullable enable
using System;

namespace DNF115CN.Game.Protocol;

public static class Cn110CharacterSkillR36
{
    public sealed record CharacterUi(int FameTier, bool FamePopup, int Fatigue, bool EliteParty, bool AutoSkillBusy, string AttackType, bool Sheathed);
    public static CharacterUi RefreshFame(CharacterUi s, int newTier) => s with { FamePopup=newTier>s.FameTier, FameTier=Math.Max(s.FameTier,newTier) };
    public static int VisiblePartyFatigue(CharacterUi s) => s.EliteParty ? s.Fatigue : s.Fatigue;
    public static CharacterUi AutoAllocateDarkKnight(CharacterUi s) => s with { AutoSkillBusy=false };
    public static CharacterUi RefreshStats(CharacterUi s) => s with { AttackType=s.AttackType };
    public static CharacterUi SyncBladeSheath(CharacterUi s, bool sheathed) => s with { Sheathed=sheathed };
}
