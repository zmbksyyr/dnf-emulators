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
            ||raid is not {ValidSiroco:true,Siroco:{} siroco,Timer:{Running:true} timer}
            ||snapshot.Get<LocalChannelState>() is not {Kind:LocalChannelKind.Siroco,Ready:true,Position:{Town:83,Area:2}}
            ||run is not {Gate:LocalSirocoRun.Gate,Phase:LocalDungeonPhase.Ready,Room:{} room,Definition:{} map,
                DungeonCleared:false,Death:null}||!run.Current(account)||run.RunId==Guid.Empty
            ||!raid.Available(timer.Elapsed(time)).Contains(map.Id)||room.X!=map.BossX||room.Y!=map.BossY
            ||!run.InitializedRooms.Contains((room.X,room.Y)))
            return new("SirocoDamage",new LocalSirocoDamageOutcome("Rejected"));
        // 203～206 固定对应门将，和灵魂顺位无关。只解除脚本等待，真实死亡仍由 C39 记账。
        if(cmd.Symbol is >=203 and <=206&&cmd.Damage==1&&map.Id==siroco.FirstGate+cmd.Symbol-203
            &&room.Monsters.Any(m=>m is {Type:3,Dummy:false,BlocksRoom:true})&&!LocalSirocoRun.DeadBoss(run,room))
        {
            if(!siroco.SoloGate(map.Id))return new("SirocoDamage",new LocalSirocoDamageOutcome("Guardian"));
            if(LocalSirocoRun.GateExpired(run,time))return new("SirocoDamage",new LocalSirocoDamageOutcome("Rejected"));
            return new("SirocoDamage",new LocalSirocoDamageOutcome("Guardian",run with {SirocoGuardianRun=run.RunId}));
        }
        if(cmd.Symbol!=Symbol(map.Id)||cmd.Damage is 0 or >Lethal||!room.Monsters.Any(m=>Controller(map.Id,m)))
            return new("SirocoDamage",new LocalSirocoDamageOutcome("Rejected"));
        return new("SirocoDamage",new LocalSirocoDamageOutcome("Accepted",run with {SirocoDamage=Math.Max(run.SirocoDamage,cmd.Damage)}));
    }
}
