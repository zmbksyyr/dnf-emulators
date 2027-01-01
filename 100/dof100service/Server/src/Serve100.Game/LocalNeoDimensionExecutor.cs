using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using static Serve100.Game.LocalNeoDimensionRules;

namespace Serve100.Game;

public interface ILocalNeoDimensionStore:ILocalAssetsStore
{
    Task<string?> ReadNeoDimensionAsync(LocalAccountSnapshot account,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareNeoDimensionAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalAssetsSnapshot after,string? previous,Book book,CancellationToken token);
}
public sealed record LocalNeoDimensionCommand(ushort Opcode,ushort Sequence,int ChannelId,byte[] Body):SessionCommand
{
    public LocalNpcBuyCommand? Buy {get;init;}
    public ushort Slot {get;init;}
    public uint SourceItem {get;init;}
}
public sealed record LocalNeoDimensionOutcome(string Status,LocalAccountSnapshot Account,Book? State=null,
    LocalAssetsSnapshot? Assets=null,string? Reason=null,uint Prize=0,LocalItemAsset? Product=null):IModuleOutcome
{
    public ImmutableArray<IModuleState> StateChanges=>Assets==null?[]:[Account,Assets];
}

public static partial class LocalNeoDimensionRules
{
    // 典藏 1.7 JourneyBeads.SeriaItemRoom 与 GameServer.DestinyTown.InnEventNpc 的船长可见区域交集。
    public static bool CaptainInn(ushort town,ushort area)=>(town,area) is
        (1 or 2 or 3 or 4 or 5 or 17 or 19 or 20 or 21 or 22 or 30 or 31 or 32 or 60 or 65 or 70 or 117,0)
        or (18 or 38,1) or (14,3);

    public static bool CanEnter(Book book,int actor,uint dungeon,int stage,bool scenery)
        =>scenery&&Dungeon(dungeon)&&stage is >=1 and <=13&&Routes.Any(r=>r.Dungeon==dungeon)
            &&book.Level>=Gates[stage-1].Min&&book.Power(actor)>=Gates[stage-1].Power;

    // 只有本次入场、尚未结算且未跨日的目标才发任务奖励。无实图时不建立入场凭据。
    public static (Book State,uint Reward) Finish(Book book,int actor,Guid token,uint dungeon,int stage,int tier,int enteredDay)
    {
        if(token==Guid.Empty||!book.Entries.TryGetValue(actor,out var entry)||entry.Token!=token||entry.Cleared
            ||stage is <1 or >13||!Dungeon(dungeon))throw new InvalidDataException("次元入场凭据无效。");
        var updated=book.Put(actor,entry with {Cleared=true});
        int index=Array.IndexOf(book.Missions,dungeon);
        var gate=Gates[stage-1];
        if(enteredDay!=book.Day||index<0||(book.Paid&(1<<index))!=0||
            book.Level<gate.Min||book.Level>gate.Max||Rating(book.Level)!=tier)return (updated,0);
        return (updated.Experience(book.Level<60?MissionExperience[tier]:0) with {Paid=book.Paid|(1<<index)},DailyLetter);
    }

    public static (uint Fragment,uint Ticket) Roll(uint dungeon,int stage,bool boss,Random random)
    {
        if(!Dungeon(dungeon)||stage is <1 or >13)throw new InvalidDataException("次元掉落页无效。");
        if(!boss)return (random.Next(8)==0?Fragment:0,0);
        var pool=Rewards[RewardPage[dungeon][stage-1]];
        static int Weight(byte code)=>Items[code-1].Group.Length==0?2:1;
        int pick=random.Next(pool.Sum(Weight));
        return (Fragment,Items[pool.First(code=>(pick-=Weight(code))<0)-1].Ticket);
    }

