using System.Collections.Immutable;
using System.Numerics;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed record LocalProperDungeonCommand(int Action=0,int Slot=0):SessionCommand;
public sealed record LocalProperDungeonOutcome(string Status,LocalAccountSnapshot Account,LocalProperDungeonState? State,
    LocalAssetsSnapshot? Assets=null,string? Reason=null):IModuleOutcome
{
    public ImmutableArray<IModuleState> StateChanges=>Assets is null?[]:[Account,Assets];
}

public sealed record LocalProperDungeonState
{
    public int FirstWeek {get;init;}
    public int Week {get;init;}
    public ImmutableArray<int> Clears {get;init;}=[0,0,0,0];
    public int Claimed {get;init;}
    public bool Bonus {get;init;}
    [JsonIgnore] public string Version {get;init;}="";
    [JsonIgnore] public int Slot=>Math.Min(3,Week-FirstWeek);
}

public static class LocalProperDungeonRules
{
    // event/properdungeonmissionevent.evt [mission info] / [bonus info]
    public static readonly ImmutableArray<uint> RewardTemplates=[490023680,490023684,490023686,490023688,490023690];
    public static int Week(DateTimeOffset now)=>LocalFestivalAttendanceRules.Day(now)/7;

    public static LocalProperDungeonState Visit(LocalProperDungeonState state,DateTimeOffset now,int count)
    {
        int week=Week(now);
        if(state.FirstWeek<0||state.FirstWeek>state.Week||week<state.Week||state.Clears.Length!=4||
            state.Clears.Any(n=>n is <0 or >3)||state.Claimed is <0 or >15)
            throw new InvalidDataException("Invalid proper dungeon mission state");
        if(state.FirstWeek==0)
        {
            var schedule=LocalFestivalCalendar.Get(374);
            int start=schedule is {Mode:"scheduled",StartUnix:long unix}?Week(DateTimeOffset.FromUnixTimeSeconds(unix)):week;
            state=state with {FirstWeek=Math.Min(week,start)};
        }
        state=state with {Week=week};
        int slot=state.Slot;
        if(count<=0||state.Bonus||state.Clears[slot]>=3)return state;
        return state with {Clears=state.Clears.SetItem(slot,Math.Min(3,state.Clears[slot]+count))};
    }

    public static (LocalProperDungeonState Next,LocalFestivalPrize Prize) Claim(LocalProperDungeonState state,
        LocalProperDungeonCommand request,byte level)
    {
        if(level>=17&&!state.Bonus)
        {
            int due=0;
            for(int i=0;i<=state.Slot;i++)
                if(state.Clears[i]==3&&(state.Claimed&(1<<i))==0)due|=1<<i;
            if(request.Action==1&&(uint)request.Slot<4&&(due&(1<<request.Slot))!=0)
                return (state with {Claimed=state.Claimed|(1<<request.Slot)},
                    new($"event:374:weekly:{request.Slot}",RewardTemplates[0],1));
            // 37.9.13.0 RVA 0128A350. 先收完所有达标周的奖励，末周领取后按总周数取一档。
            if(request.Action==2&&state.Slot==3&&due==0&&(state.Claimed&8)!=0)
                return (state with {Bonus=true},new("event:374:bonus",RewardTemplates[BitOperations.PopCount((uint)state.Claimed)],1));
        }
        throw new InvalidDataException("Proper dungeon mission reward unavailable");
    }
}

public interface ILocalProperDungeonStore:ILocalAssetsStore
{
    Task<LocalProperDungeonState> ReadProperDungeonAsync(LocalAccountSnapshot account,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareProperDungeonAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot after,LocalProperDungeonState state,CancellationToken token);
}

public sealed class LocalProperDungeonExecutor(ILocalProperDungeonStore store,ILocalItemTemplates items,ICommandExecutor inner,
    Func<DateTimeOffset>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalProperDungeonCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        LocalProperDungeonState? state=null;
        CommandEffect Reject(string reason)=>new("LocalProperDungeon",new LocalProperDungeonOutcome("Invalid",account,state,Reason:reason));
        if(account.Selected is not {} actor||!LocalEntryRules.Owns(account,context.SessionId)
            ||!LocalFestivalCalendar.Active(374)||context.Snapshot.Get<LocalChannelState>()?.Kind is LocalChannelKind.FreeDuel or LocalChannelKind.RankedDuel)
            return Reject("Proper dungeon event unavailable");
        try
        {
            state=await store.ReadProperDungeonAsync(account,token);
            if(request.Action==0)return new("LocalProperDungeon",new LocalProperDungeonOutcome("Unchanged",account,state));
            if(account.Phase!=LocalEntryPhase.TownReady||context.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle}
                ||context.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true)return Reject("Not in town");
            var (next,prize)=LocalProperDungeonRules.Claim(state,request,actor.Level);
            if(items.Get(prize.Item) is not {} template||template.TemplateId!=prize.Item)return Reject("Missing proper dungeon reward");
            var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
            if(assets is null||!assets.Current(account))assets=await store.ReadAssetsAsync(account,token);
            LocalAssetsRules.Validate(assets,account);
            var now=clock?.Invoke()??DateTimeOffset.UtcNow;
            var mailbox=LocalMailboxRules.DeliverAttendance(actor.Id,actor.Gameplay.Mailbox,prize.Key,"最强大作战",
                LocalGiftBoxRules.Grant(template,prize.Count,now),now);
            var character=actor with {Gameplay=actor.Gameplay with {Mailbox=mailbox}};
            var after=LocalAssetsRules.PlanChange(account,assets,[],[],new(),new(prize.Key,request.Action.ToString(),$"{prize.Item}:1"),character);
            var write=await store.PrepareProperDungeonAsync(account,assets,character,after,next,token);
            try
            {
                LocalCommerceExecutor.ValidatePrepared(account,assets,character,after,write.ProposedAccount,write.ProposedAssets);
                return new("LocalProperDungeon",Prepared:new Prepared(write,
                    new("Changed",write.ProposedAccount,next,write.ProposedAssets),Reject("Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject("Account changed");}
        catch(LocalEntryPersistenceException e){return Reject("Persistence:"+e.Phase);}
        catch(InvalidDataException e){return Reject(e.Message);}
    }

    private sealed class Prepared(IPreparedLocalAssetsWrite write,LocalProperDungeonOutcome success,CommandEffect failure):IPreparedCommandEffect
    {
        public CommandEffect Success {get;}=new("LocalProperDungeon",success);
        public CommandEffect? Commit()
        {
            try{write.Commit();return null;}
            catch(LocalEntryPersistenceException){write.Dispose();return failure;}
        }
        public void Dispose()=>write.Dispose();
    }
}
