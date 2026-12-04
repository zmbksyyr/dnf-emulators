using System.Security.Cryptography;

namespace Dnf100.Multiplayer.Raids;

internal sealed class SiroccoFinalBattle100(SiroccoFinalPlan100 plan)
{
    private sealed class LoadedCoffin(Guid world,ushort controller)
    {
        internal Guid World {get;}=world;
        internal ushort Controller {get;}=controller;
        internal uint Damage {get;set;}
    }

    private readonly Dictionary<int,Guid> runs=[];
    private readonly Dictionary<int,LoadedCoffin> loadedWorlds=[];
    private readonly Dictionary<int,DateTimeOffset> supportReopens=[];
    private readonly byte[] types=new byte[plan.Coffins.Length];
    private DateTimeOffset? entryDeadline;
    private DateTimeOffset? wardDeadline;
    private DateTimeOffset? groggyDeadline;
    private uint health=plan.FullHealth;
    private byte origin;
    private bool started;
    internal SiroccoFinalPlan100 Plan {get;}=plan;
    internal bool Active {get;private set;}
    internal bool Finished {get;private set;}
    internal DateTimeOffset? NextDeadline=>supportReopens.Values.Select(time=>(DateTimeOffset?)time)
        .Concat([entryDeadline,wardDeadline,groggyDeadline]).Min();

    internal void Begin(LateRaidBoardChanges100 effects)
    {
        Active=true;
        AssignForms(effects);
    }

    internal bool CanSelect(int dungeon)=>Active&&(Plan.Coffins.Any(coffin=>coffin.Dungeon==dungeon)?groggyDeadline is null:
        loadedWorlds.Count>0&&Plan.Supports.Contains(dungeon)&&!supportReopens.ContainsKey(dungeon)&&
        (dungeon!=Plan.Suppression.Dungeon||groggyDeadline is null));

    internal LateRaidBoardChanges100? Enter(int dungeon,Guid run,DateTimeOffset now)
    {
        if(!CanSelect(dungeon)||run==Guid.Empty||!runs.TryAdd(dungeon,run))return null;
        var coffin=Plan.Coffins.SingleOrDefault(row=>row.Dungeon==dungeon);
        var effects=new LateRaidBoardChanges100();
        if(coffin is null)return effects;
        effects.Symbols.Add((coffin.Entered,1));
        if(entryDeadline is null)
        {
            entryDeadline=now.AddSeconds(Plan.EntryClock.Seconds);
            effects.Symbols.Add((Plan.ItemDamage,0));
            effects.Timers.Add((Plan.EntryClock,entryDeadline));
        }
        if(!started)
        {
            started=true;
            effects.Symbols.Add((Plan.Started,1));
            StartWardClock(now,effects);
        }
        return effects;
    }

    internal (SiroccoFinalForm100 Form,LateRaidBoardChanges100 Effects)? Loaded(int dungeon,Guid run,int map,Guid world,ushort controller)
    {
        var coffin=Plan.Coffins.SingleOrDefault(row=>row.Dungeon==dungeon&&row.Map==map);
        if(coffin is null||!Owns(dungeon,run)||world==Guid.Empty||controller is 0 or ushort.MaxValue||
           !loadedWorlds.TryAdd(dungeon,new(world,controller)))return null;
        var effects=new LateRaidBoardChanges100();
        effects.Symbols.Add((coffin.BossLoaded,1));
        return (Plan.Forms[types[Plan.Coffins.IndexOf(coffin)]],effects);
    }

    internal LateRaidBoardChanges100? RecordDamage(int dungeon,Guid run,Guid world,ushort controller,uint symbol,uint amount)
    {
        if(!Owns(dungeon,run)||!loadedWorlds.TryGetValue(dungeon,out var loaded)||loaded.World!=world||loaded.Controller!=controller||
           amount<=loaded.Damage||amount>Plan.FullHealth||!Plan.Coffins.Any(coffin=>coffin.Dungeon==dungeon&&coffin.Damage==symbol))return null;
        // The native assignment carries the current damage for this room, including prior hits.
        loaded.Damage=amount;
        var effects=new LateRaidBoardChanges100();
        effects.Symbols.Add((symbol,amount));
        return effects;
    }

    internal bool OwnsSupport(int dungeon,Guid run,int map)=>CanSelect(dungeon)&&Owns(dungeon,run)&&
        Support(dungeon)?.BossMaps.Contains(map)==true;