    public static Book Read(string? raw,int day)
    {
        if(raw==null)return new Book().ForDay(day);
        var b=JsonSerializer.Deserialize<Book>(raw);
        if(b is not {Level:>=1 and <=60,Exp:>=0,Owned.Length:118,Locked.Length:118,Missions.Length:3,Paid:>=0 and <=7,
            Worn:not null,Entries:not null,Purchases:not null}||b.Missions.Distinct().Count()!=3||b.Missions.Any(n=>!Dungeon(n))
            ||b.Locked.Any(n=>n>1)||b.Purchases.Any(p=>p.Value<0)||b.Worn.Values.Any(e=>e is not {Slots.Length:8,Abilities.Length:5}
                ||e.Slots.Any(n=>n!=0&&!IsCode(n))||e.Abilities.Sum(n=>Price(n))>b.Level*5))
            throw new InvalidDataException("次元存档无效。");
        return b.ForDay(day);
    }

    public static (Book State,uint Currency,uint Cost) Buy(Book book,LocalNpcBuyCommand buy,bool ship)
    {
        if(!Goods.TryGetValue(buy.Template,out var offer)||buy.Count is 0 or >ushort.MaxValue||
            buy.Npc!=Captain(ship,book.Level)||buy.Shop!=Counter(ship,book.Level)||book.Level<offer.Level)
            throw new InvalidDataException("请在船长鲁特当前等级的货架中选择商品。");
        // 本地日号从 1970 年 1 月 1 日周四起，先减掉每日 06:00 的偏移。
        int week=book.Day/7;
        if(week<book.Week)throw new InvalidDataException("次元活动日期不同步。");
        var orders=new Dictionary<uint,int>(book.Purchases);
        if(week!=book.Week)foreach(var row in Goods.Values.Where(o=>o.Weekly))orders.Remove(row.Item);
        if(offer.Limit>0)
        {
            int count=checked(orders.GetValueOrDefault(buy.Template)+(int)buy.Count);
            if(count>offer.Limit)throw new InvalidDataException("该商品可兑换次数不足。");
            orders[buy.Template]=count;
        }
        return (book with {Week=week,Purchases=orders},offer.Currency,checked((uint)offer.Price*buy.Count));
    }

    public static (Book State,uint Ticket) Open(Book book,uint source)
    {
        var relic=source switch
        {
            BeginnerJar=>Items[RandomNumberGenerator.GetInt32(28)],
            ShopJar=>Draw(),
            _=>Tickets.GetValueOrDefault(source)??throw new InvalidDataException("无效的遗物凭证。")
        };
        return (book.Store(relic.Code)??throw new InvalidDataException("同种遗物已满，原物品保留。"),relic.Ticket);
        static Relic Draw()
        {
            int n=RandomNumberGenerator.GetInt32(Items.Sum(i=>i.Weight));
            return Items.First(i=>(n-=i.Weight)<0);
        }
    }
}

