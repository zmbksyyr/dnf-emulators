using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public enum LocalWeddingStage {Offered,Engaged,Requested,Vowed,Married}
public sealed record LocalWeddingStack(ushort Slot,uint Item,uint Count);
public sealed record LocalWeddingTree(uint Kind,long Expires,int Growth,long Day,int Watered);
public sealed record LocalWeddingGift(ushort Character,string Key,string Title,uint Item,uint Count);
/// <summary>同一账号两个角色的婚约。First 是求婚方，Payer 是举办婚礼时付款的一方。</summary>
public sealed record LocalWeddingCouple(ushort First,ushort Second,LocalWeddingStage Stage)
{
    public byte Tier {get;init;}
    public byte Delay {get;init;}
    public ushort Payer {get;init;}
    public long Start {get;init;}
    public long MarriedAt {get;init;}
    public byte Ring {get;init;}
    public ImmutableArray<LocalWeddingStack> Cabinet {get;init;}=[];
    public ImmutableArray<LocalWeddingStack> Placed {get;init;}=[];
    public LocalWeddingTree? Tree {get;init;}
    public bool Has(ushort character)=>First==character||Second==character;
    public ushort Other(ushort character)=>First==character?Second:First;
}
public sealed record LocalWeddingMember(ushort Character)
{
    public int Points {get;init;}
    public long PointDay {get;init;}
    public int Energy {get;init;}
    public int Made {get;init;}
    public int Received {get;init;}
    public string Run {get;init;}="";
    public long RemarryAt {get;init;}
}
/// <summary>账号名下全部婚姻资料。双方同属一个账号，因此一次写入就能同时更新两边。</summary>
public sealed record LocalWeddingBook(ImmutableArray<LocalWeddingCouple> Couples,ImmutableArray<LocalWeddingMember> Members,
    ImmutableArray<LocalWeddingGift> Gifts)
{
    public const string Domain="s9a1_wedding";
    public static LocalWeddingBook Read(string? document)=>document is null?new([],[],[]):JsonSerializer.Deserialize<LocalWeddingBook>(document)!;
    public LocalWeddingCouple? Of(ushort character)=>Couples.FirstOrDefault(c=>c.Has(character)&&c.Stage!=LocalWeddingStage.Offered)
        ??Couples.FirstOrDefault(c=>c.First==character);
    public LocalWeddingCouple? Married(ushort character)=>Of(character) is {Stage:LocalWeddingStage.Married} couple?couple:null;
    public LocalWeddingMember Member(ushort character)=>Members.FirstOrDefault(m=>m.Character==character)??new(character);
    public LocalWeddingBook With(LocalWeddingMember member)=>this with {Members=[..Members.Where(m=>m.Character!=member.Character),member]};
    public LocalWeddingBook With(LocalWeddingCouple before,LocalWeddingCouple after)=>this with {Couples=Couples.Replace(before,after)};
}

public sealed record LocalWeddingCeremony(long Gold,uint Ticket,uint TicketCount,uint Gift,uint GiftCount);
public sealed record LocalWeddingReward(uint Item,uint Weight,uint Count);
public sealed record LocalWeddingTreeKind(int Days,int DailyWater,int Full,ImmutableDictionary<uint,int> Water,ImmutableArray<LocalWeddingReward> Rewards);
public interface ILocalWeddingCatalog
{
    LocalWeddingCeremony? Ceremony(int tier);
    int Delay(int index);
    /// <summary>用心意点购买的商品；不收心意点的商品走普通商店。</summary>
    (long Gold,int Points)? Price(uint shop,uint item);
    bool Decoration(uint item);
    bool Fits(uint item,ushort position);
    uint Seed(uint item);
    LocalWeddingTreeKind? Tree(uint kind);
    /// <summary>戒指升级券对应的目标阶段，0 表示不是升级券。</summary>
    byte Ring(uint item);
    int Coupon(uint item);
}

public enum LocalWeddingAction
{
    Refresh,Guide,Offer,Accept,Withdraw,Request,Vow,Marry,Separate,Widow,Ring,Coupon,Buy,Discard,Move,
    Plant,Water,Harvest,Clear,CapsuleMake,CapsuleGive,CapsuleTake,Charge
}
/// <summary>Slot、To 是背包或保管箱格子，A、B 随操作而定。</summary>
public sealed record LocalWeddingCommand(LocalWeddingAction Action,string Name="",uint Item=0,ushort Slot=0,ushort To=0,int A=0,int B=0,uint Count=1)
    :SessionCommand;
