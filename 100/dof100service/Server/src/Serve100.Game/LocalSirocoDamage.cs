using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalSirocoDamageCommand(uint Symbol,uint Damage):SessionCommand;
public sealed record LocalSirocoDamageOutcome(string Status,LocalDungeonState? Next=null):IModuleOutcome
{
    public ImmutableArray<IModuleState> StateChanges=>Next is null?[]:[Next];
}

public static class LocalSirocoDamage
{
    public const uint Lethal=10000;
    public static uint Symbol(uint dungeon)=>dungeon switch
    {
        100000269 or 100000367 or 100000411=>227,100000270 or 100000368=>228,100000271 or 100000369=>229,_=>0
    };
    public static bool Controller(uint dungeon,LocalDungeonMonster monster)=>monster is {Type:3,Dummy:false,BlocksRoom:true}
        &&(dungeon,monster.Code) is (>=100000269 and <=100000271,109011200) or (>=100000367 and <=100000369,109011826) or (100000411,109012005);
    public static bool Removal(uint dungeon,LocalDungeonMonster monster,LocalDungeonDeathCommand report)
        =>Controller(dungeon,monster)&&!report.GmAuthorized&&LocalDungeonCombatRules.BodyMatches(report)
            &&report.CompleteBody.Length==74&&(report.ReportedOwnerKey==ushort.MaxValue||report.ReportedOwnerKey==report.ActorKey);

    // The native controller may report its own removal before the final damage
    // symbol arrives. Neither event alone is permission to award a clear.
    public static CommandEffect Apply(LocalSirocoDamageCommand cmd,CommandContext context,TimeProvider time)
    {
        var snapshot=context.Snapshot;
        var account=snapshot.Get<LocalAccountSnapshot>();
        var run=snapshot.Get<LocalDungeonState>();
        var raid=snapshot.Get<LocalRaidState>();
        if(account is not {Selected.Gameplay.Progression.Hp:>0}||!LocalEntryRules.Owns(account,context.SessionId)
            ||raid is not {ValidSiroco:true,Timer:{Running:true} timer}
            ||snapshot.Get<LocalChannelState>() is not {Kind:LocalChannelKind.Siroco,Ready:true,Position:{Town:83,Area:2}}
            ||run is not {Gate:LocalSirocoRun.Gate,Phase:LocalDungeonPhase.Ready,Room:{} room,Definition:{} map,
                DungeonCleared:false,Death:null}||!run.Current(account)||run.RunId==Guid.Empty
            ||!raid.Available(timer.Elapsed(time)).Contains(map.Id)||room.X!=map.BossX||room.Y!=map.BossY
            ||!run.InitializedRooms.Contains((room.X,room.Y))||!room.Monsters.Any(m=>Controller(map.Id,m))
            ||cmd.Symbol!=Symbol(map.Id)||cmd.Damage is 0 or >Lethal||cmd.Damage<run.SirocoDamage)
            return new("SirocoDamage",new LocalSirocoDamageOutcome("Rejected"));
        return new("SirocoDamage",new LocalSirocoDamageOutcome("Accepted",run with {SirocoDamage=cmd.Damage}));
    }
}
