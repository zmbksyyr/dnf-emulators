using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public enum LocalFestivalAction { Query,Stamp,Total,Daily,Period,Fruit,Juice,BladePreview,Flower,Bouquet,Panda }
public sealed record LocalFestivalAttendanceCommand(LocalFestivalAction Action=LocalFestivalAction.Query,int Slot=0,
    int Cups=0,ushort Sequence=0):SessionCommand
{
    public LocalPandaMove? Move {get;init;}
    public Guid? Round {get;init;}
}
public sealed record LocalFestivalAttendanceOutcome(string Status,LocalAccountSnapshot Account,LocalFestivalAttendanceState? State,
    LocalAssetsSnapshot? Assets=null,string? Reason=null):IModuleOutcome
{
    public ImmutableArray<IModuleState> StateChanges=>Assets is {} assets?[Account,assets]:[];
}

// Unix day 0 是周四。把 06:00 UTC+8 对齐到日界后，同一计数同时适用于两张表。
public sealed record LocalFestivalAttendanceState
{
    public int Day {get;init;}
    public int BladePreviewDay {get;init;}=-1;
    public int FlowerDay {get;init;}=-1;
    public int FlowerProper {get;init;}
    public int FlowerCount {get;init;}
    public int FlowerStart {get;init;}
    public int BouquetMask {get;init;}
    public LocalPandaBook Panda {get;init;}=new();
    public int FirstWeek {get;init;}
    public int Stamps {get;init;}
    public int Extra {get;init;}
    public int Proper {get;init;}
    public bool Signed {get;init;}
    public int Claimed {get;init;}
    public int Seconds {get;init;}
    public int Days {get;init;}
    public int DailyMask {get;init;}
    public int PeriodMask {get;init;}
    public int FruitSeconds {get;init;}
    public ImmutableArray<int> FruitPending {get;init;}=[];
    [JsonIgnore] public string Version {get;init;}="";
    [JsonIgnore] public long? Through {get;init;}
    [JsonIgnore] public int Number=>FirstWeek==0?0:Math.Min(7,Day/7-FirstWeek+1);
    [JsonIgnore] public bool Makeup=>Extra<2&&Stamps+(Signed?0:1)<Number;
    [JsonIgnore] public bool CanStamp=>Stamps<Number&&(!Signed?Proper>=4:Makeup&&Proper>=20);
    [JsonIgnore] public int DueMask=>((Stamps>=3?8:0)|(Stamps>=6?64:0))&~Claimed;

    public void Validate()
    {
        if(FlowerCount is <0 or >32||FlowerStart<0||FlowerStart>FlowerCount||FlowerProper is <0 or >2
            ||BouquetMask is <0 or >15||FlowerDay>Day||BladePreviewDay>Day||!Panda.Valid
            ||Day<0||FirstWeek<0||FirstWeek>Day/7||Stamps<0||Stamps>Number||Extra<0||Extra>Math.Min(2,Stamps)
            ||Proper is <0 or >44||(Claimed&~72)!=0||Seconds is <0 or >7200||Days is <0 or >20
            ||DailyMask is <0 or >15||PeriodMask is <0 or >15||FruitSeconds is <0 or >7200
            ||FruitPending.IsDefault||FruitPending.Any(k=>k<0||k/4>Day)||FruitPending.Distinct().Count()!=FruitPending.Length)
            throw new InvalidDataException("Festival attendance progress is invalid");
    }

    public LocalFestivalAttendanceState Clear(int count)
    {
        int normal=Signed?0:1;
        int limit=4*normal+20*Math.Min(2-Extra,Math.Max(0,Number-Stamps-normal));
        return this with {Proper=Math.Min(limit,Proper+count)};
    }
}

public sealed record LocalFestivalPrize(string Key,uint Item,uint Count);
public sealed record LocalFestivalClaim(LocalFestivalAttendanceState Before,LocalFestivalAttendanceState After,
    ImmutableArray<LocalFestivalPrize> Prizes);

public static partial class LocalFestivalAttendanceRules
{
    // 37.9.13.0 event/chn_event/chn_totalattendance.evt 与 event/honeytime.evt
    private static readonly uint[] Weekly=[490022652,490022653,490022654,490022655,490022656,490022657,490022658];
    private static readonly uint[] Daily=[490021322,490021775,490021625,490021324];
    private static readonly uint[] Period=[490021328,490021324,490021330,490021464];
    private static readonly uint[] FruitBoxes=[490008930,490008931,490008932,490008933];
    public static IEnumerable<uint> JuiceTemplates=>Enumerable.Range(490008888,13).Select(i=>(uint)i).Concat(FruitBoxes);
    // 180719 版的十进制槽位依次表示甜瓜、突变草莓、金苹果。111 的随机效果由开盒处理。
    public static uint Drink(int recipe)=>recipe switch
    {
        30=>490008891,21=>490008892,120=>490008893,3=>490008894,12=>490008895,
        102=>490008896,300=>490008897,210=>490008898,201=>490008899,111=>490008900,_=>0
    };