public sealed record LocalWeddingOutcome(LocalWeddingAction Action,bool Ok,string? Message=null,LocalWeddingBook? Book=null,
    LocalAccountSnapshot? Account=null,LocalAssetsSnapshot? Assets=null,LocalWeddingStack? Bought=null,LocalWeddingReward? Prize=null):IModuleOutcome
{
    public bool BagChanged {get;init;}
    public bool Mailed {get;init;}
    public string Status=>Ok?"Done":"Rejected";
    public ImmutableArray<IModuleState> StateChanges
    {
        get
        {
            var changes=ImmutableArray.CreateBuilder<IModuleState>();
            if(Account is not null)changes.Add(Account);
            if(Assets is not null)changes.Add(Assets);
            return changes.ToImmutable();
        }
    }
}

public static class LocalWeddingRules
{
    public const uint Home=101,Dungeon=3541,Room=25294,Capsule=10002910;
    public const ushort FirstTrial=20737,SecondTrial=20738;
    public const int MinimumLevel=30,MaxPoints=999,MaxCapsules=10,FullEnergy=10,EnergyStep=2,CabinetSlots=40,Positions=28;
    public const long SeparationFee=500_000;
    // DNF.exe 按两组职业判断性别，同组不能订婚。
    public static bool SameGroup(byte a,byte b)=>Male(a)==Male(b);
    private static bool Male(byte job)=>job is 0 or 2 or 4 or 7 or 8 or 9 or 13 or 15;
    public static bool TrialsDone(LocalCharacter c)=>c.Gameplay.Quests.Cleared.GetValueOrDefault(FirstTrial)>0
        &&c.Gameplay.Quests.Cleared.GetValueOrDefault(SecondTrial)>0;
    public static long Day(DateTimeOffset now)=>LocalOculusEntryRules.Periods(now).Day;

    public static string Guide(LocalAccountSnapshot account,LocalWeddingBook book,DateTimeOffset now)
    {
        var self=account.Selected!;
        string Name(ushort id)=>account.Characters.FirstOrDefault(c=>c.Id==id)?.Name??"";
        long wait=book.Member(self.Id).RemarryAt-now.ToUnixTimeSeconds();
        if(book.Of(self.Id) is not {} couple)
        {
            if(wait>0)return $"离婚后需满一天才能再订婚，还需等待 {wait/60+1} 分钟。";
            var offers=book.Couples.Where(c=>c.Stage==LocalWeddingStage.Offered&&c.Second==self.Id).Select(c=>Name(c.First)).Where(n=>n!="").ToArray();
            return offers.Length>0?$"收到{string.Join("、",offers)}的订婚申请。愿意订婚请在这里输入“同意订婚 角色名”，例如“同意订婚 {offers[0]}”。"
                :"输入“申请订婚 角色名”。切换到对方后，在这里输入“同意订婚 发起者名字”。双方需同账号、异性、达到 30 级。";
        }
        if(couple.Stage==LocalWeddingStage.Offered)return $"已向 {Name(couple.Second)} 申请。请切换到对方输入“同意订婚 {self.Name}”，或输入“撤回订婚”。";
        var other=account.Characters.FirstOrDefault(c=>c.Id==couple.Other(self.Id));
        if(other is null)return "对方角色已删除。输入“解除失效婚姻”可结束这段关系。";
        switch(couple.Stage)
        {
            case LocalWeddingStage.Married:
                return $"已与 {other.Name} 结婚。输入“进入婚房”拜访云清，输入“进入摩伽陀”挑战爱之摩伽陀；离婚输入“确认离婚”，需 50 万金币。";
            case LocalWeddingStage.Engaged when !TrialsDone(self)||!TrialsDone(other):
                var pending=TrialsDone(self)?other:self;
                return $"已与 {other.Name} 订婚。{pending.Name} 还需在大司祭处完成两项婚礼考验。退婚输入“确认退婚”，需 50 万金币。";
            case LocalWeddingStage.Engaged:
                return "由付款角色输入“普通婚礼”（50 万金币）、“高级婚礼”（200 万金币）或“豪华婚礼”（1 张豪华婚礼订制函），后面可加空格和 5、10、15 选择等待分钟。";
            case LocalWeddingStage.Requested when couple.Payer==self.Id:
                return $"请切换到 {other.Name}，输入“婚礼宣誓”。";
            case LocalWeddingStage.Requested:return "愿意结婚请输入“婚礼宣誓”。";
        }
        long left=couple.Start-now.ToUnixTimeSeconds();
        string payer=couple.Payer==self.Id?"你":other.Name;
        return left>0?$"距婚礼开始还有 {left} 秒，到时由{payer}输入“确认成婚”。":$"婚礼时间已到，由{payer}输入“确认成婚”，双方各得一个婚礼化妆箱。";
    }

