#nullable enable
using System;
using System.Collections.Generic;

namespace DNF115CN.Game.Protocol;

public static class Cn110PartyRewardR37
{
    public sealed record Member(int Id,bool Loaded,int Stage,bool Settled,bool CardReady);
    public static Member[] AdvanceTogether(Member[] members,int stage)
    {
        var result=new Member[members.Length];
        for(int i=0;i<members.Length;i++) result[i]=members[i] with { Loaded=true,Stage=stage };
        return result;
    }
    public sealed record RewardState(HashSet<int> Claimed,int Materials,int Rewards);
    public static RewardState ClaimPreyReward(RewardState s,int characterId,bool eligible,int materialCost)
    {
        if(!eligible || s.Claimed.Contains(characterId) || s.Materials<materialCost) return s;
        var c=new HashSet<int>(s.Claimed){characterId};
        return s with { Claimed=c,Materials=s.Materials-materialCost,Rewards=s.Rewards+1 };
    }
    public sealed record ImprintProgress(int CharacterId,int Progress,bool Persisted);
    public static ImprintProgress SaveImprint(int id,int progress)=>new(id,progress,true);
    public static ImprintProgress RestoreImprint(ImprintProgress p)=>p;
}
