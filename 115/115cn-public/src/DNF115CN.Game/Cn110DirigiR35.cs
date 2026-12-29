#nullable enable
using System;

namespace DNF115CN.Game.Protocol;

public static class Cn110DirigiR35
{
    public enum Mode { Solo, LocalMatch }
    public sealed record Run(Mode Mode, int Region, int MiniBosses, bool BossUnlocked, int Charge, bool MoviePlayed, bool RewardReady, bool PendingSettlement, int SharedBossHp, bool EliteStatePreserved);
    public static Run Start(Mode mode, int seed) => new(mode,Math.Abs(seed%4),0,false,0,false,false,false,100,false);
    public static Run DefeatMiniBoss(Run r) => (r.MiniBosses+1)>=2 ? r with { MiniBosses=r.MiniBosses+1, BossUnlocked=true } : r with { MiniBosses=r.MiniBosses+1 };
    public static Run DefeatBoss(Run r, int chargeGain) => r with { Charge=Math.Clamp(r.Charge+Math.Max(0,chargeGain),0,100) };
    public static bool CanActivate(Run r) => r.Charge>=100;
    public static Run Finish(Run r) => r with { MoviePlayed=true, RewardReady=true, PendingSettlement=true };
    public static Run ClearSettlement(Run r) => r with { PendingSettlement=false };
    public static Run Wipe(Run r) => r with { SharedBossHp=0, EliteStatePreserved=true };
    public static Run SyncSharedHp(Run r, int hp) => r with { SharedBossHp=Math.Max(0,hp) };
    public static bool CanNavigate(bool areaCleared, bool destinationExists) => !areaCleared || destinationExists;
    public static bool StageTransitionAllowed(bool expelled) => expelled;
    public static bool MovementArrowVisible(bool destinationExists) => destinationExists;
    public static int SynthesisWaitSeconds => 5;
    public static bool AccountPartyBlocked(bool pendingSettlement) => pendingSettlement;
    public static int DisplayFatigue(int fatigue) => Math.Max(0,fatigue);
}
