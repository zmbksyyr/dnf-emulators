namespace Dnf100.Multiplayer.Raids;

internal sealed class OzmaThrone100(OzmaThronePlan100 plan)
{
    private sealed record ThroneRun(Guid Run,Guid World,ushort Boss)
    {
        internal uint ReportedDamage;
    }
    private readonly Dictionary<int,ThroneRun> throneRuns=[];
    private RaidDungeonState armisState=RaidDungeonState.Hide,astarosState=RaidDungeonState.Hide;
    private Guid armisRun,astarosRun;
    private DateTimeOffset? armisReopens;
    private DateTimeOffset? armisExpires;
    private DateTimeOffset? recoveryAt;
    private uint health=plan.Health.Maximum;
    private bool protection;
    internal int ArmisDungeon=>plan.ArmisDungeon;
    internal int AstarosDungeon=>plan.Health.AstarosDungeon;
    internal bool ArmisOpen=>armisState==RaidDungeonState.Open;
    internal DateTimeOffset? NextDeadline=>new[]{armisReopens,armisExpires,recoveryAt}.Min();
    internal bool OwnsSupportDungeon(int dungeon)=>dungeon==ArmisDungeon||dungeon==AstarosDungeon;
    internal bool IsThroneDungeon(int dungeon)=>plan.Rooms.Any(row=>row.Dungeon==dungeon);
    internal (uint Symbol,uint Value) EntranceState=>(plan.EntranceSymbol,entranceValue);
    private uint entranceValue;
    internal void ObserveSymbols(IEnumerable<(uint Symbol,uint Value)> rows)
    {
        foreach(var row in rows)
            if(row.Symbol==plan.EntranceSymbol)entranceValue=row.Value;
    }
    internal bool IsEntrance(NativeRaidLayout layout,NativeRaidRoomSource map)=>
        IsThroneDungeon(layout.Dungeon)&&map.Cell==layout.Entrance&&!map.Boss&&
        map.PassiveCodes.Contains(109075193u)&&map.Actors.Any(a=>a.Template==109012566u&&a.CountsForClear);
    internal bool SupportOpen(int dungeon)=>dungeon==ArmisDungeon?ArmisOpen:
        dungeon==AstarosDungeon&&astarosState==RaidDungeonState.Open;

    internal OzmaThroneRoom100? Seat(int dungeon,int map)=>plan.Rooms.SingleOrDefault(row=>row.Dungeon==dungeon&&row.BossMap==map);
    internal bool CanDefeat(NativeOzmaBossRun room)=>astarosState==RaidDungeonState.Clear&&
        throneRuns.GetValueOrDefault(room.Dungeon)?.World==room.Source;

    internal LateRaidBoardChanges100 Finish(int winner)
    {
        var effects=new LateRaidBoardChanges100();
        effects.Symbols.AddRange([(plan.Health.Defeated,1),(plan.Health.KillDungeon,(uint)winner)]);
        health=0;
        effects.Symbols.AddRange([(plan.Health.Boss,0),(plan.Health.Pattern,0)]);
        effects.Board.Add((winner,RaidDungeonState.Clear));
        if(armisReopens.HasValue)effects.Timers.Add((plan.ArmisReopen,null));
        if(armisExpires.HasValue)effects.Timers.Add((plan.ArmisExpires,null));
        if(recoveryAt.HasValue)effects.Timers.Add((plan.Health.Recovery,null));
        armisReopens=armisExpires=recoveryAt=null;
        armisRun=astarosRun=Guid.Empty;
        throneRuns.Clear();
        return effects;
    }

