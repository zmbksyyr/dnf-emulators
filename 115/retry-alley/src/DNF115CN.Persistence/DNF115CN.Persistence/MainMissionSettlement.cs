#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Persistence;

public enum MissionDungeonKind { Higher, Legion, Raid }
public sealed record SpecialDungeonMissionClear(MissionDungeonKind Kind,IReadOnlyList<SpecialDungeonOwner> Owners);
public sealed record MainMissionSettlementContext(MainMissionPeriod Period,long Milliseconds,int MinimumLevel,
    Func<int,int,MainMissionSignal,MainMissionDelta> Evaluate,MainMissionLimitEntitlement? LimitBonus);

public sealed partial class SqliteMainMissionStore
{
    public void AttachDungeonSettlements(Func<MainMissionSettlementContext> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if(factory.MissionSettlement!=null)throw new InvalidOperationException("Duplicate mission settlement registration");
        factory.MissionSettlement=(db,tx,state)=>
        {
            if(state.MissionClear is not { } clear || clear.Owners.Count==0)return;
            // Take one game-day snapshot while holding the settlement write lock. An unbound owner earns nothing.
            var current=context();
            string kind=clear.Kind switch
            {
                MissionDungeonKind.Higher=>"dungeon clear",MissionDungeonKind.Legion=>"legion",MissionDungeonKind.Raid=>"raid",
                _=>throw new InvalidDataException("Unknown dungeon mission kind")
            };
            var fact=new MainMissionSignal($"special-clear:{state.Content}:{state.RunId}",kind,
                PartySize:clear.Owners.Count,Higher:clear.Kind==MissionDungeonKind.Higher);
            foreach(var owner in clear.Owners.OrderBy(x=>x.Character))
                RecordInTransaction(db,tx,owner.Account,owner.Character,current.Period,current.Milliseconds,current.MinimumLevel,
                    fact,current.Evaluate,static ()=>{},current.LimitBonus,completionActivity:completionActivity);
        };
    }
}