    public static (LocalWeddingBook Book,bool Changed) DailyPoint(LocalWeddingBook book,ushort character,DateTimeOffset now)
    {
        var member=book.Member(character);
        if(book.Married(character) is null||member.PointDay>=Day(now))return (book,false);
        return (book.With(member with {PointDay=Day(now),Points=Math.Min(MaxPoints,member.Points+1)}),true);
    }

    public static ImmutableArray<LocalWeddingStack> Store(ImmutableArray<LocalWeddingStack> cabinet,uint item,uint count,out LocalWeddingStack stored,ushort? slot=null)
    {
        var old=slot is {} exact?cabinet.FirstOrDefault(s=>s.Slot==exact):cabinet.FirstOrDefault(s=>s.Item==item);
        if(old is not null)
        {
            if(old.Item!=item)throw LocalUseItemRules.Refuse("该格子已经放了其他装饰物。");
            stored=old with {Count=checked(old.Count+count)};
            return cabinet.Replace(old,stored);
        }
        int free=slot??Enumerable.Range(0,CabinetSlots).FirstOrDefault(i=>cabinet.All(s=>s.Slot!=i),-1);
        if(free is <0 or >=CabinetSlots)throw LocalUseItemRules.Refuse("婚房保管箱已满。");
        stored=new((ushort)free,item,count);
        return cabinet.Add(stored);
    }
    private static ImmutableArray<LocalWeddingStack> Take(ImmutableArray<LocalWeddingStack> cabinet,ushort slot,uint item,uint count)
    {
        var stack=cabinet.FirstOrDefault(s=>s.Slot==slot);
        if(stack is null||stack.Item!=item||count==0||stack.Count<count)throw LocalUseItemRules.Refuse("保管箱里的装饰物已变化，请重新打开。");
        return stack.Count==count?cabinet.Remove(stack):cabinet.Replace(stack,stack with {Count=stack.Count-count});
    }
    public static LocalWeddingCouple Discard(LocalWeddingCouple couple,ushort slot,uint item,uint count)
        =>couple with {Cabinet=Take(couple.Cabinet,slot,item,count)};

    /// <summary>side/target：1 为保管箱，0 为房间摆放位置。</summary>
    public static LocalWeddingCouple Move(LocalWeddingCouple couple,ILocalWeddingCatalog catalog,int side,ushort from,uint item,int target,ushort to)
    {
        if(side==1&&target==1)
        {
            var moving=couple.Cabinet.FirstOrDefault(s=>s.Slot==from&&s.Item==item);
            if(moving is null||to>=CabinetSlots)throw LocalUseItemRules.Refuse("保管箱里的装饰物已变化，请重新打开。");
            var there=couple.Cabinet.FirstOrDefault(s=>s.Slot==to);
            var cabinet=couple.Cabinet.Replace(moving,moving with {Slot=to});
            return couple with {Cabinet=there is null||there==moving?cabinet:cabinet.Replace(there,there with {Slot=from})};
        }
        if(side==1&&target==0)
        {
            if(!catalog.Fits(item,to))throw LocalUseItemRules.Refuse("这件装饰物不能摆在这里。");
            var previous=couple.Placed.FirstOrDefault(p=>p.Slot==to);
            var cabinet=Take(couple.Cabinet,from,item,1);
            if(previous is not null)cabinet=Store(cabinet,previous.Item,1,out _);
            return couple with {Cabinet=cabinet,Placed=[..couple.Placed.Where(p=>p.Slot!=to),new(to,item,1)]};
        }
        if(side==0&&target==1)
        {
            var placed=couple.Placed.FirstOrDefault(p=>p.Slot==from&&p.Item==item)??throw LocalUseItemRules.Refuse("该位置的装饰物已变化，请重新进入婚房。");
            return couple with {Placed=couple.Placed.Remove(placed),Cabinet=Store(couple.Cabinet,item,1,out _,to)};
        }
        throw LocalUseItemRules.Refuse("无法这样移动装饰物。");
    }

