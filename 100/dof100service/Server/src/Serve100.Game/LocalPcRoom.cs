using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;

namespace Serve100.Game;

public static class LocalPcRoomRules
{
    private sealed record Settings(int PcRoomTier=0,int PcRoomFatigueBonus=0);
    private static volatile Settings settings=new();
    private static readonly List<(long At,bool Enabled)> Changes=[];
    public static void Load(string? json,DateTimeOffset? changedAt=null)
    {
        var next=json==null?new Settings():JsonSerializer.Deserialize<Settings>(json)??new();
        lock(Changes)
        {
            if((Tier>0)!=(next.PcRoomTier>0))
            {
                long at=(changedAt??DateTimeOffset.UtcNow).ToUnixTimeSeconds();
                Changes.RemoveAll(row=>row.At<at-86400||row.At>at);
                // 同一秒连续关、开后原状态不变，不应倒置此前的整段在线时间。
                if(Changes.Count>0&&Changes[^1].At==at)Changes.RemoveAt(Changes.Count-1);
                else Changes.Add((at,next.PcRoomTier>0));
            }
            settings=next;
        }
    }
    // 上下线仍以单调时钟计时。GM 在同一次在线期间关闭或开启时，只计算有资格的时间段。
    public static long EligibleSeconds(long elapsed,DateTimeOffset now)
    {
        long end=now.ToUnixTimeSeconds();
        long start=end-Math.Min(elapsed,(long)now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6).TimeOfDay.TotalSeconds);
        long seconds=0;
        lock(Changes)
        {
            bool active=Tier>0;
            for(int i=Changes.Count-1;i>=0;i--)
            {
                var change=Changes[i];
                if(change.At>end)continue;
                if(change.At<=start)break;
                if(active)seconds+=end-change.At;
                end=change.At;
                active=!change.Enabled;
            }
            return seconds+(active?end-start:0);
        }
    }
    public static int Tier=>settings.PcRoomTier;
    public static int FatigueBonus=>Tier==0?0:settings.PcRoomFatigueBonus;
    public static int ExpPercent=>Tier switch {1 or 2=>20,3=>10,_=>0};
    public static string Day(DateTimeOffset now)=>now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
    public static int ReachedStages(long seconds)=>(int)Math.Clamp(seconds/1800,0,4);
    // string/ui.chn.str chn_PcRoom_BenefitReward_01。QQ 网吧独立六档，和 EV228 不共用领取位。
    public static readonly ImmutableArray<int> QqSeconds=[900,1200,2100,3000,3600,7200];
    public static int ReachedQqStages(long seconds)=>QqSeconds.Count(t=>seconds>=t);
    // etc/pcroomtimepoint.etc, etc/chn_qqpcroompremium.etc
    public static readonly ImmutableArray<uint> Daily=[490014341,490014343,490014344,490014345];
    public static readonly ImmutableArray<uint> Period=[490014347,490014353,490014173,490014356];
    public static readonly ImmutableArray<uint> RewardTemplates=[..Daily,..Period,490007905,490007906,490018656];
}

public sealed record LocalPcRoomState(string Day,int Tier,long Seconds,int DailyMask,int PeriodMask,int Progress,
    bool Login,bool Rental,string Version)
{
    public bool Grade=>Tier is 1 or 2;
    public int Reached=>LocalPcRoomRules.ReachedStages(Seconds);
    public int QqClaimedMask {get;init;}
    public long? Through {get;init;}
    public uint Item(ushort opcode)=>opcode switch
    {
        1542 when Grade&&!Login=>Tier==1?490007905u:490007906u,
        1629 when Tier==1&&!Rental=>490018656u,
        _=>0
    };
}