    internal bool IsLethalController(int dungeon,Guid run,int map,Guid world,ushort controller)=>
        OwnsBoss(dungeon,run,map,world,controller)&&loadedWorlds[dungeon].Damage>0&&
        loadedWorlds.Values.Sum(row=>(long)row.Damage)>=health;

    internal bool OwnsBoss(int dungeon,Guid run,int map,Guid world,ushort controller)=>
        Active&&Owns(dungeon,run)&&Plan.Coffins.Any(row=>row.Dungeon==dungeon&&row.Map==map)&&
        loadedWorlds.TryGetValue(dungeon,out var loaded)&&loaded.World==world&&loaded.Controller==controller;

    internal LateRaidBoardChanges100 Finish(int dungeon)
    {
        Active=false;
        Finished=true;
        var effects=new LateRaidBoardChanges100();
        StopEntryClock(effects);
        if(wardDeadline is not null)effects.Timers.Add((Plan.WardClock,null));
        wardDeadline=null;
        CancelSupportClocks(effects,Plan.Denial,Plan.Suppression,Plan.Roxy);
        runs.Clear();
        loadedWorlds.Clear();
        effects.Symbols.Add((Plan.Health,0));effects.Symbols.Add((Plan.Defeated,1));
        foreach(var coffin in Plan.Coffins)effects.Board.Add((coffin.Dungeon,RaidDungeonState.Clear));
        return effects;
    }

    internal LateRaidBoardChanges100? CompleteSupport(int dungeon,Guid run,int map,DateTimeOffset now)
    {
        var support=Support(dungeon);
        if(support is null||!OwnsSupport(dungeon,run,map))return null;
        runs.Remove(dungeon);
        var reopens=now.AddSeconds(support.Reopen.Seconds);
        supportReopens.Add(dungeon,reopens);
        var effects=new LateRaidBoardChanges100();
        effects.Board.Add((dungeon,RaidDungeonState.Close));
        if(dungeon==Plan.WardDungeon)
        {
            if(wardDeadline is not null)effects.Timers.Add((Plan.WardClock,null));
            wardDeadline=null;
        }
        effects.Timers.Add((support.Reopen,reopens));
        if(dungeon==Plan.Suppression.Dungeon)
        {
            (types[0],types[1],types[2])=(types[2],types[0],types[1]);
            PublishForms(effects);
        }
        else if(dungeon==Plan.Roxy.Dungeon&&types[0]==origin)
        {
            groggyDeadline=now.AddSeconds(Plan.GroggyClock.Seconds);
            effects.Symbols.Add((Plan.Groggy,1));
            effects.Timers.Add((Plan.GroggyClock,groggyDeadline));
            Eject(Plan.Suppression.Dungeon,effects);
            foreach(var coffin in Plan.Coffins)
                if(runs.ContainsKey(coffin.Dungeon)&&!loadedWorlds.ContainsKey(coffin.Dungeon))
                {
                    ResetCoffin(coffin,effects);
                    Eject(coffin.Dungeon,effects);
                }
        }
        return effects;
    }

    internal LateRaidBoardChanges100? Leave(int dungeon,Guid run)
    {
        if(!Owns(dungeon,run))return null;
        runs.Remove(dungeon);
        var coffin=Plan.Coffins.SingleOrDefault(row=>row.Dungeon==dungeon);
        if(coffin is null)return null;
        var effects=new LateRaidBoardChanges100();
        ResetCoffin(coffin,effects);
        if(!Plan.Coffins.Any(row=>runs.ContainsKey(row.Dungeon)))StopEntryClock(effects);
        if(loadedWorlds.Remove(dungeon)&&loadedWorlds.Count==0)ResetSupportRooms(effects);
        return effects;
    }