    internal LateRaidBoardChanges100? ThroneLoaded(int dungeon,Guid run,int map,Guid world,ushort boss)
    {
        var seat=Seat(dungeon,map);
        if(seat is null||run==Guid.Empty||world==Guid.Empty||boss is 0 or ushort.MaxValue||
           !throneRuns.TryAdd(dungeon,new(run,world,boss)))return null;
        var effects=new LateRaidBoardChanges100();
        effects.Symbols.Add((plan.PartyCount,(uint)throneRuns.Count));
        effects.Symbols.Add((seat.Entered,1));
        if(recoveryAt.HasValue)
        {
            recoveryAt=null;
            effects.Symbols.Add((plan.Health.RecoveryState,0));
            effects.Timers.Add((plan.Health.Recovery,null));
        }
        if(armisState==RaidDungeonState.Hide)
        {
            effects.Symbols.Add((plan.Started,1));
            SetArmis(RaidDungeonState.Open,effects);
        }
        // A new world creates fresh monster actors and loses the local HP/form
        // state. Reapply the live raid state after its loading barrier.
        effects.Symbols.Add((seat.Damage,0));
        effects.Symbols.AddRange([(plan.Health.Form,astarosState==RaidDungeonState.Clear?1u:0u),
            (plan.Health.Protection,protection?1u:0u)]);
        PublishHealth(effects);
        return effects;
    }

    internal LateRaidBoardChanges100? RecordDamage(int dungeon,Guid run,int map,Guid world,ushort boss,uint symbol,uint value)
    {
        var seat=Seat(dungeon,map);
        if(seat is null||seat.Damage!=symbol||throneRuns.GetValueOrDefault(dungeon) is not {} current||
           current.Run!=run||current.World!=world||current.Boss!=boss||value>plan.Health.Maximum||
           value<=current.ReportedDamage)return null;
        // A lane reports a cumulative counter for its current room. Count the
        // increment once, including when two party members report the same hit.
        uint delta=value-current.ReportedDamage;
        current.ReportedDamage=value;
        health-=Math.Min(delta,health-1);
        var effects=new LateRaidBoardChanges100();
        effects.Symbols.Add((symbol,value));
        PublishHealth(effects);
        return effects;
    }

    internal LateRaidBoardChanges100? LethalHit(int dungeon,Guid run,int map,Guid world,ushort boss,out bool finish)
    {
        finish=false;
        var seat=Seat(dungeon,map);
        if(seat is null||throneRuns.GetValueOrDefault(dungeon) is not {} current||
           current.Run!=run||current.World!=world||current.Boss!=boss||health==0)return null;
        if(astarosState==RaidDungeonState.Clear)
        {
            finish=true;
            return new();
        }
        health=1;
        var effects=new LateRaidBoardChanges100();
        PublishHealth(effects);
        return effects;
    }

    internal bool EnterSupport(int dungeon,Guid run)
    {
        if(!SupportOpen(dungeon)||run==Guid.Empty)return false;
        ref Guid current=ref (dungeon==ArmisDungeon?ref armisRun:ref astarosRun);
        if(current!=Guid.Empty)return false;
        current=run;
        return true;
    }

    internal bool OwnsSupport(int dungeon,Guid run,int map)=>
        SupportOpen(dungeon)&&run!=Guid.Empty&&(dungeon==ArmisDungeon?
            map==plan.ArmisBossMap&&armisRun==run:map==plan.Health.AstarosBossMap&&astarosRun==run);

    internal LateRaidBoardChanges100? ClearSupport(int dungeon,Guid run,int map,DateTimeOffset now)
    {
        if(!OwnsSupport(dungeon,run,map))return null;
        var effects=new LateRaidBoardChanges100();
        if(dungeon==AstarosDungeon)
        {
            astarosRun=Guid.Empty;
            astarosState=RaidDungeonState.Clear;
            protection=false;
            effects.Board.Add((AstarosDungeon,astarosState));
            effects.Symbols.AddRange([(plan.Health.Form,1),(plan.Health.Protection,0)]);
            PublishHealth(effects);
            return effects;
        }
        armisRun=Guid.Empty;
        SetArmis(RaidDungeonState.Close,effects);
        effects.Symbols.Add((plan.ArmisBuff,1));
        armisReopens=now.AddSeconds(plan.ArmisReopen.Seconds);
        armisExpires=now.AddSeconds(plan.ArmisExpires.Seconds);
        effects.Timers.Add((plan.ArmisReopen,armisReopens));
        effects.Timers.Add((plan.ArmisExpires,armisExpires));
        return effects;
    }

