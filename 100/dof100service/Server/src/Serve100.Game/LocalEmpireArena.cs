using System.Collections.Immutable;

namespace Serve100.Game;

public static class LocalEmpireArenaRules
{
    // 帝国竞技场的 C15 直接给副本号，48/0 没有普通 worldmap 门。
    public const int Gate=65533;
    public const int Fee=150000;
    public static bool Supported(uint id)=>id is 320 or 336;
    public static bool Allowed(LocalCharacter c)=>c.Level>=90;
    public static int Day(DateTimeOffset now)=>DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6).Date).DayNumber;
    public static uint Target(uint map)=>map switch
    {
        44902=>63843,44903=>107002855,44904=>107002070,44905=>71027,44906=>71026,44907=>107002858,44908=>107001251,
        44912=>63847,44913=>107002862,44914=>107001255,44915=>71029,44916=>71028,44917=>107002863,44918=>107001253,_=>0
    };
    public static bool Defeated(LocalDungeonState run)
    {
        if(run is not {Gate:Gate,Phase:LocalDungeonPhase.Ready,Room:{X:>0} room,Definition:{} dungeon}
            ||!Supported(dungeon.Id))return false;
        var first=LocalDungeonNavigation.ActorBase(run);
        return room.Monsters.Where((m,i)=>m.Code==Target(room.MapId)&&run.DeadActors.Contains(checked((ushort)(first+i)))).Any();
    }
}

public sealed record LocalEmpireBest(long Week,uint Milliseconds,byte Job,byte PartnerJob,byte Grow,byte PartnerGrow);
public sealed record LocalEmpireTicket(int Day,byte Mode,byte PaidStages,byte Draw)
{
    public LocalEmpireBest? Best {get;init;}
    public LocalEmpireBest? CurrentBest(DateTimeOffset now)=>Best?.Week==LocalOculusEntryRules.Periods(now).Week?Best:null;
    public LocalEmpireTicket Record(LocalCharacter captain,LocalCharacter partner,uint elapsed,DateTimeOffset now)
    {
        // etc/tagtournament/tagtournament.etc [tag tournament hard mode min clear time]
        if(Mode!=2||PaidStages!=7||Day!=LocalEmpireArenaRules.Day(now)||elapsed<30000||captain.Id==partner.Id
            ||captain.Job>=16||partner.Job>=16||CurrentBest(now) is {} best&&best.Milliseconds<=elapsed)return this;
        return this with {Best=new(LocalOculusEntryRules.Periods(now).Week,elapsed,captain.Job,partner.Job,
            captain.Gameplay.Progression.GrowType,partner.Gameplay.Progression.GrowType)};
    }
    public uint Dungeon=>Mode==1?320u:336u;
    public (uint A,uint B) Reward(byte stage)
    {
        // 普通四轮的随机数量在购票时锁定。困难表为累计奖励，逐轮只补差额。
        if(Mode==1&&stage is >=1 and <=5)return stage==5?(5u,3u):((uint)(2+((Draw>>(stage-1))&1)),3u);
        if(Mode!=2||stage is <1 or >7)throw new InvalidDataException("Invalid empire reward stage");
        ReadOnlySpan<uint> a=[0,3,6,9,13,17,21,27],b=[0,3,6,10,14,19,24,30];
        return (a[stage]-a[stage-1],b[stage]-b[stage-1]);
    }
}

