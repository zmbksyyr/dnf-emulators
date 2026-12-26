#nullable enable
using System;
namespace DNF115CN.Game.Protocol;
public static class Cn110MichelRaidR39
{
 public sealed record Run(int Phase,int Route,bool CorridorOpen,bool Summoned,bool MeterFull,bool ChainApplied,bool SanctuaryOpen,int SharedHp,int Revives,int ReviveWait,bool Rewarded,bool Auction,bool PotionAllowed,int HpScale,bool MatchMode,int ClearedSites);
 public static Run EnterCorridor(Run r)=>r with{CorridorOpen=true};
 public static bool CanEnterSummon(bool summoned,bool meterFull)=>summoned&&meterFull;
 public static Run ApplyDisciplineChain(Run r)=>r with{ChainApplied=true};
 public static Run SetSanctuary(Run r,bool open)=>r with{SanctuaryOpen=open};
 public static Run AdvancePhase(Run r,int phase)=>r with{Phase=Math.Max(r.Phase,phase)};
 public static Run ShareAngelHp(Run r,int hp)=>r with{SharedHp=Math.Max(0,hp)};
 public static Run Revive(Run r,int wait)=>r.Revives>0?r with{Revives=r.Revives-1,ReviveWait=Math.Clamp(wait,5,30)}:r;
 public static Run Reward(Run r,bool hard,bool bagFull)=>r with{Rewarded=true,Auction=hard};
 public static bool CanUsePotion(string mode,string potion)=>mode.Equals(potion,StringComparison.OrdinalIgnoreCase);
 public static int ScaleHp(int percent)=>100+Math.Max(0,percent);
 public static int WeeklyRoute(int week)=>Math.Abs(week)%4;
 public static Run FixRouteForRun(Run r,int week)=>r with{Route=WeeklyRoute(week)};
 public static bool MatchRewardEligible(int clearedSites)=>clearedSites>=2;
 public static int MatchTimeLimitMinutes=>60;
}
