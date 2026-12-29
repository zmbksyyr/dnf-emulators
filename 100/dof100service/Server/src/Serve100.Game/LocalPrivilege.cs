using System.Collections.Immutable;

namespace Serve100.Game;

// DNF 优享礼遇（PVF etc/chn_privilegeservice.etc 第 8 季）。账号共享，30 天，有效期内不能重复购买。
// LastDay/DailyClaim 是东八区 06:00 换日的日序号；Claimed 按 5/15/25 天占三位。
// Renter/Main/Buff 记录当日租用角色与两类套装序号（默认 0/-1/-1，换日重置）；
// Renter==0 或 Renter==当前角色时面板末字节“今日可租”为 1。
public sealed record LocalPrivilegeState(long StartedAt=0,long ExpiresAt=0,int LastDay=0,int Days=0,int DailyClaim=0,byte Claimed=0,
    int Renter=0,int Main=-1,int Buff=-1)
{
    public static LocalPrivilegeState Empty {get;}=new();
    public bool Active(DateTimeOffset now)=>StartedAt<=now.ToUnixTimeSeconds()&&now.ToUnixTimeSeconds()<ExpiresAt;
}
public sealed record LocalPrivilegeRentalPlan(int Job,int Index,bool Buff,bool Auto,ImmutableArray<LocalPrivilegeRentalPiece> Pieces)
{
    // 同一笔租赁在提交前会重算两次，装备品质只在生成计划时抽取。
    internal ImmutableArray<uint> QualitySeeds {get;}=Pieces.IsDefaultOrEmpty?[]:
        Pieces.Select(_=>(uint)System.Security.Cryptography.RandomNumberGenerator.GetInt32(1,999999999)).ToImmutableArray();
}
public sealed record LocalPrivilegePlan(LocalAssetsSnapshot Assets,int Tier,DateTimeOffset At,LocalPrivilegeRentalPlan? Rental=null);