    internal static (LocalFestivalClaim Claim,ImmutableArray<LocalAssetDebit> Debits) Juice(
        LocalFestivalAttendanceState state,LocalFestivalAttendanceCommand request,LocalAssetsSnapshot assets,DateTimeOffset now)
    {
        int recipe=request.Slot;
        uint drink=Drink(recipe);
        if(drink==0||request.Cups is <1 or >1000)throw new InvalidDataException("每杯果汁需要三份水果。");
        string key=$"event:322:{assets.Owner:N}:{assets.Epoch}:{request.Sequence}:{recipe}:{request.Cups}";
        if(assets.Receipts.ContainsKey(key))throw new InvalidDataException("重复的果汁制作请求。");
        var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
        void Use(uint item,int portions)
        {
            if(portions==0)return;
            uint left=(uint)(portions*request.Cups);
            foreach(var row in LocalItemRules.All(assets).Where(row=>row.Location==0&&row.Template.TemplateId==item
                &&!row.Attributes.Locked&&!(row.Attributes.ExpiresAt<=now.ToUnixTimeSeconds())).OrderBy(row=>row.Slot))
            {
                uint take=Math.Min(left,row.Count);
                debits.Add(new(row.InstanceId,take,row));
                left-=take;
                if(left==0)return;
            }
            throw new InvalidDataException("背包中未锁定的水果不足。");
        }
        Use(490008889,recipe%10);
        Use(490008888,recipe/10%10);
        Use(490008890,recipe/100);
        return (new(state,state,[new(key,drink,(uint)request.Cups)]),debits.ToImmutable());
    }
    public static IEnumerable<uint> RewardTemplates=>Weekly.Concat([490022662u,490022661u]).Concat(Daily).Concat(Period).Distinct();
    public static int Day(DateTimeOffset now)=>checked((int)((now.ToUnixTimeSeconds()+7200)/86400));

    public static LocalFestivalAttendanceState Visit(LocalFestivalAttendanceState state,DateTimeOffset now,long online,bool eligible,long fruitOnline=0)
    {
        long end=now.ToUnixTimeSeconds()+7200;
        int day=Day(now);
        var book=state;
        if(day<book.Day)throw new InvalidDataException("Festival clock is earlier than the saved day");
        // 在每日 06:00 切分同一段在线时间，前一日达标只记一次，未满的秒数不带到次日。
        long start=Math.Max(end-Math.Max(online,fruitOnline),(long)book.Day*86400);
        do
        {
            int current=(int)(start/86400);
            if(current>book.Day)
            {
                if(current/7!=book.Day/7)book=book with {Proper=0,Signed=false};
                book=book with {Day=current,DailyMask=0,Seconds=0,FruitSeconds=0,FlowerProper=0,FlowerStart=book.FlowerCount};
            }
            long next=Math.Min(end,((long)current+1)*86400);
            int seconds=(int)Math.Min(7200,book.Seconds+Math.Max(0,next-Math.Max(start,end-online)));
            int fruit=(int)Math.Min(7200,book.FruitSeconds+Math.Max(0,next-Math.Max(start,end-fruitOnline)));
            var pending=book.FruitPending;
            for(int slot=book.FruitSeconds/1800;slot<fruit/1800;slot++)pending=pending.Add(current*4+slot);
            if(seconds==7200&&book.Seconds<7200)book=book with {Days=Math.Min(20,book.Days+1)};
            book=book with {Seconds=seconds,FruitSeconds=fruit,FruitPending=pending};
            start=next;
        }while(start<end||book.Day<day);
        return eligible&&book.FirstWeek==0?book with {FirstWeek=day/7}:book;
    }

