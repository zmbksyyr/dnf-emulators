#nullable enable
using System;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115MainMissionService
{
    // [SERVER_POLICY V5-MM-8] One credit for each participant in a terminal special-dungeon settlement.
    // Only actual participants count toward the party threshold. Drop limits do not suppress a valid clear.
    public void AttachDungeonSettlements()=>store.AttachDungeonSettlements(()=>
    {
        var (daily,weekly)=catalog();
        if(daily?.Path!=PvfMainMissionCatalog.DailyPath || weekly?.Path!=PvfMainMissionCatalog.WeeklyPath)
            throw new InvalidDataException("Pinned mission settlement catalog unavailable");
        var now=clock.GetUtcNow();var period=PeriodAt(now);var bonus=LimitPreview(daily,period.Day);
        return new(period,now.ToUnixTimeMilliseconds(),Math.Max(daily.JoinableLevel,weekly.JoinableLevel),
            (cycle,id,fact)=>Evaluate((cycle==0?daily:weekly).Missions.Single(m=>m.Index==id),fact),
            bonus==null?null:new MainMissionLimitEntitlement(bonus.Item,bonus.Quantity));
    });
}
