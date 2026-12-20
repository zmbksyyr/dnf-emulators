using System.Collections.Immutable;

namespace Serve100.Game;

public enum LocalRaidAction { Create, Inspect, Query, Leave, Start, Pulse, Search }
public sealed record LocalRaidOptions(byte Raid,string Title,byte Option0,byte Option1,byte Option2,ushort Filter);
public sealed record LocalRaidCommand(LocalRaidAction Action,byte Group,byte Channel,uint Argument=0,
    LocalRaidOptions? Options=null,Func<ushort>? AllocateNumber=null,LocalGmSelection? OperatorTarget=null) : SessionCommand;
public sealed record LocalRaidState(uint Key,LocalRaidOptions? Options) : IModuleState
{
    public LocalRaidTimer? Timer {get;init;}
    public LocalOzmaRun Guide {get;init;}=new();
    public LocalSirocoRun? Siroco {get;init;}
    public bool ValidSiroco=>Options is {Raid:6,Option1:0,Option2:0,Filter:7}&&Siroco is not null
        &&(Key>>16,Options.Option0,Siroco.Single) is (67,0,false) or (68,1,true);
    public int Gate=>ValidSiroco?LocalSirocoRun.Gate:LocalOzmaGuide.Gate;
    public int Limit=>Siroco is null?Guide.Limit:LocalSirocoRun.PhaseSeconds;
    public bool Finished=>Siroco?.Finished??Guide.Finished;
    public Guid LastRun=>Siroco?.LastRun??Guide.LastRun;
    public IEnumerable<uint> Available(int elapsed)=>Siroco?.Available(elapsed)??Guide.Available(elapsed);
    public bool ValidOzma=>Siroco is null&&Options is {Raid:7,Option1:0,Option2:0,Filter:7}
        &&(Key>>16,Options.Option0,Guide.Normal) is (76,0,true) or (78,1,false);
    public static LocalRaidState Empty {get;}=new(0,null);
}
public sealed record LocalRaidOutcome(string Status,LocalCharacter? Leader=null,uint Key=0,
    LocalRaidState? Next=null,LocalChannelState? Channel=null) : IModuleOutcome
{
    public bool GuideReady {get;init;}
    public uint TicketCount {get;init;}
    public LocalAccountSnapshot? Account {get;init;}
    public LocalAssetsSnapshot? Assets {get;init;}
    public LocalRaidOptions? Listing {get;init;}
    public ImmutableArray<IModuleState> StateChanges=>Next is null?[]:
        Account is not null&&Assets is not null?[Next,Channel!,Account,Assets]:[Next,Channel!];
}

// 攻坚准备区只随本次选角存在，不能覆盖角色的城镇返回点。
public static class LocalRaid
{
    // Mirror the native selector without completing a quest or changing any reward prerequisites.
    public static ImmutableDictionary<ushort,byte> EntryFlags(LocalCharacter character)
    {
        var quests=character.Gameplay.Quests;
        var flags=quests.Cleared;
        if(character.Level>=100)
        {
            if(!quests.Active.ContainsKey(12312)&&!flags.ContainsKey(12312))flags=flags.Add(12312,1);
            if(!quests.Active.ContainsKey(12422)&&!flags.ContainsKey(12422))flags=flags.Add(12422,1);
        }
        return flags;
    }
    public static bool IsGate(int gate)=>gate is LocalSirocoRun.Gate or LocalOzmaGuide.Gate;
    public static string ClearKey(LocalDungeonState run)=>run.Gate==LocalSirocoRun.Gate
        ?LocalSirocoRun.Key(run.RunId):LocalOzmaRun.Key(run.RunId);
    public static bool IsLobby(LocalChannelKind kind)=>kind is LocalChannelKind.Siroco or LocalChannelKind.Ozma;
    public static bool Eligible(LocalChannelKind kind,LocalCharacter character)=>IsLobby(kind)
        &&character.Id is >0 and <ushort.MaxValue&&character.Level>=100&&!LocalTutorialRules.Pending(character);
    public static LocalTownPoint Spawn(LocalChannelKind kind)=>new(Town(kind),0,439,262,0);
    private static ushort Town(LocalChannelKind kind)=>kind switch
    {
        LocalChannelKind.Siroco=>83,LocalChannelKind.Ozma=>98,_=>throw new ArgumentOutOfRangeException(nameof(kind))
    };
    private static bool Supported(byte channel,LocalRaidOptions options)=>options is
        {Filter:7,Option1:0,Title.Length:>0 and <=255}&&!string.IsNullOrWhiteSpace(options.Title)
        &&!options.Title.Any(char.IsControl)&&(channel,options.Raid,options.Option0,options.Option2) is
            (67,6,0,0) or (68,6,1,0 or 3) or (76,7,0,0) or (78,7,1,0 or 3);

