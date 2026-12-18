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
    public static LocalRaidState Empty {get;}=new(0,null);
}
public sealed record LocalRaidOutcome(string Status,LocalCharacter? Leader=null,uint Key=0,
    LocalRaidState? Next=null,LocalChannelState? Channel=null) : IModuleOutcome
{
    public bool GuideReady {get;init;}
    public LocalRaidOptions? Listing {get;init;}
    public ImmutableArray<IModuleState> StateChanges=>Next is null?[]:[Next,Channel!];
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
        bool ready=guide?.Ready(account,channel,raid)==true;
        if(command.Action==LocalRaidAction.Pulse)
        {
            // Only advance the timer belonging to this selection and the current raid.
            if(!ready||command.Argument!=raid.Key||raid.Guide.Finished&&context.Snapshot.Get<LocalDungeonState>() is not {DungeonCleared:true}||raid.Timer is not {} clock||
                clock.Advance(guide!.Time) is not {} update)return rejected;
            var next=raid with {Timer=update};
            return Result(new(clock.Running?"Pulse":"Opened",character,raid.Key,next,channel));
        }
        var current=await store.ReadLocalEntryAsync(context.SessionId,account.Epoch,token);
        token.ThrowIfCancellationRequested();
        if(current.Phase!=account.Phase||current.Selected?.Id!=character.Id||current.Selected.Revision!=character.Revision)
            throw new LocalEntryLeaseException();
        bool active=raid.Key!=0;
        if(active&&(position.Area!=2||(byte)(raid.Key>>16)!=command.Channel||(byte)(raid.Key>>24)!=command.Group))return rejected;
        switch(command.Action)
        {
            case LocalRaidAction.Create when command.Options is {} options&&Supported(command.Channel,options):
                if(active)return raid.Timer is null&&raid.Options==options&&(command.OperatorTarget is null||ready)?Result(new("Replayed",character,raid.Key,Channel:channel)):rejected;
                if(command.AllocateNumber?.Invoke() is not ushort number||number is 0 or ushort.MaxValue)return rejected;
                uint key=number|((uint)command.Channel<<16)|((uint)command.Group<<24);
                var waiting=new LocalTownPoint(position.Town,2,560,channel.Kind==LocalChannelKind.Siroco?(ushort)243:(ushort)376,0);
                var team=new LocalRaidState(key,options);
                var lobby=channel with {Position=waiting,LastTransition=null};
                if(command.OperatorTarget is not null&&guide?.Ready(account,lobby,team)!=true)return rejected;
                return Result(new("Created",character,key,team,lobby));
            case LocalRaidAction.Inspect when active&&command.Argument==raid.Key:
                return Result(new("Inspected",character,raid.Key));
            case LocalRaidAction.Search:
                return Result(new LocalRaidOutcome("Searched",character,raid.Key)
                    {Listing=active&&raid.Timer is null?raid.Options:null});
            case LocalRaidAction.Query when command.Argument<=1:
                return Result(new LocalRaidOutcome("Queried",active?character:null,raid.Key){GuideReady=ready});
            case LocalRaidAction.Leave when active&&command.Argument==character.Id:
                return Result(new("Left",character,raid.Key,LocalRaidState.Empty,channel with {Position=Spawn(channel.Kind),LastTransition=null}));
            case LocalRaidAction.Start when active:
                if(!ready||raid.Timer!=null)return Result(new("AdmissionUnavailable"));
                return Result(new("Starting",character,raid.Key,raid with {Timer=LocalRaidTimer.Begin(guide!.Time)},channel));
            default:return rejected;
        }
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