public static class LocalPrivilegeRules
{
    public const byte PurchaseType=131; // premiumlist_new.etc 中 490708180 的类型号。
    public const uint Commodity=105879,TemplateId=490708180,Price=4900,Duration=30*86400,Season=8,DungeonBuff=1298;
    public const int TeleportCooldownSeconds=5;
    // 计划类型：Visit 只登记当天登录，Daily 领每日礼盒，0..2 领累计礼盒，Rent 租装备。
    public const int Visit=-2,Daily=-1,Rent=-3;
    public const uint DailyBox=490709062;
    public static ImmutableArray<(int Days,uint Box)> Rewards {get;}=[(5,490708182),(15,490708183),(25,490708184)];
    // chn_privilegeservice.etc 说明中享受技能攻击力、移动速度 +10% 的副本。
    public static bool HasDungeonBuff(uint dungeon)=>dungeon is 100000002 or >=100000176 and <=100000181 or 100000151 or 100002511 or 100002512;
    public static LocalCashOffer Offer {get;}=new(Commodity,TemplateId,1,Price){Premium=new(PurchaseType,Duration,"")};
    public static bool Matches(LocalCashOffer offer)=>offer.Commodity==Commodity&&offer.TemplateId==TemplateId&&offer.Gold==0&&offer.Cera==Price
        &&offer.Premium==Offer.Premium;
    public static int Day(DateTimeOffset now)=>DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(8)).DateTime.AddHours(-6)).DayNumber;
    public static void Validate(LocalPrivilegeState state)
    {
        if(state is null||state.StartedAt<0||state.ExpiresAt<state.StartedAt||state.ExpiresAt>uint.MaxValue
            ||state.LastDay<0||state.Days<0||state.DailyClaim<0||state.Claimed>7
            ||state.Renter<0||state.Renter>ushort.MaxValue||state.Main is < -1 or >255||state.Buff is < -1 or >255)
            throw new InvalidDataException("Privilege service state is invalid");
    }
    public static LocalAccountPremium Extend(LocalAccountPremium before,LocalPremiumOffer offer,DateTimeOffset now)
    {
        if(offer!=Offer.Premium||now.ToUnixTimeSeconds()<=0)throw new InvalidDataException("Privilege service differs from its shop row");
        if(before.Privilege.ExpiresAt>now.ToUnixTimeSeconds())
        {
            var active=new InvalidDataException("Privilege service is still active");active.Data["CashError"]=(ushort)20;throw active;
        }
        long start=now.ToUnixTimeSeconds();
        return before with {Privilege=new(start,start+Duration,Day(now),1)};
    }
    private static LocalPrivilegeState Enter(LocalPrivilegeState state,DateTimeOffset now)
    {
        int day=Day(now);
        return state.LastDay<day?state with {LastDay=day,Days=checked(state.Days+1),Renter=0,Main=-1,Buff=-1}:state;
    }
    public static bool DailyReady(LocalPrivilegeState state,DateTimeOffset now)=>state.Active(now)&&state.DailyClaim<Day(now);
    // N1632 末字节：今日还没有角色租过，或今天就是当前角色租的。
    public static bool RentEligible(LocalPrivilegeState state,int actor,DateTimeOffset now)
        =>state.Active(now)&&(state.Renter==0||state.Renter==actor);
    public static LocalPrivilegePlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,int tier,ILocalItemTemplates templates,
        DateTimeOffset now,LocalPrivilegeRentRequest? rent=null,LocalPrivilegeRentalPlan? rental=null)
    {
        LocalAssetsRules.Validate(before,account);
        if(account.Selected is not {} character)throw new LocalEntryLeaseException();
        // 任何特权操作都先回收已到期的租件；换日（06:00）后旧租件必然到期，顺带完成账号资格清理。
        before=LocalInventoryExpiryRules.Plan(account,before,templates,now);
        if(!before.Premium.Privilege.Active(now))throw new InvalidDataException("Privilege service is not active");
        var state=Enter(before.Premium.Privilege,now);var next=before;
        if(tier==Rent)
        {
            if(rent is null||rental is null)throw new InvalidDataException("Privilege rental request is missing");
            var pieces=rental.Pieces;
            if(rent.Job!=character.Job||rental.Job!=character.Job||rent.Index!=rental.Index||rent.Buff!=rental.Buff)
                throw new InvalidDataException("Privilege rental job differs from the current character");
            if(pieces.IsDefaultOrEmpty||pieces.Length!=12||rental.QualitySeeds.Length!=pieces.Length||pieces.Select(p=>p.Item).Distinct().Count()!=12
                ||pieces.Any(p=>p.Item==0||p.Upgrade<0||p.Upgrade>31||p.Forge>8))
                throw new InvalidDataException("Privilege rental package is invalid");
            if(state.Renter!=0&&state.Renter!=character.Id)
                throw new InvalidDataException("Privilege rental is reserved by another character today");
            bool buff=rent.Buff;int index=rent.Index;
            if(state.Renter==character.Id&&(buff?state.Buff:state.Main)==index)
                throw new InvalidDataException("Privilege rental option is already rented today");
            long end=LocalPrivilegeLeaseRules.End(state,now);
            if(end<=now.ToUnixTimeSeconds())throw new InvalidDataException("Privilege rental has no remaining lease time");
            byte kind=LocalPrivilegeLeaseRules.Kind(buff);
            var old=LocalItemRules.All(before).Where(row=>row.Attributes.PrivilegeLease==kind&&LocalPrivilegeLeaseRules.IsLease(row)).ToArray();
            if(old.Any(row=>row.Attributes.Locked||row.Attributes.NativeLockOverlay||row.Attributes.NativeSortLocked))
                throw new InvalidDataException("Privilege rental source is locked");
            var debits=old.Select(row=>new LocalAssetDebit(row.InstanceId,row.Count)).ToImmutableArray();
            var grants=ImmutableArray.CreateBuilder<LocalAssetGrant>(pieces.Length);
            foreach(var piece in pieces)
            {
                var template=templates.Get(piece.Item)??throw new InvalidDataException("Privilege rental equipment template is unavailable");
                grants.Add(LocalPrivilegeLeaseRules.Grant(template,piece,kind,end,now,rental.QualitySeeds[grants.Count]));
            }
            // 同一天内换同类型 index 时只替换该类型；另一类型保留。Renter==0 的旧档不沿用旧序号。
            bool same=state.Renter==character.Id;
            state=state with {Renter=character.Id,Main=buff?(same?state.Main:-1):index,Buff=buff?index:(same?state.Buff:-1)};
            next=LocalAssetMutations.PlanChange(account,before,debits,grants.ToImmutable(),new());
        }
        else if(tier!=Visit)
        {
            uint box;
            if(tier==Daily)
            {
                if(state.DailyClaim>=Day(now))throw new InvalidDataException("Privilege daily reward is already claimed");
                state=state with {DailyClaim=Day(now)};box=DailyBox;
            }
            else
            {
                if(tier<0||tier>=Rewards.Length)throw new InvalidDataException("Privilege reward is unknown");
                if(state.Days<Rewards[tier].Days)throw new InvalidDataException("Privilege login days are insufficient");
                if((state.Claimed&(1<<tier))!=0)throw new InvalidDataException("Privilege login reward is already claimed");
                state=state with {Claimed=(byte)(state.Claimed|(1<<tier))};box=Rewards[tier].Box;
            }
            var template=templates.Get(box)??throw new InvalidDataException("Privilege reward template is unavailable");
            next=LocalAssetMutations.PlanGrant(account,before,[LocalGiftBoxRules.Grant(template,1,now)]);
        }
        return new(next with {Premium=before.Premium with {Privilege=state}},tier,now,rental);
    }
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalPrivilegePlan plan,ILocalItemTemplates templates)
    {
        var rent=plan.Rental is {} rental?new LocalPrivilegeRentRequest((byte)rental.Job,(byte)rental.Index,rental.Buff,rental.Auto):null;
        if(!LocalItemRules.SameAssets(Plan(account,before,plan.Tier,templates,plan.At,rent,plan.Rental).Assets,plan.Assets))
            throw new InvalidDataException("Privilege reward differs from its complete plan");
    }
}