    public static LocalFestivalClaim Claim(LocalFestivalAttendanceState state,LocalFestivalAttendanceCommand request,byte level)
    {
        var prizes=ImmutableArray.CreateBuilder<LocalFestivalPrize>();
        var next=state;
        switch(request.Action)
        {
            case LocalFestivalAction.BladePreview when level>=1&&state.BladePreviewDay<state.Day:
                prizes.Add(new($"event:320:{state.Day}",490022924,5));
                next=state with {BladePreviewDay=state.Day};
                break;
            case LocalFestivalAction.Flower when state.FlowerProper>=2&&state.FlowerDay<state.Day&&state.FlowerCount<32:
                int count=Math.Min(32,state.FlowerCount+(DateTime.UnixEpoch.AddDays(state.Day).DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday?2:1));
                for(int i=state.FlowerCount;i<count;i++)
                {
                    var reward=Flowers[i%Flowers.Length];
                    prizes.Add(new($"event:2370:day:{i}",reward.Item,reward.Count));
                }
                next=state with {FlowerDay=state.Day,FlowerStart=state.FlowerCount,FlowerCount=count};
                break;
            case LocalFestivalAction.Bouquet when BouquetAvailable(state,request.Slot):
                prizes.Add(new($"event:2370:bouquet:{request.Slot}",Bouquets[request.Slot],1));
                next=state with {BouquetMask=state.BouquetMask|(1<<request.Slot)};
                break;
            case LocalFestivalAction.Fruit:
                foreach(int key in state.FruitPending)
                    prizes.Add(new($"event:2347:fruit:{key/4}:{key%4}",FruitBoxes[key%4],1));
                next=state with {FruitPending=[]};
                break;
            case LocalFestivalAction.Stamp when level>=17&&state.CanStamp:
                prizes.Add(new($"event:2208:stamp:{state.Stamps+1}",Weekly[state.Stamps],1));
                next=state with {Stamps=state.Stamps+1,Extra=state.Extra+(state.Signed?1:0),
                    Proper=state.Proper-(state.Signed?20:4),Signed=true};
                break;
            case LocalFestivalAction.Total when level>=17&&state.DueMask!=0:
                if((state.DueMask&8)!=0)prizes.Add(new("event:2208:total:3",490022662,1));
                if((state.DueMask&64)!=0)prizes.Add(new("event:2208:total:6",490022661,2));
                next=state with {Claimed=state.Claimed|state.DueMask};
                break;
            case LocalFestivalAction.Daily or LocalFestivalAction.Period when (uint)request.Slot<4:
                int slot=request.Slot,bit=1<<slot;
                if(request.Action==LocalFestivalAction.Daily&&state.Seconds>=(slot+1)*1800&&(state.DailyMask&bit)==0)
                {
                    next=state with {DailyMask=state.DailyMask|bit};
                    prizes.Add(new($"event:313:daily:{state.Day}:{slot}",Daily[slot],1));
                }
                else if(request.Action==LocalFestivalAction.Period&&state.Days>=(slot+1)*5&&(state.PeriodMask&bit)==0)
                {
                    next=state with {PeriodMask=state.PeriodMask|bit};
                    prizes.Add(new($"event:313:period:{slot}",Period[slot],slot==1?5u:1u));
                }
                break;
        }
        if(prizes.Count==0)throw new InvalidDataException("Attendance reward is unavailable or already claimed");
        return new(state,next,prizes.ToImmutable());
    }
}

public interface ILocalFestivalAttendanceStore:ILocalAssetsStore
{
    Task<LocalFestivalAttendanceState> ReadFestivalAttendanceAsync(LocalAccountSnapshot account,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareFestivalAttendanceAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot after,LocalFestivalClaim claim,CancellationToken token);
}

public static partial class LocalMailboxRules
{
    internal static LocalMailboxState DeliverAttendance(ushort recipient,LocalMailboxState mailbox,string key,string title,
        LocalAssetGrant grant,DateTimeOffset now,bool juice=false)
    {
        var delivery=DeliverCore(recipient,mailbox,key,new(juice?"卡妮娜":"赛丽亚",title,
            juice?(title=="消暑果汁"?"果汁已经榨好啦，请收取。":"消暑果汁机的水果礼盒已送达，请在消耗品栏打开。"):title+"奖励已送达，请查收。",0,[grant]),
            checked((uint)now.ToUnixTimeSeconds()),false,true);
        if(!delivery.Created)throw new InvalidDataException("Attendance reward has already been mailed");
        return delivery.Next;
    }
}

