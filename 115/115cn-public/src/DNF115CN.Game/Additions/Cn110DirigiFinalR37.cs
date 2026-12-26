#nullable enable
using System;

namespace DNF115CN.Game.Protocol;

public static class Cn110DirigiFinalR37
{
    public sealed record Run(int Phase,bool PuppetStarted,bool HpLocked,bool InTown,bool Failed,int Revives,bool Rewarded,int Clears,bool Occupied,bool Historical,bool Retreated);
    public static Run EnterFinal(Run r)=>r with { Phase=Math.Max(r.Phase,3),PuppetStarted=true,HpLocked=true };
    public static Run Fail(Run r)=>r with { Failed=true,InTown=true,Rewarded=false };
    public static Run Revive(Run r)=>r.Revives>0 ? r with { Revives=r.Revives-1,Failed=false } : throw new InvalidOperationException("revives");
    public static Run RetryState(Run r)=>r.Failed ? r with { InTown=true } : r;
    public static bool BlocksStartupOnRuleFingerprint(Run r)=>r.Occupied && !r.Historical;
    public static bool CanReenterHardFinalAfterRetreat(Run r)=>!r.Retreated;
    public static bool FullThreePartyRestored=>false;
}