    internal LateRaidBoardChanges100 Tick(DateTimeOffset now)
    {
        var effects=new LateRaidBoardChanges100();
        foreach(var (dungeon,reopen) in supportReopens.Where(row=>row.Value<=now).ToArray())
        {
            supportReopens.Remove(dungeon);
            effects.Board.Add((dungeon,RaidDungeonState.Open));
            if(dungeon==Plan.WardDungeon&&started)StartWardClock(reopen,effects);
        }
        if(wardDeadline is {} ward&&ward<=now)
        {
            wardDeadline=null;
            started=false;
            StopEntryClock(effects);
            foreach(var coffin in Plan.Coffins)ResetCoffin(coffin,effects);
            effects.EjectDungeons.UnionWith(runs.Keys);
            runs.Clear();
            loadedWorlds.Clear();
            health=Plan.FullHealth;
            effects.Symbols.AddRange([(Plan.Floor,6),(Plan.Health,health),(Plan.Started,0),(Plan.Defeated,0)]);
            CancelSupportClocks(effects,Plan.Denial,Plan.Suppression,Plan.Roxy);
            foreach(int dungeon in Plan.Coffins.Select(row=>row.Dungeon).Concat(Plan.Supports))
                effects.Board.Add((dungeon,RaidDungeonState.Open));
            AssignForms(effects);
        }
        if(entryDeadline is {} entry&&entry<=now)
        {
            StopEntryClock(effects);
            effects.Symbols.Add((Plan.FloorFail,7));
            foreach(var coffin in Plan.Coffins)
                if(runs.Remove(coffin.Dungeon))
                {
                    ResetCoffin(coffin,effects);
                    effects.EjectDungeons.Add(coffin.Dungeon);
                }
            if(loadedWorlds.Count>0)ResetSupportRooms(effects);
            loadedWorlds.Clear();
        }
        if(groggyDeadline is {} groggy&&groggy<=now)
        {
            groggyDeadline=null;
            StopEntryClock(effects);
            uint remaining=(uint)Math.Max(1L,health-loadedWorlds.Values.Sum(coffin=>(long)coffin.Damage));
            if(remaining!=health)
            {
                health=remaining;
                effects.Symbols.Add((Plan.Health,health));
            }
            foreach(var coffin in Plan.Coffins)
                if(runs.ContainsKey(coffin.Dungeon))
                {
                    ResetCoffin(coffin,effects);
                    Eject(coffin.Dungeon,effects);
                }
            loadedWorlds.Clear();
            ResetSupportRooms(effects);
            AssignForms(effects);
        }
        return effects;
    }

    private bool Owns(int dungeon,Guid run)=>run!=Guid.Empty&&runs.GetValueOrDefault(dungeon)==run;

    private SiroccoFinalSupport100? Support(int dungeon)=>dungeon==Plan.Denial.Dungeon?Plan.Denial:
        dungeon==Plan.Suppression.Dungeon?Plan.Suppression:dungeon==Plan.Roxy.Dungeon?Plan.Roxy:null;

    private void StartWardClock(DateTimeOffset now,LateRaidBoardChanges100 effects)
    {
        wardDeadline=now.AddSeconds(Plan.WardClock.Seconds);
        effects.Timers.Add((Plan.WardClock,wardDeadline));
    }

    private void AssignForms(LateRaidBoardChanges100 effects)
    {
        int offset=RandomNumberGenerator.GetInt32(types.Length);
        for(int i=0;i<types.Length;i++)types[i]=Plan.Forms[(offset+i)%types.Length].Type;
        origin=types[RandomNumberGenerator.GetInt32(1,types.Length)];
        effects.Symbols.Add((Plan.OriginType,origin));
        PublishForms(effects);
    }

    private void PublishForms(LateRaidBoardChanges100 effects)
    {
        for(int i=0;i<types.Length;i++)effects.Symbols.Add((Plan.Coffins[i].Type,types[i]));
        effects.Symbols.Add((Plan.MatchingType,types[0]==origin?1u:0u));
    }

    private static void ResetCoffin(SiroccoFinalCoffin100 coffin,LateRaidBoardChanges100 effects)=>
        effects.Symbols.AddRange([(coffin.Entered,0),(coffin.BossLoaded,0),(coffin.Damage,0)]);

    private void StopEntryClock(LateRaidBoardChanges100 effects)
    {
        if(entryDeadline is not null)effects.Timers.Add((Plan.EntryClock,null));
        entryDeadline=null;
        if(groggyDeadline is not null)effects.Timers.Add((Plan.GroggyClock,null));
        groggyDeadline=null;
        effects.Symbols.AddRange([(Plan.Groggy,0),(Plan.ItemDamage,0)]);
    }

    private void ResetSupportRooms(LateRaidBoardChanges100 effects)
    {
        foreach(int support in Plan.Supports)
        {
            Eject(support,effects);
            if(support!=Plan.WardDungeon)effects.Board.Add((support,RaidDungeonState.Open));
        }
        CancelSupportClocks(effects,Plan.Suppression,Plan.Roxy);
    }

    private void Eject(int dungeon,LateRaidBoardChanges100 effects)
    {
        runs.Remove(dungeon);
        effects.EjectDungeons.Add(dungeon);
    }

    private void CancelSupportClocks(LateRaidBoardChanges100 effects,params SiroccoFinalSupport100[] supports)
    {
        foreach (var support in supports)
            if(supportReopens.Remove(support.Dungeon))effects.Timers.Add((support.Reopen,null));
    }
}