    public static async ValueTask<CommandEffect> ExecuteAsync(ILocalEntryStore store,LocalRaidCommand command,
        CommandContext context,CancellationToken token,LocalOzmaGuide? guide=null)
    {
        static CommandEffect Result(LocalRaidOutcome result)=>new("LocalRaid",result);
        var rejected=Result(new("Rejected"));
        var account=context.Snapshot.Get<LocalAccountSnapshot>();
        var channel=context.Snapshot.Get<LocalChannelState>();
        if(account is not {Phase:LocalEntryPhase.TownReady,Selected:{} character}
            ||!LocalEntryRules.Owns(account,context.SessionId)
            ||channel is not {Ready:true,Position:{} position}||!Eligible(channel.Kind,character)
            ||position.Town!=Town(channel.Kind)||position.Area>2
            ||(channel.Kind,command.Channel) is not ((LocalChannelKind.Siroco,67 or 68) or (LocalChannelKind.Ozma,76 or 78))
            ||command.Action!=LocalRaidAction.Pulse&&context.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle}
            ||context.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true)return rejected;
        var raid=context.Snapshot.Get<LocalRaidState>()??LocalRaidState.Empty;
        if(command.OperatorTarget is {} target&&(command.Channel!=78||!target.Matches(context.SessionId,context.Snapshot)
            ||command.Action is not (LocalRaidAction.Create or LocalRaidAction.Start)
            ||command.Action==LocalRaidAction.Start&&(command.Argument==0||command.Argument!=raid.Key)))return rejected;
        bool normal=guide?.NormalReady(account,channel,raid)==true;
        bool siroco=guide?.SirocoReady(account,channel,raid)==true;
        bool free=siroco&&guide!.FreeSiroco(account,raid);
        bool ready=normal||siroco||guide?.Ready(account,channel,raid)==true;
        if(command.Action==LocalRaidAction.Pulse)
        {
            // Only advance the timer belonging to this selection and the current raid.
            if(!ready||command.Argument!=raid.Key||raid.Finished&&context.Snapshot.Get<LocalDungeonState>() is not {DungeonCleared:true}||raid.Timer is not {} clock||
                clock.Advance(guide!.Time) is not {} update)return rejected;
            if(update.Reported>=raid.Limit&&!raid.Finished)
            {
                if(context.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle})
                    return Result(new("ReturnExpired",character,raid.Key,raid,channel));
                return Result(new("Expired",character,raid.Key,LocalRaidState.Empty,
                    channel with {Position=Spawn(channel.Kind),LastTransition=null}));
            }
            var next=raid with {Timer=update};
            return Result(new(clock.Running?"Pulse":"Opened",character,raid.Key,next,channel));
        }
        var current=await store.ReadLocalEntryAsync(context.SessionId,account.Epoch,token);
        token.ThrowIfCancellationRequested();
        if(current.Phase!=account.Phase||current.Selected?.Id!=character.Id||current.Selected.Revision!=character.Revision)
            throw new LocalEntryLeaseException();
        bool active=raid.Key!=0;
        if(active&&(position.Area!=2||(byte)(raid.Key>>16)!=command.Channel||(byte)(raid.Key>>24)!=command.Group))return rejected;
        LocalAssetsSnapshot? assets=null;
        LocalItemAsset[] tickets=[];
        if((normal||siroco)&&command.Action is LocalRaidAction.Query or LocalRaidAction.Start)
        {
            if(store is not ILocalAssetsStore inventory)return rejected;
            assets=await inventory.ReadAssetsAsync(account,token);
            var now=guide!.Time.GetUtcNow();
            tickets=Tickets(raid,assets,now);
            ready=tickets.Length>0||free&&!assets.Receipts.ContainsKey(LocalSirocoRun.WeeklyKey(now,2));
        }
        switch(command.Action)
        {
            case LocalRaidAction.Create when command.Options is {} options&&Supported(command.Channel,options):
                if(active)return raid.Timer is null&&raid.Options==options&&(command.OperatorTarget is null||ready)?Result(new("Replayed",character,raid.Key,Channel:channel)):rejected;
                if(command.AllocateNumber?.Invoke() is not ushort number||number is 0 or ushort.MaxValue)return rejected;
                uint key=number|((uint)command.Channel<<16)|((uint)command.Group<<24);
                var waiting=new LocalTownPoint(position.Town,2,560,channel.Kind==LocalChannelKind.Siroco?(ushort)243:(ushort)376,0);
                var team=new LocalRaidState(key,options){Guide=new(){Normal=command.Channel==76},
                    Siroco=options.Raid==6?new(command.Channel==68):null};
                var lobby=channel with {Position=waiting,LastTransition=null};
                if(command.OperatorTarget is not null&&guide?.Ready(account,lobby,team)!=true)return rejected;
                if(guide is not null&&(guide.NormalReady(account,lobby,team)||guide.SirocoReady(account,lobby,team)))
                {
                    if(store is not ILocalAssetsStore inventory)return rejected;
                    var bag=await inventory.ReadAssetsAsync(account,token);
                    var now=guide.Time.GetUtcNow();
                    if(guide.FreeSiroco(account,team)?bag.Receipts.ContainsKey(LocalSirocoRun.WeeklyKey(now,2)):
                        Tickets(team,bag,now).Length==0)return rejected;
                }
                return Result(new("Created",character,key,team,lobby));
            case LocalRaidAction.Inspect when active&&command.Argument==raid.Key:
                return Result(new("Inspected",character,raid.Key));
            case LocalRaidAction.Search:
                return Result(new LocalRaidOutcome("Searched",character,raid.Key)
                    {Listing=active&&raid.Timer is null?raid.Options:null});
            case LocalRaidAction.Query when command.Argument<=1:
                return Result(new LocalRaidOutcome("Queried",active?character:null,raid.Key){GuideReady=ready,
                    TicketCount=normal||siroco&&!free?(uint)Math.Min(32767L,tickets.Sum(t=>(long)t.Count)):ready?1u:0u});
            case LocalRaidAction.Leave when active&&command.Argument==character.Id:
                return Result(new("Left",character,raid.Key,LocalRaidState.Empty,channel with {Position=Spawn(channel.Kind),LastTransition=null}));
            case LocalRaidAction.Start when active:
                if(!ready||raid.Timer!=null)return Result(new("AdmissionUnavailable"));
                var starting=raid with {Timer=LocalRaidTimer.Begin(guide!.Time)};
                if(!normal&&(!siroco||free))return Result(new("Starting",character,raid.Key,starting,channel));
                // One ticket per start. A failed phase does not record a weekly
                // clear, and resubmitting C658 cannot debit an active timer.
                var ticket=tickets[0];
                var paid=LocalAssetsRules.Consume(account,assets!,[new(ticket.InstanceId,1,ticket)]);
                var write=await ((ILocalAssetsStore)store).PrepareGameplayChangeAsync(account,assets!,character,paid,token);
                try
                {
                    LocalPreparedGameplayProof.Validate(write,account,assets!,character,paid);
                    return new("LocalRaid",Prepared:new PreparedStart(write,starting,channel));
                }
                catch{write.Dispose();throw;}
            default:return rejected;
        }
    }

    private static LocalItemAsset[] Tickets(LocalRaidState raid,LocalAssetsSnapshot assets,DateTimeOffset now)
        =>assets.Receipts.ContainsKey(raid.ValidSiroco?LocalSirocoRun.WeeklyKey(now,2):LocalOzmaRun.WeeklyKey(now,2))?[]:LocalItemRules.All(assets)
            .Where(row=>row is {Location:0,Count:>0,Attributes.Locked:false}
                &&row.Template.TemplateId==(raid.Siroco?.Ticket??LocalOzmaGuide.Ticket)
                &&(row.Attributes.ExpiresAt is null||row.Attributes.ExpiresAt>now.ToUnixTimeSeconds()))
            .OrderBy(row=>row.Slot).ToArray();

    private sealed class PreparedStart(IPreparedLocalAssetsWrite write,LocalRaidState team,LocalChannelState channel):IPreparedCommandEffect
    {
        public CommandEffect Success {get;}=new("LocalRaid",new LocalRaidOutcome("Starting",write.ProposedAccount.Selected,team.Key,team,channel)
            {Account=write.ProposedAccount,Assets=write.ProposedAssets});
        public CommandEffect? Commit()
        {
            try{write.Commit();return null;}
            catch(LocalEntryPersistenceException){return new("LocalRaid",new LocalRaidOutcome("AdmissionUnavailable"));}
        }
        public void Dispose()=>write.Dispose();
    }

    public static CommandEffect Move(LocalAccountSnapshot account,LocalChannelState channel,ushort x,ushort y)
    {
        if(!channel.Ready||account.Phase!=LocalEntryPhase.TownReady||channel.Position is not {} origin
            ||origin.Town!=Town(channel.Kind)||origin.Area>2||x>short.MaxValue||y>short.MaxValue)
            return new("LocalEntry",new LocalEntryOutcome(LocalEntryStatus.InvalidPhase,account));
        return new("LocalEntry",new LocalEntryOutcome(LocalEntryStatus.RaidMovementObserved,account)
            {Channel=channel with {Position=origin with {X=x,Y=y}}});
    }

    public static CommandEffect ChangeArea(LocalAccountSnapshot account,LocalChannelState channel,LocalTownChangeCommand change,bool active)
    {
        if(!channel.Ready||account.Phase!=LocalEntryPhase.TownReady||channel.Position is not {} origin
            ||change.Town!=Town(channel.Kind)||origin.Town!=change.Town||change.PreviousTown!=origin.Town
            ||change.PreviousArea!=origin.Area||active||origin.Area>2||change.Area>2
            ||Math.Abs(origin.Area-change.Area)!=1||change.TransitionKind!=0||change.TargetNpcId!=0)
            return new("LocalEntry",new LocalEntryOutcome(LocalEntryStatus.InvalidPhase,account));
        var target=new LocalTownPoint(origin.Town,change.Area,change.X,change.Y,change.Direction);
        return new("LocalEntry",new LocalEntryOutcome(LocalEntryStatus.RaidAreaChanged,account)
            {Channel=channel with {Position=target,LastTransition=null}});
    }
}
