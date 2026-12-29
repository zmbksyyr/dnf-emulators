#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using DNF115CN.Game.Sessions;

namespace DNF115CN.Game.Protocol;

// [SERVER_POLICY V5-ST-5] Current PVF parameter 50000 is a relative +50% local
// bonus. The original official probability formula is unproven. Preserve mythic
// probability, configured item pools, entry costs and the authored solo dungeon.
public static class Cn115StampTourEffects
{
    public static bool Applies(IReadOnlyList<int> buffs,int id,int dungeon,int members,int? channelType=0)=>
        AllowedChannel(channelType) && members==1 && buffs.Contains(id) && ((id==1340 && dungeon==100002511) || (id==1341 && dungeon==100000151));

    public static bool AllowedChannel(int? type)=>type.HasValue && type is not (4 or 5 or 7);

    internal static bool Active(GameConnectionState c,int id,int dungeon)
    {
        if(c.Session.State!=SessionState.CharacterSelected || c.Session.AccountId is not long a ||
            c.Session.SelectedCharacterId is not long role || c.MainMissions?.StampTour is not {} tour)return false;
        long revision=c.Session.SelectionRevision;
        void Current()
        {
            c.Disconnected.ThrowIfCancellationRequested();
            if(c.Session.State!=SessionState.CharacterSelected || c.Session.AccountId!=a ||
                c.Session.SelectedCharacterId!=role || c.Session.SelectionRevision!=revision)
                throw new InvalidDataException("Stamp effect owner changed");
        }
        // Read the live party roster and channel catalog. Unknown composition is fail-closed.
        return Applies(tour.Detail(a,role,Current).ActiveBuffs,id,dungeon,tour.PartyMembers(c),tour.ChannelType(c));
    }

    public static WisdomRewardRates Wisdom(WisdomRewardRates rates,bool active)
    {
        rates.Validate();
        return active ? rates with {EpicPercent=Math.Min(100m-rates.MythicPercent,rates.EpicPercent*1.5m)} : rates;
    }

    public static int? Intruder(PvfWatcherCatalog rules,Cn115WatcherRandomPolicy policy,int dungeon,uint seed,bool active)
    {
        if(!active)return policy.Intruder(rules,dungeon,seed);
        policy.Validate();long scale=policy.BreakInScale??1000000;
        var rows=dungeon==rules.BasicDungeon?rules.BasicChances:dungeon==rules.RewardDungeon?rules.RewardChances:Array.Empty<PvfWatcherCatalog.Chance>();
        long total=rows.Sum(x=>(long)x.Weight);if(total>scale)throw new InvalidDataException("Stamp intruder base weights");
        long draw=Cn115WatcherRandomPolicy.Draw(seed,"intruder").NextInt64(scale);
        foreach(var row in rows)
        {
            long weight=row.Weight;
            if(row.Monster==109013261)weight+=Math.Min(scale-total,row.Weight/2L);
            if((draw-=weight)<0)return row.Monster;
        }
        return null;
    }
}