public sealed record LocalEmpireTeam(ushort Captain,ushort Partner,byte Realm,Guid Fight=default,byte Role=0,long NextTag=0,byte Defeated=0):IModuleState
{
    public LocalCharacter? Resolve(LocalAccountSnapshot account)=>account.Selected is {} c&&c.Id==Captain&&c.Id!=Partner
        &&LocalEmpireArenaRules.Allowed(c)?account.Characters.FirstOrDefault(p=>p.Id==Partner&&LocalEmpireArenaRules.Allowed(p)):null;
}
public interface ILocalEmpireStore
{
    Task<LocalEmpireTicket?> ReadEmpireAsync(LocalAccountSnapshot owner,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> SaveEmpireAsync(LocalAccountSnapshot owner,LocalAssetsSnapshot before,
        LocalAssetsSnapshot next,LocalEmpireTicket? old,LocalEmpireTicket ticket,CancellationToken token);
}
public enum LocalEmpireAction { View,Pair,Purchase,Tag,Down,Reward }
public sealed record LocalEmpireCommand(LocalEmpireAction Action,byte Value=0,byte Second=0,byte Realm=0):SessionCommand;
public sealed record LocalEmpireOutcome(bool Accepted,LocalEmpireTicket? Ticket=null,LocalEmpireTeam? Team=null,
    LocalAccountSnapshot? Account=null,LocalAssetsSnapshot? Assets=null):IModuleOutcome
{
    public LocalEmpireBest? Best {get;init;}
    public bool ScoreOnly {get;init;}
    public string Status=>Accepted?"Accepted":"Rejected";
    public ImmutableArray<IModuleState> StateChanges=>Team is not null?[Team]:Assets is not null?[Account!,Assets]:[];
}

public sealed class LocalEmpireArenaExecutor(ILocalAssetsStore assets,ICommandExecutor inner,ILocalItemTemplates templates):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        var state=context.Snapshot;
        var run=state.Get<LocalDungeonState>()??LocalDungeonState.Empty;
        bool enter=command is LocalDungeonEnterCommand {Dungeon:320 or 336};
        bool select=command is LocalDungeonSelectCommand {Target:320 or 336};
        if(command is not LocalEmpireCommand&&!enter&&!select)
        {
            if(command is LocalDungeonMoveCommand move&&run.Gate==LocalEmpireArenaRules.Gate&&run.Room is {} here
                &&(state.Get<LocalEmpireTeam>() is {Defeated:3} dead&&dead.Fight==run.RunId
                    ||move.Y!=0||move.X!=here.X+1||here.X>0&&!LocalEmpireArenaRules.Defeated(run)))
                return new("LocalDungeon",new LocalDungeonOutcome(LocalDungeonStatus.Rejected,state.Get<LocalAccountSnapshot>()!,run));
            return await inner.ExecuteAsync(command,context,token);
        }
        var account=state.Get<LocalAccountSnapshot>();
        var team=state.Get<LocalEmpireTeam>();
        CommandEffect No()=>select||enter?new("LocalDungeon",new LocalDungeonOutcome(LocalDungeonStatus.Rejected,account!,run))
            :new("LocalEmpire",new LocalEmpireOutcome(false));
        if(account is not {Phase:LocalEntryPhase.TownReady,Selected:{Town:48,Area:0,Level:>=90} actor}
            ||!LocalEntryRules.Owns(account,context.SessionId)||assets is not ILocalEmpireStore store)return No();
        if(command is LocalEmpireCommand {Action:LocalEmpireAction.Pair} pair)
        {
            if(run.Phase!=LocalDungeonPhase.Idle||pair.Value==pair.Second
                ||pair.Value>=account.Characters.Length||pair.Second>=account.Characters.Length)return No();
            var captain=account.Characters[pair.Value];var partner=account.Characters[pair.Second];
            if(captain.Id==partner.Id||!LocalEmpireArenaRules.Allowed(captain)||!LocalEmpireArenaRules.Allowed(partner))return No();
            return new("LocalEmpire",new LocalEmpireOutcome(true,Team:new(captain.Id,partner.Id,pair.Realm)));
        }
        var instant=DateTimeOffset.UtcNow;
        int day=LocalEmpireArenaRules.Day(instant);
        var old=await store.ReadEmpireAsync(account,token);
        var today=old?.Day==day?old:null;
        if(command is LocalEmpireCommand {Action:LocalEmpireAction.View})
            return new("LocalEmpire",new LocalEmpireOutcome(true,today){Best=old?.CurrentBest(instant)});
        if(team is null||team.Resolve(account) is not {} teammate)return No();
        if(enter||select)
        {
            uint id=command is LocalDungeonSelectCommand s?s.Target:((LocalDungeonEnterCommand)command).Dungeon;
            if(today?.Dungeon!=id||command is LocalDungeonEnterCommand {Difficulty:>0} or LocalDungeonEnterCommand {PartySize:>1})return No();
            return await inner.ExecuteAsync(command,context,token);
        }
        var request=(LocalEmpireCommand)command;
        if(request.Action is LocalEmpireAction.Tag or LocalEmpireAction.Down)
        {
            long now=Environment.TickCount64;
            bool same=team.Fight==run.RunId;
            byte defeated=same?team.Defeated:(byte)0;
            bool down=request.Action==LocalEmpireAction.Down;
            if(!run.Current(account)||run is not {Gate:LocalEmpireArenaRules.Gate,Phase:LocalDungeonPhase.Ready,DungeonCleared:false}
                ||request.Value>1||down!=(request.Value==(same?team.Role:0))||(defeated&(1<<request.Value))!=0
                ||!down&&same&&now<team.NextTag)return No();
            if(down)defeated|=(byte)(1<<request.Value);
            return new("LocalEmpire",new LocalEmpireOutcome(true,Team:team with {Fight=run.RunId,Defeated=defeated,
                Role=down?(byte)(1-request.Value):request.Value,NextTag=now+5000}));
        }
        var before=await assets.ReadAssetsAsync(account,token);
        LocalAssetsSnapshot after;
        LocalEmpireTicket next;
        try
        {
            if(request.Action==LocalEmpireAction.Purchase)
            {
                if(run.Phase!=LocalDungeonPhase.Idle||request.Value is not (1 or 2))return No();
                if(today is not null)return request.Value==today.Mode?new("LocalEmpire",new LocalEmpireOutcome(true,today,null,account,before)):No();
                if(before.Gold<LocalEmpireArenaRules.Fee)return No();
                next=new(day,request.Value,0,(byte)Random.Shared.Next(16)){Best=old?.CurrentBest(instant)};
                after=LocalAssetMutations.PlanChange(account,before,[],[],new(-LocalEmpireArenaRules.Fee));
            }
            else
            {
                if(request.Action!=LocalEmpireAction.Reward||!run.Current(account)||!LocalEmpireArenaRules.Defeated(run)
                    ||today is null||today.Dungeon!=run.Definition!.Id)return No();
                if(today is {Mode:2,PaidStages:7}&&run is {DungeonCleared:true,TitleGmKill:false,Room.X:7})
                {
                    var improved=today.Record(actor,teammate,run.ClearElapsedMilliseconds,instant);
                    if(improved==today)return No();
                    var score=await store.SaveEmpireAsync(account,before,before,today,improved,token);
                    return new("LocalEmpire",Prepared:new Prepared(score,improved,true));
                }
                if(run.Room!.X!=today.PaidStages+1)return No();
                var stage=run.Room.X;
                var (a,b)=today.Reward(stage);
                if(templates.Get(10304532) is not {} first||templates.Get(10304533) is not {} second)return No();
                after=LocalAssetMutations.PlanGrant(account,before,new(first,a,new(0,0)),new(second,b,new(0,0)));
                next=today with {PaidStages=stage};
                if(run.DungeonCleared&&!run.TitleGmKill)
                    next=next.Record(actor,teammate,run.ClearElapsedMilliseconds,instant);
            }
            var write=await store.SaveEmpireAsync(account,before,after,old,next,token);
            return new("LocalEmpire",Prepared:new Prepared(write,next));
        }
        catch(InvalidDataException){return No();}
        catch(LocalEntryPersistenceException){return No();}
    }
    private sealed class Prepared(IPreparedLocalAssetsWrite write,LocalEmpireTicket ticket,bool scoreOnly=false):IPreparedCommandEffect
    {
        public CommandEffect Success {get;}=new("LocalEmpire",new LocalEmpireOutcome(true,ticket,null,write.ProposedAccount,write.ProposedAssets){ScoreOnly=scoreOnly});
        public CommandEffect? Commit()
        {
            try{write.Commit();return null;}
            catch(LocalEntryPersistenceException){return new("LocalEmpire",new LocalEmpireOutcome(false));}
        }
        public void Dispose()=>write.Dispose();
    }
}