public sealed class LocalFestivalAttendanceExecutor(ILocalFestivalAttendanceStore store,ILocalItemTemplates items,
    ICommandExecutor inner,Func<DateTimeOffset>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalFestivalAttendanceCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        LocalFestivalAttendanceState? state=null;
        CommandEffect Invalid(string reason)=>new("LocalFestivalAttendance",new LocalFestivalAttendanceOutcome("Invalid",account,state,Reason:reason));
        // 进决斗场也会自动发 C680(313,0) 刷新窗口，领取和制作仍禁止。
        if(account.Selected is not {} actor||!LocalEntryRules.Owns(account,context.SessionId)
            ||request.Action!=LocalFestivalAction.Query
                &&context.Snapshot.Get<LocalChannelState>()?.Kind is LocalChannelKind.FreeDuel or LocalChannelKind.RankedDuel)
            return Invalid("No eligible selected character");
        try
        {
            state=await store.ReadFestivalAttendanceAsync(account,token);
            bool juice=request.Action is LocalFestivalAction.Fruit or LocalFestivalAction.Juice;
            if(request.Action==LocalFestivalAction.Query||request.Action==LocalFestivalAction.Fruit&&state.FruitPending.IsEmpty)
                return new("LocalFestivalAttendance",new LocalFestivalAttendanceOutcome("Unchanged",account,state));
            var now=clock?.Invoke()??DateTimeOffset.UtcNow;
            ushort eventId=request.Action switch
            {
                LocalFestivalAction.Fruit or LocalFestivalAction.Juice=>2347,
                LocalFestivalAction.Stamp or LocalFestivalAction.Total=>2208,
                LocalFestivalAction.BladePreview=>320,
                LocalFestivalAction.Flower or LocalFestivalAction.Bouquet=>2370,
                LocalFestivalAction.Panda=>2637,
                _=>313
            };
            if(!LocalFestivalCalendar.Active(eventId,now.ToUnixTimeSeconds()))
                return Invalid("Attendance event is closed");
            if(account.Phase!=LocalEntryPhase.TownReady||request.Action!=LocalFestivalAction.Fruit&&
                (context.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle}||context.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true))
                return Invalid("Attendance rewards require a ready town");
            var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
            if(assets is null||!assets.Current(account))assets=await store.ReadAssetsAsync(account,token);
            LocalAssetsRules.Validate(assets,account);
            var mailbox=actor.Gameplay.Mailbox;
            LocalFestivalClaim claim;
            ImmutableArray<LocalAssetDebit> costs=[];
            if(request.Action==LocalFestivalAction.Juice)(claim,costs)=LocalFestivalAttendanceRules.Juice(state,request,assets,now);
            else if(request.Action==LocalFestivalAction.Panda)
            {
                if(request.Move is not {} move||move.Action is 2 or 3&&state.Panda.Round?.Id!=request.Round)
                    return Invalid("Panda round changed");
                claim=LocalFestivalAttendanceRules.MatchPanda(state,move,account.OwnerGuid,actor.Id);
            }
            else claim=LocalFestivalAttendanceRules.Claim(state,request,actor.Level);
            string title=eventId switch {2208=>"周周惊喜乐开怀",320=>"利刃之影",2370=>"赛丽亚的瑰丽花篮",2637=>"萌萌熊猫对对胖",_=>"累积在线得好礼"};
            foreach(var prize in claim.Prizes)
            {
                if(items.Get(prize.Item) is not {} template||template.TemplateId!=prize.Item)
                    return Invalid("Missing attendance reward template "+prize.Item);
                if(juice)title=request.Action==LocalFestivalAction.Juice?"消暑果汁":$"在线福利 · {(prize.Item-490008929)*30}分钟";
                mailbox=LocalMailboxRules.DeliverAttendance(actor.Id,mailbox,prize.Key,title,
                    LocalGiftBoxRules.Grant(template,prize.Count,now),now,juice);
            }
            var next=actor with {Gameplay=actor.Gameplay with {Mailbox=mailbox}};
            var after=assets;
            if(!claim.Prizes.IsEmpty)
            {
                var receipt=new LocalRewardReceipt(claim.Prizes[0].Key,request.Action.ToString(),
                    string.Join(',',claim.Prizes.Select(p=>$"{p.Item}:{p.Count}")));
                after=LocalAssetsRules.PlanChange(account,assets,costs,[],new(),receipt,next);
            }
            var write=await store.PrepareFestivalAttendanceAsync(account,assets,next,after,claim,token);
            try
            {
                // 翻牌未产生奖励时，事务只写活动文档，玩家和背包须维持原版本。
                if(claim.Prizes.IsEmpty)LocalPreparedGameplayProof.Validate(write,account,assets,next,after);
                else LocalCommerceExecutor.ValidatePrepared(account,assets,next,after,write.ProposedAccount,write.ProposedAssets);
                return new("LocalFestivalAttendance",Prepared:new Prepared(write,
                    new("Changed",write.ProposedAccount,claim.After,write.ProposedAssets),Invalid("Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Invalid("Account changed");}
        catch(LocalEntryPersistenceException error){return Invalid("Persistence:"+error.Phase);}
        catch(InvalidDataException error){return Invalid(error.Message);}
    }

    private sealed class Prepared(IPreparedLocalAssetsWrite write,LocalFestivalAttendanceOutcome success,CommandEffect failure):IPreparedCommandEffect
    {
        public CommandEffect Success {get;}=new("LocalFestivalAttendance",success);
        public CommandEffect? Commit()
        {
            try{write.Commit();return null;}
            catch(LocalEntryPersistenceException){write.Dispose();return failure;}
        }
        public void Dispose()=>write.Dispose();
    }
}
