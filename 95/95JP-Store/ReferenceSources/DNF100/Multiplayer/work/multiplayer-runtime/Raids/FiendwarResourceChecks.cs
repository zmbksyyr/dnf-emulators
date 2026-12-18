using System.Text.Json;

namespace Dnf100.Multiplayer.Raids;

// Exercise the actual indexed CN100 resource, rather than synthetic 95 rooms.
// These assertions cover the pure calculation only, not network combat/loot.
internal static class FiendwarResourceChecks
{
    internal static string[] Run(FiendwarScript definition)
    {
        var checks=new List<string>();
        Check(definition.Script.Path=="etc/raid/fiendwar_kr/fiendwar.etc"&&definition.Script.WaitingRoom==new RaidWaitingRoom(57,2)&&
            definition.Script.EntryCost==new RaidCost(10306760,1)&&definition.MemberMax==8&&definition.MinimumMembers==1&&definition.TotalSeconds==3600,
            "indexed-100-entry-definition");
        Check(definition.Script.Phases[0].Rewards.Any(r=>r is {Kind:"trophy_shop",ItemId:-1,RawB:8000})&&
            definition.Script.Phases[0].Rewards.Any(r=>r is {Kind:"trophy_shop",ItemId:>0}),"100-trophy-declarations-preserved-without-grants");
        var now=DateTimeOffset.UnixEpoch;var instance=Guid.NewGuid();
        var engine=new FiendwarBattlefield(definition,new(1,1,1,1,1));
        var original=engine.Create(instance,now,100).State;var before=Snapshot(original);
        Check(Snapshot(engine.Create(instance,now,100).State)==before,"fixed-seed-replay-preserves-initial-state");
        Check(original.Areas.Count==30&&original.Areas.Where(p=>p.Value.Enemy is not null).Select(p=>p.Key).Order().SequenceEqual(new[]{14,16,18}),
            "three-native-invasion-lanes");
        var monsters=engine.Tick(original,now.AddSeconds(1)).State;
        Check(monsters.Areas.Values.Count(a=>a.Monster is not null)==3,"neutral-monster-clock");
        long serial=original.Areas[14].Enemy!.Value.Serial;
        var warning=engine.Tick(original,now.AddSeconds(95)).State;
        // The KR resource warns the destination (9) five seconds before the
        // army moves from 14 to 9; the source is not the warning location.
        Check(warning.Areas[9].Warning&&warning.Areas[14].Enemy?.Serial==serial,"warning-precedes-lane-movement");
        var moved=engine.Tick(original,now.AddSeconds(100)).State;
        Check(moved.Areas[9].Enemy?.Serial==serial&&moved.Areas[14].Enemy?.Serial!=serial&&moved.Areas.Values.Count(a=>a.Enemy?.Serial==serial)==1,"lane-move-preserves-unit-identity");
        var occupied=engine.Occupy(original,14,true,now.AddSeconds(30)).State;
        Check(occupied.Timers[new("move_enemy",14)].FrozenRemaining==TimeSpan.FromSeconds(70)&&
            ReferenceEquals(engine.Occupy(occupied,14,true,now.AddSeconds(45)).State,occupied),"occupation-freezes-clock-once");
        var held=engine.Tick(occupied,now.AddSeconds(121)).State;
        Check(held.Areas[14].Enemy?.Serial==serial,"occupied-enemy-does-not-advance");
        var resumed=engine.Occupy(held,14,false,now.AddSeconds(121)).State;
        Check(resumed.Timers[new("move_enemy",14)].FrozenRemaining is null&&resumed.Timers[new("move_enemy",14)].End==now.AddSeconds(191),
            "leaving-resumes-remaining-clock");
        int radar=definition.Areas.Single(r=>r.Value.Roles.Contains("[radar area]")).Key;
        var cleared=engine.CompleteArea(original,radar,now.AddSeconds(10)).State;
        Check(cleared.Symbols["[radar state]"]==1&&original.Symbols["[radar state]"]==0&&cleared.FacilitiesDestroyed,
            "facility-clear-publishes-buff-without-editing-old-state");
        var target=new FiendwarDungeonTarget(instance,14,definition.Areas[14].DungeonId,original.Revision,0,serial,0,0)
            {Side=FiendwarTargetSide.Enemy,Grade=original.Areas[14].Enemy!.Value.Grade};
        bool refused=false;
        try{engine.CompleteArea(original,14,now.AddSeconds(2),target with{EnemySerial=serial+1});}catch(FiendwarEntryChangedException){refused=true;}
        Check(refused&&Snapshot(original)==before,"stale-encounter-cannot-clear-another-unit");
        var defeat=engine.CompleteArea(original,14,now.AddSeconds(2),target).State;
        refused=false;try{engine.CompleteArea(defeat,14,now.AddSeconds(3),target);}catch(FiendwarEntryChangedException){refused=true;}
        Check(defeat.Areas[14].Enemy is null&&refused,"same-defeat-cannot-be-applied-twice");
        var expired=engine.Tick(original,now.AddSeconds(3600)).State;
        Check(expired.Failed&&!expired.Cleared&&expired.Timers.IsEmpty&&expired.PendingMoves.IsEmpty&&expired.PendingProduction.IsEmpty&&expired.Merchant is null&&
            ReferenceEquals(engine.Tick(expired,now.AddSeconds(7200)).State,expired),"global-timeout-is-terminal");
        Check(Snapshot(original)==before,"original-published-state-remains-immutable");
        return checks.ToArray();
        void Check(bool condition,string label){if(!condition)throw new InvalidDataException("Fiendwar native resource check failed: "+label);checks.Add(label);}
    }
    private static string Snapshot(FiendwarFieldState s)=>JsonSerializer.Serialize(new{s.Instance,s.Revision,s.Started,s.Deadline,
        areas=s.Areas.OrderBy(p=>p.Key),symbols=s.Symbols.OrderBy(p=>p.Key),dungeons=s.Dungeons.OrderBy(p=>p.Key),
        timers=s.Timers.OrderBy(p=>p.Key.Kind).ThenBy(p=>p.Key.Area),s.Merchant,s.NextUnit,s.RandomState,s.Cleared,s.Failed,s.FacilitiesDestroyed,
        s.BaseThreatened,s.EventSequence,movies=s.MovieEvents.OrderBy(p=>p.Key),warnings=s.WarningEvents.OrderBy(p=>p.Key),
        pendingMoves=s.PendingMoves.OrderBy(p=>p.Key),pendingProduction=s.PendingProduction.OrderBy(p=>p.Key)});
}