    internal LateRaidBoardChanges100? Leave(int dungeon,Guid run,DateTimeOffset now)
    {
        if(run==Guid.Empty)return null;
        if(dungeon==ArmisDungeon&&armisRun==run)armisRun=Guid.Empty;
        if(dungeon==AstarosDungeon&&astarosRun==run)astarosRun=Guid.Empty;
        if(throneRuns.GetValueOrDefault(dungeon)?.Run!=run)return null;
        throneRuns.Remove(dungeon);
        var effects=new LateRaidBoardChanges100();
        effects.Symbols.Add((plan.PartyCount,(uint)throneRuns.Count));
        effects.Symbols.Add((plan.Rooms.Single(row=>row.Dungeon==dungeon).Entered,0));
        if(throneRuns.Count==0&&health<plan.Health.Maximum)
        {
            foreach(var seat in plan.Rooms)effects.Symbols.Add((seat.Damage,0));
            PublishHealth(effects);
            recoveryAt=now.AddSeconds(plan.Health.Recovery.Seconds);
            effects.Symbols.Add((plan.Health.RecoveryState,1));
            effects.Timers.Add((plan.Health.Recovery,recoveryAt));
        }
        return effects;
    }

    internal LateRaidBoardChanges100 Tick(DateTimeOffset now)
    {
        var effects=new LateRaidBoardChanges100();
        if(armisReopens is {} reopen&&reopen<=now)
        {
            armisReopens=null;
            effects.Timers.Add((plan.ArmisReopen,null));
            SetArmis(RaidDungeonState.Open,effects);
        }
        if(armisExpires is {} expires&&expires<=now)
        {
            armisExpires=null;
            effects.Timers.Add((plan.ArmisExpires,null));
            effects.Symbols.Add((plan.ArmisBuff,0));
        }
        if(recoveryAt is {} healing&&healing<=now)
        {
            var rules=plan.Health;
            long seconds=rules.Recovery.Seconds;
            long ticks=1+(now-healing).Ticks/(seconds*TimeSpan.TicksPerSecond);
            long needed=(rules.Maximum-health+rules.RecoveryAmount-1)/rules.RecoveryAmount;
            health=(uint)Math.Min(rules.Maximum,health+Math.Min(ticks,needed)*rules.RecoveryAmount);
            PublishHealth(effects);
            recoveryAt=health==rules.Maximum?null:healing.AddSeconds(ticks*seconds);
            if(recoveryAt is null)effects.Symbols.Add((rules.RecoveryState,0));
            effects.Timers.Add((rules.Recovery,recoveryAt));
        }
        return effects;
    }

    private void SetArmis(RaidDungeonState state,LateRaidBoardChanges100 effects)
    {
        armisState=state;
        effects.Board.Add((plan.ArmisDungeon,state));
    }

    private void PublishHealth(LateRaidBoardChanges100 effects)
    {
        effects.Symbols.AddRange([(plan.Health.Boss,health),(plan.Health.PatternMaximum,health)]);
        PublishPattern(effects,health);
    }

    private void PublishPattern(LateRaidBoardChanges100 effects,uint pattern)
    {
        var rules=plan.Health;
        effects.Symbols.Add((rules.Pattern,pattern));
        if(astarosState==RaidDungeonState.Hide&&pattern<=rules.AstarosAt)
        {
            astarosState=RaidDungeonState.Open;
            effects.Board.Add((rules.AstarosDungeon,astarosState));
        }
        if(astarosState!=RaidDungeonState.Clear&&!protection&&pattern<=rules.ProtectionAt)
        {
            protection=true;
            effects.Symbols.Add((rules.Protection,1));
        }
    }
}