public sealed record LocalPrivilegeCommand(int Tier,LocalPrivilegeRentRequest? Rent=null):SessionCommand;
public sealed record LocalPrivilegeOutcome(string Status,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,string? Reason=null):IModuleOutcome
{
    // 仅 C1769 成功时返回 12 件租件的背包槽位（按租赁包顺序），供 S1769 逐件回填。
    public ImmutableArray<ushort> Slots {get;init;}=[];
    public ImmutableArray<IModuleState> StateChanges=>Status=="Saved"&&Assets is not null?[Account,Assets]:[];
}
public sealed class LocalPrivilegeExecutor(ILocalAssetsStore store,ILocalItemTemplates templates,ICommandExecutor inner,Func<DateTimeOffset>? clock=null,
    ILocalPrivilegeRentalCatalog? rentals=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalPrivilegeCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Result(string status,string? reason=null)=>new("LocalPrivilege",new LocalPrivilegeOutcome(status,account,assets,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Result("LeaseLost");
        if(account.Phase!=LocalEntryPhase.TownReady||account.Selected is not {} character)return Result("Rejected","Privilege service requires a ready town");
        try
        {
            assets=await store.ReadAssetsAsync(account,token);LocalAssetsRules.Validate(assets,account);
            var now=(clock??(()=>DateTimeOffset.UtcNow))();
            ImmutableArray<LocalPrivilegeRentalPiece> pieces=default;LocalPrivilegeRentalPlan? rental=null;
            if(request.Tier==LocalPrivilegeRules.Rent)
            {
                if(request.Rent is not {} wanted)return Result("Rejected","Privilege rental request is missing");
                if(rentals is null)return Result("Rejected","Privilege rental catalog is unavailable");
                pieces=rentals.Find(wanted.Job,wanted.Index,wanted.Buff);
                if(pieces.IsDefaultOrEmpty)return Result("Rejected",wanted.Buff?"Privilege rental buff option is unavailable":"Privilege rental option is unavailable");
                rental=new(wanted.Job,wanted.Index,wanted.Buff,wanted.Auto,pieces);
            }
            var plan=LocalPrivilegeRules.Plan(account,assets,request.Tier,templates,now,request.Rent,rental);
            if(LocalItemRules.SameAssets(assets,plan.Assets))return Result("Current");
            var write=await store.PreparePrivilegeAsync(account,assets,plan,templates,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,character,plan.Assets);
                ImmutableArray<ushort> slots=[];
                if(request.Tier==LocalPrivilegeRules.Rent)
                    slots=LocalPrivilegeLeaseRules.Slots(assets,write.ProposedAssets,pieces,LocalPrivilegeLeaseRules.Kind(request.Rent!.Buff));
                var success=new CommandEffect("LocalPrivilege",new LocalPrivilegeOutcome("Saved",write.ProposedAccount,write.ProposedAssets){Slots=slots});
                return new("LocalPrivilege",Prepared:new LocalDungeonPreparedEffect(write,success,Result("PersistenceFailure","Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Result("LeaseLost");}
        catch(LocalEntryPersistenceException ex){return Result("PersistenceFailure",ex.Phase);}
        catch(InvalidDataException ex){return Result("Rejected",ex.Message);}
    }
}