public sealed class LocalNeoDimensionExecutor(ILocalNeoDimensionStore store,ILocalItemTemplates items,ICommandExecutor inner,
    bool available,TimeProvider? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalNeoDimensionCommand req)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        CommandEffect Reject(string reason)=>new("NeoDimension",new LocalNeoDimensionOutcome("Rejected",account,Reason:reason));
        var now=(clock??TimeProvider.System).GetUtcNow();
        if(!available||!LocalFestivalCalendar.Active(Event,now.ToUnixTimeSeconds()))
            return Reject("魂·异界未开放或本版客户端缺少对应场景。");
        if(!LocalEntryRules.Owns(account,context.SessionId)||account is not {Phase:LocalEntryPhase.TownReady,Selected:{} actor}
            ||!Unlocked(actor)||context.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true
            ||context.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle} run&&run.Current(account))
            return Reject("请完成“圣者之鸣号的来访者”后回城。");
        try
        {
            int day=LocalFestivalAttendanceRules.Day(now);
            string? raw=await store.ReadNeoDimensionAsync(account,token);
            var book=Read(raw,day);
            if(req.Opcode==0&&raw!=null&&JsonSerializer.Deserialize<Book>(raw)?.Day==day)
                return new("NeoDimension",new LocalNeoDimensionOutcome("View",account,book));
            var before=await store.ReadAssetsAsync(account,token);
            string key=$"event:2631:{account.OwnerGuid:N}:{account.Epoch}:{actor.Id}:{req.Opcode}:{req.Sequence}";
            if(req.Opcode!=0&&before.Receipts.ContainsKey(key))return Reject("本次操作已经处理。");
            var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
            var grants=ImmutableArray.CreateBuilder<LocalAssetGrant>();
            uint prize=0;
            void Grant(uint id,uint count)
            {
                if(items.Get(id) is not {} item||item.TemplateId!=id)throw new InvalidDataException("缺少次元活动道具。");
                grants.Add(LocalGiftBoxRules.Grant(item,count,now));
            }
            switch(req.Opcode)
            {
                case 0:break;
                case 21 when req.Buy is {} buy:
                {
                    bool ship=actor.Town==Town;
                    if(!(ship?req.ChannelId==Channel&&actor.Area==1:CaptainInn(actor.Town,actor.Area))
                        ||Math.Abs((long)actor.X-(ship?1449:814))>190||Math.Abs((long)actor.Y-(ship?161:246))>110)
                        return Reject("请到船长鲁特身旁兑换。");
                    var sale=Buy(book,buy,ship);
                    book=sale.State;
                    uint left=sale.Cost;
                    foreach(var row in LocalItemRules.All(before).Where(r=>r.Template.TemplateId==sale.Currency&&!r.Attributes.Locked
                        &&!(r.Attributes.ExpiresAt<=now.ToUnixTimeSeconds())&&(r.Location==LocalItemRules.CommonInventoryLocation
                            ||r.Location==0&&LocalItemQuickSlots.OpenInventory(r,before))))
                    {
                        uint take=Math.Min(left,row.Count);
                        debits.Add(new(row.InstanceId,take,row));
                        left-=take;
                        if(left==0)break;
                    }
                    if(left!=0)return Reject("次元兑换材料不足。");
                    Grant(buy.Template,buy.Count);
                    break;
                }
                case 27 or 44 when Source(req.SourceItem):
                {
                    var row=LocalUseItemRules.Source(before,req.Slot,req.SourceItem,now.ToUnixTimeMilliseconds());
                    (book,prize)=Open(book,req.SourceItem);
                    debits.Add(new(row.InstanceId,1,row));
                    break;
                }
                case >=1938 and <=1942 when req.ChannelId==Channel&&actor.Town==Town:
                    var edit=Apply(book,actor.Id,req.Opcode,req.Body,out var message);
                    if(edit==null)return Reject(message);
                    book=edit.After;
                    if(edit.Pieces>0)Grant(Fragment,(uint)edit.Pieces);
                    break;
                default:return Reject("请在魂·异界频道城镇内操作。");
            }
            var next=req.Opcode==0?before:LocalAssetsRules.PlanChange(account,before,debits.ToImmutable(),grants.ToImmutable(),
                new(),new(key,Convert.ToHexString(req.Body),prize.ToString()),actor);
            var write=await store.PrepareNeoDimensionAsync(account,before,next,raw,book,token);
            try
            {
                if(req.Opcode==0)LocalPreparedGameplayProof.Validate(write,account,before,actor,next);
                else LocalCommerceExecutor.ValidatePrepared(account,before,actor,next,write.ProposedAccount,write.ProposedAssets);
                LocalItemAsset? product=null;
                if(req.Buy is {} purchase)product=LocalItemRules.All(write.ProposedAssets).First(row=>row.Template.TemplateId==purchase.Template
                    &&row.Count>(LocalItemRules.All(before).FirstOrDefault(b=>b.InstanceId==row.InstanceId)?.Count??0));
                return new("NeoDimension",Prepared:new LocalDungeonPreparedEffect(write,new("NeoDimension",
                    new LocalNeoDimensionOutcome(req.Opcode==0?"View":"Changed",write.ProposedAccount,book,write.ProposedAssets,
                        Prize:prize,Product:product)),Reject("保存次元活动失败。")));
            }
            catch{write.Dispose();throw;}
        }
        catch(Exception ex) when(ex is InvalidDataException or JsonException or LocalEntryLeaseException or LocalEntryPersistenceException or OverflowException)
        {return Reject("次元活动状态已变化，请重新打开。");}
    }
}