    public static LocalWeddingReward Draw(ImmutableArray<LocalWeddingReward> rewards,uint roll)
    {
        long at=roll%(uint)rewards.Sum(r=>(long)r.Weight);
        foreach(var reward in rewards){if(at<reward.Weight)return reward;at-=reward.Weight;}
        throw new InvalidDataException("Wedding tree reward table is empty");
    }
}

/// <summary>爱之摩伽陀的飞艇会召唤小怪。小怪不计入通关，编号与地图固定怪物分开。</summary>
public sealed class LocalWeddingFlight(Guid run)
{
    public const ushort FirstActor=8000;
    public const byte MinionLevel=10;
    private readonly Dictionary<uint,ushort> _waves=[];
    private ushort _next=FirstActor;
    public Guid Run=>run;
    public ushort? Summon(uint token,uint monster,uint source,byte count)
    {
        int most=(source,monster) switch
        {
            (54138,64763) or (54138,64766)=>2,(54138,64764)=>1,(54138,64765)=>3,(54153,64766)=>8,(54157,64765) or (54157,64766)=>1,
            (54138 or 54153 or 54157,_)=>0,
            (_,64763)=>2,(_,64764)=>1,(_,64765)=>3,(_,64766)=>8,_=>0
        };
        if(count==0||count>most)return null;
        if(_waves.TryGetValue(token,out ushort first))return first;
        if(_next+count>11000)return null;
        first=_next;_next+=count;_waves.Add(token,first);
        return first;
    }
    public bool Minion(uint actor)=>actor>=FirstActor&&actor<_next;
}

