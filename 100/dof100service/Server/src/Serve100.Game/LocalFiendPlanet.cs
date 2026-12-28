using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalFiendPlanetCommand(uint Kind,uint Value):SessionCommand;
public sealed record LocalFiendDrainCommand(Guid RunId,LocalDungeonBossConfirmationCommand? Confirmation=null):SessionCommand;
public sealed record LocalFiendPlanetOutcome(LocalDungeonState? Next,LocalRaidState? Raid=null):IModuleOutcome
{
    public string Status=>Next is null?"Rejected":"Accepted";
    public ImmutableArray<IModuleState> StateChanges=>Next is null?[]:Raid is null?[Next]:[Next,Raid];
}

// One party tackles the two worlds in sequence. The other world's committed
// clear is owned by LocalClassicRaidRun, never by a C1546 HP report.
public sealed record LocalFiendPlanet(uint Dungeon,uint Mode,uint Hp)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public LocalDungeonDeathCommand? PendingDeath {get;init;}
    public bool Black=>Dungeon==291100364;
    public bool Defeated=>Mode==9&&Hp==0;
    public static bool InRoom(uint dungeon,uint map)=>(dungeon,map) is (291100364,292105963) or (291100339,292105960);
    public static LocalFiendPlanet Start(uint dungeon,LocalClassicRaidRun? raid=null)=>dungeon switch
    {
        291100364=>new(dungeon,5,raid?.BlackHp??100),291100339=>new(dungeon,7,raid?.WhiteHp??100),
        _=>throw new InvalidDataException("Not a Fiend War final world")
    };

    public LocalFiendPlanet? Report(uint kind,uint value)
    {
        if(kind==1&&Mode is >=5 and <=8&&value==Mode)
            return this with {Mode=Mode is 6 or 8?9u:Mode+1};
        // Op 0 is also sent on retreat. Only a save in the damage window
        // completes a cycle. A surviving boss begins its next two planets.
        if(kind!=2||Mode!=9||Hp==0||value>Hp)return null;
        return this with {Hp=value,Mode=value==0?9u:Black?5u:7u,PendingDeath=value==0?PendingDeath:null};
    }

    public static CommandEffect Apply(LocalFiendPlanetCommand command,CommandContext context,TimeProvider time)
    {
        var snapshot=context.Snapshot;
        var account=snapshot.Get<LocalAccountSnapshot>();
        if(account is not {Selected.Gameplay.Progression.Hp:>0}||!LocalEntryRules.Owns(account,context.SessionId)
            ||snapshot.Get<LocalRaidState>() is not {ValidClassic:true,Classic:{Prey:false,Single:false} raid,Timer:{Running:true} timer}
            ||!LocalClassicRewards.InLobby(snapshot.Get<LocalChannelState>(),raid)
            ||snapshot.Get<LocalDungeonState>() is not {Gate:LocalClassicRaidRun.FiendGate,Phase:LocalDungeonPhase.Ready,
                Room:{} room,Definition:{} map,Death:null,DungeonCleared:false,FiendPlanet:{} planet} run
            ||!run.Current(account)||run.RunId==Guid.Empty||!run.InitializedRooms.Contains((room.X,room.Y))
            ||!InRoom(map.Id,room.MapId)||planet.Dungeon!=map.Id||!raid.Available(timer.Elapsed(time)).Contains(map.Id)
            ||planet.Report(command.Kind,command.Value) is not {} next)
            return new("FiendPlanet",new LocalFiendPlanetOutcome(null));
        LocalRaidState? saved=null;
        // 零血仍需本房击杀和通关确认。未提交击杀就离场不能下次直接跳过领主。
        if(command.Kind==2&&next.Hp>0)
            saved=snapshot.Get<LocalRaidState>()! with {Classic=next.Black?raid with {BlackHp=next.Hp}:raid with {WhiteHp=next.Hp}};
        return new("FiendPlanet",new LocalFiendPlanetOutcome(run with {FiendPlanet=next},saved));
    }
}