public sealed record LocalPcRoomCommand(ushort Opcode=0):SessionCommand;
public sealed record LocalPcRoomOutcome(string Status,LocalPcRoomState? Room,LocalAccountSnapshot Account,
    LocalAssetsSnapshot? Assets=null,string? Reason=null):IModuleOutcome
{
    public ImmutableArray<IModuleState> StateChanges=>Assets is {} assets?[Account,assets]:[];
}
public interface ILocalPcRoomStore:ILocalAssetsStore
{
    Task<LocalPcRoomState> ReadPcRoomAsync(LocalAccountSnapshot account,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PreparePcRoomAsync(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalCharacter actor,
        LocalAssetsSnapshot after,LocalPcRoomState original,LocalPcRoomState next,CancellationToken token);
}

public sealed class LocalPcRoomExecutor(ILocalPcRoomStore store,ILocalItemTemplates items,ICommandExecutor inner,
    Func<DateTimeOffset>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalPcRoomCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        LocalPcRoomState? room=null;
        CommandEffect Invalid(string reason)=>new("LocalPcRoom",new LocalPcRoomOutcome("Rejected",room,account,Reason:reason));
        if(account.Selected is not {} actor||!LocalEntryRules.Owns(account,context.SessionId)
            ||context.Snapshot.Get<LocalChannelState>()?.Kind is LocalChannelKind.FreeDuel or LocalChannelKind.RankedDuel)
            return Invalid("No current town character");
        try
        {
            room=await store.ReadPcRoomAsync(account,token);
            // 37.9.13.0 在选角后、第一次 C120 前自动发 C624 00 FF。只查状态，不能在加载中扣掉领取资格。
            if(request.Opcode==0||request.Opcode==624&&account.Phase is LocalEntryPhase.Selected or LocalEntryPhase.TownLoading)
                return new("LocalPcRoom",new LocalPcRoomOutcome("Current",room,account));
            if(account.Phase!=LocalEntryPhase.TownReady||context.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle})
                return Invalid("PC room rewards require a ready town");
            var now=clock?.Invoke()??DateTimeOffset.UtcNow;
            var next=room;
            var prizes=new List<(uint Item,uint Count)>();
            if(request.Opcode==624)
            {
                if(room.Tier==0||!LocalFestivalCalendar.Active(228,now.ToUnixTimeSeconds()))return Invalid("PC room time points are closed");
                for(int i=0;i<room.Reached;i++)
                {
                    if((next.DailyMask&(1<<i))!=0)continue;
                    prizes.Add((LocalPcRoomRules.Daily[i],1));
                    next=next with {DailyMask=next.DailyMask|(1<<i),Progress=Math.Min(20,next.Progress+1)};
                }
                for(int i=0;i<4;i++)
                {
                    if(next.Progress<(i+1)*5||(next.PeriodMask&(1<<i))!=0)continue;
                    prizes.Add((LocalPcRoomRules.Period[i],i==0?2u:1u));
                    next=next with {PeriodMask=next.PeriodMask|(1<<i)};
                }
                if(prizes.Count==0)return new("LocalPcRoom",new LocalPcRoomOutcome("Current",room,account));
            }
            else
            {
                uint id=room.Item(request.Opcode);
                if(id==0)return Invalid("PC room reward is unavailable");
                prizes.Add((id,1));
                next=request.Opcode==1542?next with {Login=true}:next with {Rental=true};
            }
            var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
            if(assets is null||!assets.Current(account))assets=await store.ReadAssetsAsync(account,token);
            LocalAssetsRules.Validate(assets,account);
            var mailbox=actor.Gameplay.Mailbox;
            var grants=ImmutableArray.CreateBuilder<LocalAssetGrant>();
            string key=$"pcroom:{request.Opcode}:{room.Day}:{room.Version}";
            foreach(var (item,count) in prizes)
            {
                if(items.Get(item) is not {Kind:LocalItemKind.Stackable} template||template.TemplateId!=item)
                    return Invalid("Missing PC room reward "+item);
                var grant=LocalGiftBoxRules.Grant(template,count,now);
                if(request.Opcode==624)
                    mailbox=LocalMailboxRules.DeliverAttendance(actor.Id,mailbox,key+":"+item,"网吧在线奖励",grant,now);
                else grants.Add(grant);
            }
            var recipient=actor with {Gameplay=actor.Gameplay with {Mailbox=mailbox}};
            var after=LocalAssetsRules.PlanChange(account,assets,[],grants.ToImmutable(),new(),
                new LocalRewardReceipt(key,"pcroom",string.Join(',',prizes.Select(p=>$"{p.Item}:{p.Count}"))),recipient);
            var write=await store.PreparePcRoomAsync(account,assets,recipient,after,room,next,token);
            try
            {
                LocalCommerceExecutor.ValidatePrepared(account,assets,recipient,after,write.ProposedAccount,write.ProposedAssets);
                var result=new LocalPcRoomOutcome("Saved",next,write.ProposedAccount,write.ProposedAssets);
                return new("LocalPcRoom",Prepared:new LocalDungeonPreparedEffect(write,new("LocalPcRoom",result),Invalid("PC room commit failed")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Invalid("PC room account or day changed");}
        catch(LocalEntryPersistenceException ex){return Invalid(ex.Phase);}
        catch(InvalidDataException ex){return Invalid(ex.Message);}
    }
}