public sealed class LocalWeddingExecutor(ILocalTagItemStore store,ILocalWeddingCatalog catalog,Func<uint,LocalItemTemplate?> templates,
    Func<uint,byte,bool> recommended,ICommandExecutor inner,TimeProvider? time=null):ICommandExecutor
{
    private readonly TimeProvider _time=time??TimeProvider.System;
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalWeddingCommand request)return await inner.ExecuteAsync(command,context,token);
        CommandEffect Fail(string? reason)=>new("LocalWedding",new LocalWeddingOutcome(request.Action,false,reason));
        var account=context.Snapshot.Get<LocalAccountSnapshot>();
        if(account?.Selected is null||!LocalEntryRules.Owns(account,context.SessionId))throw new LocalEntryLeaseException();
        try
        {
            var now=_time.GetUtcNow();
            string? document=await store.ReadDocumentAsync(account,true,LocalWeddingBook.Domain,token);
            var book=LocalWeddingBook.Read(document);
            var run=context.Snapshot.Get<LocalDungeonState>();
            if(request.Action==LocalWeddingAction.Guide)
                return new("LocalWedding",new LocalWeddingOutcome(request.Action,true,LocalWeddingRules.Guide(account,book,now),book));
            if(request.Action is not (LocalWeddingAction.Refresh or LocalWeddingAction.Charge)
                &&!LocalFatigueItemRules.CanUse(account,run,context.Snapshot.Get<LocalTownRecovery>()))
                return Fail("请回到城镇后再操作。");
            var assets=await store.ReadAssetsAsync(account,token);
            var plan=Plan(request,account,assets,book,run,now);
            if(plan is null)return new("LocalWedding",new LocalWeddingOutcome(request.Action,true,Book:book));
            var outcome=plan.Outcome with {Book=plan.Book};
            var character=plan.Character with {Revision=checked(account.Selected.Revision+1)};
            var write=await store.PrepareTagItemAsync(account,assets,new(character,plan.Assets,
                [new(true,LocalWeddingBook.Domain,document,JsonSerializer.Serialize(plan.Book))]),token);
            try
            {
                // 新邮件的附件由存储分配实例编号，需用邮件那套核对。
                if(outcome.Mailed)LocalCommerceExecutor.ValidatePrepared(account,assets,character,plan.Assets,write.ProposedAccount,write.ProposedAssets);
                else LocalPreparedGameplayProof.Validate(write,account,assets,character,plan.Assets);
                return new("LocalWedding",Prepared:new LocalDungeonPreparedEffect(write,
                    new("LocalWedding",outcome with {Account=write.ProposedAccount,Assets=write.ProposedAssets}),Fail(null)));
            }
            catch{write.Dispose();throw;}
        }
        catch(InvalidDataException ex){return Fail(ex.Message);}
        catch(LocalEntryPersistenceException ex){return Fail(ex.Phase);}
    }

    private sealed record Change(LocalWeddingBook Book,LocalCharacter Character,LocalAssetsSnapshot Assets,LocalWeddingOutcome Outcome);

    private Change? Plan(LocalWeddingCommand request,LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalWeddingBook book,
        LocalDungeonState? run,DateTimeOffset now)
    {
        var self=account.Selected!;
        var member=book.Member(self.Id);
        var couple=book.Of(self.Id);
        InvalidDataException Refuse(string text)=>LocalUseItemRules.Refuse(text);
        LocalCharacter Partner()=>account.Characters.FirstOrDefault(c=>c.Id==couple!.Other(self.Id))??throw Refuse("对方角色已删除。输入“解除失效婚姻”可结束这段关系。");
        LocalWeddingCouple Married()=>couple is {Stage:LocalWeddingStage.Married}?couple:throw Refuse("只有已婚角色才能这样做。");
        LocalAssetsSnapshot Assets(LocalAssetDebit[]? debits=null,LocalAssetGrant[]? grants=null,long gold=0)
        {
            if(gold>assets.Gold)throw Refuse($"需要 {gold} 金币，当前金币不足。");
            return LocalAssetMutations.PlanChange(account,assets,[..debits??[]],[..grants??[]],new(Gold:-gold));
        }
        LocalAssetGrant Grant(uint item,uint count)=>LocalGiftBoxRules.Grant(templates(item)??throw new InvalidDataException("Wedding item template is unavailable: "+item),count,now);
        LocalAssetDebit Source(uint item)
        {
            var source=LocalUseItemRules.Source(assets,request.Slot,item,now.ToUnixTimeMilliseconds());
            return new(source.InstanceId,1,source);
        }
        Change Done(LocalWeddingBook next,string? message=null,LocalAssetsSnapshot? changed=null,LocalCharacter? character=null)
            =>new(next,character??self,changed??Assets(),new(request.Action,true,message){BagChanged=changed is not null});
        void Available(LocalCharacter who)
        {
            if(who.Level<LocalWeddingRules.MinimumLevel)throw Refuse($"{who.Name} 未达到 30 级。");
            if(book.Couples.Any(c=>c.Has(who.Id)&&c.Stage!=LocalWeddingStage.Offered))throw Refuse($"{who.Name} 已有婚约。");
            if(book.Member(who.Id).RemarryAt>now.ToUnixTimeSeconds())throw Refuse($"{who.Name} 离婚后需满一天才能再订婚。");
        }
        LocalCharacter Named()=>account.Characters.FirstOrDefault(c=>c.Name==request.Name&&c.Id!=self.Id)??throw Refuse("请输入本账号另一个角色的完整名字。");
        // 双方的礼物都从这份待领列表投递，对方在下次进城时收到邮件。
        LocalWeddingBook Gift(LocalWeddingBook next,string key,string title,uint item,uint count)=>next with
            {Gifts=[..next.Gifts,new(self.Id,key,title,item,count),new(couple!.Other(self.Id),key,title,item,count)]};
        Change Deliver(Change change)
        {
            var mine=change.Book.Gifts.Where(g=>g.Character==self.Id).ToArray();
            if(mine.Length==0)return change;
            var character=change.Character;
            foreach(var gift in mine)
                character=character with {Gameplay=character.Gameplay with {Mailbox=LocalMailboxRules.DeliverGift(self.Id,character.Gameplay.Mailbox,
                    "wedding:"+gift.Key,new("云清",gift.Title,gift.Title,0,[..LocalMailboxRules.GmMailAttachments(Grant(gift.Item,gift.Count))]),checked((uint)now.ToUnixTimeSeconds())).Next}};
            return change with {Character=character,Book=change.Book with {Gifts=[..change.Book.Gifts.Where(g=>g.Character!=self.Id)]},
                Outcome=change.Outcome with {Mailed=true}};
        }
        switch(request.Action)
        {
            case LocalWeddingAction.Refresh:
                var (daily,changed)=LocalWeddingRules.DailyPoint(book,self.Id,now);
                return changed||book.Gifts.Any(g=>g.Character==self.Id)?Deliver(Done(daily)):null;
            case LocalWeddingAction.Charge:
                if(couple is not {Stage:LocalWeddingStage.Married}||run is not {DungeonCleared:true,Definition:{} cleared}||!recommended(cleared.Id,self.Level))return null;
                string key=run.RunId.ToString("N");
                if(member.Run==key||member.Energy>=LocalWeddingRules.FullEnergy)return null;
                return Done(book.With(member with {Run=key,Energy=Math.Min(LocalWeddingRules.FullEnergy,member.Energy+LocalWeddingRules.EnergyStep)}));
            case LocalWeddingAction.Offer:
                var target=Named();
                Available(self);Available(target);
                if(LocalWeddingRules.SameGroup(self.Job,target.Job))throw Refuse("请选择异性角色。");
                if(couple is not null)throw Refuse("已有未处理的订婚申请，请先输入“撤回订婚”。");
                var offered=book with {Couples=book.Couples.Add(new(self.Id,target.Id,LocalWeddingStage.Offered))};
                return Done(offered,LocalWeddingRules.Guide(account,offered,now));
            case LocalWeddingAction.Withdraw:
                if(couple is not {Stage:LocalWeddingStage.Offered})throw Refuse("没有可撤回的订婚申请。");
                return Done(book with {Couples=book.Couples.Remove(couple)},"已撤回订婚申请。");
            case LocalWeddingAction.Accept:
                var proposer=Named();
                var offer=book.Couples.FirstOrDefault(c=>c.Stage==LocalWeddingStage.Offered&&c.First==proposer.Id&&c.Second==self.Id)
                    ??throw Refuse("没有收到该角色的订婚申请。");
                Available(self);Available(proposer);
                var engaged=book with {Couples=[..book.Couples.Where(c=>c.Stage!=LocalWeddingStage.Offered
                    ||!c.Has(self.Id)&&!c.Has(proposer.Id)),offer with {Stage=LocalWeddingStage.Engaged}]};
                return Done(engaged,LocalWeddingRules.Guide(account,engaged,now));
            case LocalWeddingAction.Request:
            {
                if(couple is not {Stage:LocalWeddingStage.Engaged or LocalWeddingStage.Requested})throw Refuse(LocalWeddingRules.Guide(account,book,now));
                if(!LocalWeddingRules.TrialsDone(self)||!LocalWeddingRules.TrialsDone(Partner()))throw Refuse(LocalWeddingRules.Guide(account,book,now));
                _=Pay(request.A);
                var next=book.With(couple,couple with {Stage=LocalWeddingStage.Requested,Tier=(byte)request.A,Delay=(byte)request.B,Payer=self.Id});
                return Done(next,LocalWeddingRules.Guide(account,next,now));
            }
            case LocalWeddingAction.Vow:
            {
                if(couple is not {Stage:LocalWeddingStage.Requested}||couple.Payer==self.Id)throw Refuse(LocalWeddingRules.Guide(account,book,now));
                _=Partner();
                var next=book.With(couple,couple with {Stage=LocalWeddingStage.Vowed,Start=now.ToUnixTimeSeconds()+catalog.Delay(couple.Delay)});
                return Done(next,LocalWeddingRules.Guide(account,next,now));
            }
            case LocalWeddingAction.Marry:
            {
                if(couple is not {Stage:LocalWeddingStage.Vowed}||couple.Payer!=self.Id||couple.Start>now.ToUnixTimeSeconds())
                    throw Refuse(LocalWeddingRules.Guide(account,book,now));
                var spouse=Partner();
                var ceremony=catalog.Ceremony(couple.Tier)??throw new InvalidDataException("Wedding ceremony is unavailable");
                var paid=Pay(couple.Tier);
                var next=book.With(couple,couple with {Stage=LocalWeddingStage.Married,MarriedAt=now.ToUnixTimeSeconds()});
                next=LocalWeddingRules.DailyPoint(LocalWeddingRules.DailyPoint(next,self.Id,now).Book,spouse.Id,now).Book;
                next=Gift(next,$"ceremony:{couple.First}:{couple.Second}:{now.ToUnixTimeSeconds()}","婚礼礼物",ceremony.Gift,ceremony.GiftCount);
                return Deliver(Done(next,$"已与 {spouse.Name} 结婚，婚礼化妆箱已寄到邮箱。输入“进入婚房”可拜访云清。",paid));
            }
            case LocalWeddingAction.Separate:
            {
                // A=5 退婚，A=6 离婚。
                if(couple is null or {Stage:LocalWeddingStage.Offered}||(couple.Stage==LocalWeddingStage.Married)!=(request.A==6))
                    throw Refuse("当前没有可解除的婚约。");
                var next=book with {Couples=book.Couples.Remove(couple)};
                if(request.A==6)
                {
                    long until=now.AddDays(1).ToUnixTimeSeconds();
                    foreach(ushort id in new[]{couple.First,couple.Second})next=next.With(next.Member(id) with {RemarryAt=until,Energy=0,Made=0,Received=0});
                }
                return Done(next,request.A==6?$"已离婚，扣除{LocalWeddingRules.SeparationFee}金币。双方满一天可再订婚。个人心意点保留。":$"已退婚，扣除{LocalWeddingRules.SeparationFee}金币。",Assets(gold:LocalWeddingRules.SeparationFee));
            }
            case LocalWeddingAction.Widow:
                if(couple is null or {Stage:LocalWeddingStage.Offered}||account.Characters.Any(c=>c.Id==couple.Other(self.Id)))throw Refuse("对方角色仍然存在，不能这样解除。");
                return Done(book with {Couples=book.Couples.Remove(couple)},"已结束这段关系，心意点保留。");
            case LocalWeddingAction.Ring:
            {
                var pair=Married();
                byte goal=catalog.Ring(request.Item);
                if(goal==0||goal!=pair.Ring+1)throw Refuse("升级券与当前婚戒阶段不符，升级券已保留。");
                return Done(book.With(pair,pair with {Ring=goal}),"婚戒升级成功，双方婚戒已同步。",Assets([Source(request.Item)]));
            }
            case LocalWeddingAction.Coupon:
            {
                Married();
                int points=catalog.Coupon(request.Item);
                if(points<=0)throw new InvalidDataException("Item is not a wedding point coupon");
                if(member.Points>=LocalWeddingRules.MaxPoints)throw Refuse("心意点已达 999 点上限，道具已保留。");
                var next=member with {Points=Math.Min(LocalWeddingRules.MaxPoints,member.Points+points)};
                return Done(book.With(next),$"心意点 +{next.Points-member.Points}，当前 {next.Points}/999。",Assets([Source(request.Item)]));
            }
            case LocalWeddingAction.Buy:
            {
                var pair=Married();
                var price=catalog.Price((uint)request.A,request.Item)??throw new InvalidDataException("Wedding product is unavailable");
                long points=(long)price.Points*request.Count,gold=price.Gold*request.Count;
                if(request.Count==0||points>member.Points)throw Refuse($"需要 {points} 心意点，当前只有 {member.Points} 点。");
                var next=book.With(member with {Points=member.Points-(int)points});
                if(catalog.Decoration(request.Item))
                {
                    var cabinet=LocalWeddingRules.Store(pair.Cabinet,request.Item,request.Count,out var stored);
                    var decorated=Done(next.With(pair,pair with {Cabinet=cabinet}),null,Assets(gold:gold));
                    return decorated with {Outcome=decorated.Outcome with {Bought=stored}};
                }
                return Done(next,null,Assets(null,[Grant(request.Item,request.Count)],gold));
            }
            case LocalWeddingAction.Discard:return Done(book.With(Married(),LocalWeddingRules.Discard(couple!,request.Slot,request.Item,request.Count)));
            case LocalWeddingAction.Move:
                return Done(book.With(Married(),LocalWeddingRules.Move(couple!,catalog,request.A,request.Slot,request.Item,request.B,request.To)));
            case LocalWeddingAction.Plant:
            {
                var pair=Married();
                uint kind=catalog.Seed(request.Item);
                if(kind==0||pair.Tree is not null)throw Refuse("请先空出花圃，再选择爱情树种子。");
                var tree=new LocalWeddingTree(kind,now.AddDays(catalog.Tree(kind)!.Days).ToUnixTimeSeconds(),0,LocalWeddingRules.Day(now),0);
                return Done(book.With(pair,pair with {Tree=tree}),null,Assets([Source(request.Item)]));
            }
            case LocalWeddingAction.Water:
            {
                var pair=Married();
                var (tree,kind)=Growing(pair);
                if(!kind.Water.TryGetValue(request.Item,out int added))throw Refuse("请选用爱情树专用的水壶。");
                if(tree.Growth>=kind.Full)throw Refuse("爱情树已成熟，请先收获。");
                int used=tree.Day==LocalWeddingRules.Day(now)?tree.Watered:0;
                if(used>=kind.DailyWater)throw Refuse($"爱情树今天已经浇水 {kind.DailyWater} 次。");
                return Done(book.With(pair,pair with {Tree=tree with {Growth=Math.Min(kind.Full,tree.Growth+added),Day=LocalWeddingRules.Day(now),Watered=used+1}}),
                    null,Assets([Source(request.Item)]));
            }
            case LocalWeddingAction.Harvest:
            {
                var pair=Married();
                var (tree,kind)=Growing(pair);
                if(tree.Growth<kind.Full)throw Refuse("爱情树还没成熟，请先浇水。");
                var prize=LocalWeddingRules.Draw(kind.Rewards,(uint)Random.Shared.NextInt64(0,uint.MaxValue));
                var next=Gift(book.With(pair,pair with {Tree=null}),$"tree:{pair.First}:{pair.Second}:{tree.Expires}","爱情树收获礼物",prize.Item,prize.Count);
                var harvested=Deliver(Done(next,"爱情树收获成功，礼物已寄到双方邮箱。"));
                return harvested with {Outcome=harvested.Outcome with {Prize=prize}};
            }
            case LocalWeddingAction.Clear:
                if(Married().Tree is null)throw Refuse("花圃中没有爱情树。");
                return Done(book.With(couple!,couple! with {Tree=null}));
            case LocalWeddingAction.CapsuleMake:
                Married();
                if(member.Energy<LocalWeddingRules.FullEnergy)throw Refuse("请先通关推荐地下城，集满成长能量。");
                if(member.Made>=LocalWeddingRules.MaxCapsules)throw Refuse("已持有 10 个胶囊，请先赠送。");
                return Done(book.With(member with {Energy=0,Made=member.Made+1}));
            case LocalWeddingAction.CapsuleGive:
                var receiver=book.Member(Married().Other(self.Id));
                if(member.Made==0)throw Refuse("请先制作爱情成长胶囊。");
                if(receiver.Received>=LocalWeddingRules.MaxCapsules)throw Refuse("对方已有 10 个待领取的胶囊。");
                return Done(book.With(member with {Made=member.Made-1}).With(receiver with {Received=receiver.Received+1}));
            case LocalWeddingAction.CapsuleTake:
                Married();
                if(member.Received==0)throw Refuse("没有待领取的爱情成长胶囊。");
                return Done(book.With(member with {Received=member.Received-1}),null,Assets(null,[Grant(LocalWeddingRules.Capsule,1)]));
            default:throw new InvalidDataException("Unknown wedding action");
        }

        LocalAssetsSnapshot Pay(int tier)
        {
            var ceremony=catalog.Ceremony(tier)??throw Refuse("没有这种婚礼。");
            if(ceremony.Ticket==0)return Assets(gold:ceremony.Gold);
            var ticket=LocalItemRules.All(assets).FirstOrDefault(i=>i.Location==0&&i.Template.TemplateId==ceremony.Ticket&&!i.Attributes.Locked&&i.Count>=ceremony.TicketCount)
                ??throw Refuse("需要 1 张未锁定的豪华婚礼订制函。");
            return Assets([new(ticket.InstanceId,ceremony.TicketCount,ticket)],gold:ceremony.Gold);
        }
        (LocalWeddingTree Tree,LocalWeddingTreeKind Kind) Growing(LocalWeddingCouple pair)
        {
            var tree=pair.Tree??throw Refuse("花圃中没有爱情树。");
            if(tree.Expires<=now.ToUnixTimeSeconds())throw Refuse("爱情树已过期，请先清理花圃。");
            return (tree,catalog.Tree(tree.Kind)!);
        }
    }
}
