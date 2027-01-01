using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

public sealed record LocalGiftBoxSelection(uint TemplateId,byte Option);
public sealed record LocalGiftBoxAttributeSelection(uint TemplateId,byte Ability);
public sealed record LocalGiftBoxRequestChoices(ImmutableArray<LocalGiftBoxSelection> Items,
    ImmutableArray<LocalGiftBoxAttributeSelection> Attributes);
public sealed record LocalGiftUpgrade(byte Level,uint Weight);
/// <summary>有独立栏位的奖励：护石和符文在列表 46，司南在列表 48。</summary>
public enum LocalGiftDedicated { Talisman,Rune,Compass }
public sealed record LocalGiftBoxReward(uint TemplateId,uint Count,LocalItemTemplate? Template,string? UnavailableReason=null)
{
    public byte AttachType { get; init; }
    public LocalGiftSpecialProduct? SpecialProduct { get; init; }
    public byte? FixedAbility { get; init; }
    public byte? EquipmentGrade { get; init; }
    public byte? Forge { get; init; }
    public ImmutableArray<LocalGiftUpgrade> Upgrades { get; init; }=[];
    public byte? BroadcastUpgrade { get; init; }
    public bool Broadcast { get; init; }
    public LocalWalletChange? Wallet { get; init; }
    public LocalGiftDedicated? Dedicated { get; init; }
    public bool Available=>Template is not null || SpecialProduct is not null || Wallet is not null || Dedicated is not null;
    // 契约开出后直接延长账号特权，不经过背包。
    public bool Contract=>Wallet is null && LocalContractRegistry.TryGet(TemplateId,out _);
}
public sealed record LocalGiftBoxCategory(ImmutableArray<LocalGiftBoxReward> Rewards,ImmutableArray<uint> RequiredItems)
{
    public byte Index { get; init; }
    public byte SubIndex { get; init; }
    public string? UnavailableReason { get; init; }
}
public sealed record LocalGiftBoxRandomEntry(ulong Weight,LocalGiftBoxReward Reward);
public sealed record LocalGiftBoxRandomPool(int DrawCount,ImmutableArray<LocalGiftBoxRandomEntry> Entries)
{
    public ushort UsableJobs { get; init; }=ushort.MaxValue;
    public byte MinimumLevel { get; init; }=1;
    public byte MaximumLevel { get; init; }=byte.MaxValue;
    public byte? GrowType { get; init; }
    public string? UnavailableReason { get; init; }
}
public sealed record LocalGiftBoxMaterial(uint TemplateId,uint Count);
// -1: fixed package, 0: a complete category, positive: exact number of distinct choices.
public sealed record LocalGiftBoxDefinition(LocalItemTemplate Template,int SelectionCount,ImmutableArray<LocalGiftBoxCategory> Categories)
{
    public bool SetEpicExchangeInstanceType { get; init; }
    public bool SetDisjointInstanceType { get; init; }
    public bool SetBanTransportStone { get; init; }
    public bool RandomUse { get; init; }
    public bool BroadcastOnUse { get; init; }
    public ImmutableArray<LocalGiftBoxRandomPool> RandomPools { get; init; }=[];
    public ImmutableArray<LocalGiftBoxMaterial> Materials { get; init; }=[];
    public long? UsableFrom { get; init; }
    public byte MaximumLevel { get; init; }=byte.MaxValue;
    public LocalGiftBoxUsagePolicy? Usage { get; init; }
    public ushort RequestOpcode=>RandomUse || SelectionCount>=0?(ushort)160:(ushort)510;
}
public sealed record LocalGiftBoxPlan(LocalCharacter Character,LocalAssetsSnapshot Assets,ImmutableArray<LocalGiftBoxReward> Rewards)
{
    public ImmutableArray<LocalAssetDebit> Debits { get; init; }=[];
}

public static partial class LocalGiftBoxRules
{
    public static LocalAssetsSnapshot Open(LocalAccountSnapshot account,LocalAssetsSnapshot before,ushort slot,
        ImmutableArray<LocalGiftBoxSelection> selections,LocalGiftBoxDefinition definition,DateTimeOffset now,
        byte categoryIndex=0,byte categorySubIndex=0)
        =>Plan(account,before,slot,selections,definition,now,categoryIndex,categorySubIndex).Assets;

    internal static void ValidateSource(LocalCharacter character,LocalAssetsSnapshot before,LocalItemAsset source,
        LocalGiftBoxDefinition definition,DateTimeOffset now)
    {
        if(source.Attributes.Locked)throw Refusal("礼盒已锁定，请先解锁。");
        if(source.Attributes.ExpiresAt is {} expiry && expiry<=now.ToUnixTimeSeconds())throw Refusal("礼盒已超过使用期限。");
        if(definition.UsableFrom is {} start && start>now.ToUnixTimeSeconds())throw Refusal("礼盒还没有到可以打开的时间。");
        if(character.Level<definition.Template.MinimumLevel)throw Refusal($"角色需要达到{definition.Template.MinimumLevel}级才能打开。");
        if(character.Level>definition.MaximumLevel)throw Refusal($"角色超过{definition.MaximumLevel}级，不能打开。");
        if(character.Job>=16 || (definition.Template.UsableJobs&(1<<character.Job))==0)throw Refusal("当前职业不能打开这个礼盒。");
        if(source.Template.TemplateId!=definition.Template.TemplateId || !LocalItemQuickSlots.OpenInventory(source,before))
            throw new InvalidDataException("Gift box source, expiry or character is unavailable");
    }
    // Message 直接作为公告发给玩家。
    public const string RefusalKey="GiftRefusal";
    public static InvalidDataException Refusal(string message)
    {
        var error=new InvalidDataException(message);error.Data[RefusalKey]=true;return error;
    }
    public const uint EventCeraItem=2681917;
    private const string MissingReward="礼盒里的奖励在当前客户端资源中不存在，礼盒已保留。";
    internal static ImmutableArray<LocalWeiyangCompass> DrawCompasses(LocalCharacter character,LocalAssetsSnapshot before,
        LocalItemAsset box,LocalGiftBoxDefinition definition,DateTimeOffset now,uint count,ImmutableArray<ushort> slots,
        LocalWeiyangData? data=null)
    {
        ValidateSource(character,before,box,definition,now);
        if(!LocalWeiyangCompass.IsGiftBox(definition)||definition.Usage is not null||!definition.Materials.IsEmpty)
            throw new InvalidDataException("Unsupported compass pool");
        if(count==0||count>box.Count)throw new InvalidDataException("Insufficient compass boxes");
        var tickets=ImmutableArray.CreateBuilder<LocalWeiyangCompass>();
        foreach(var pool in EligiblePools(character,definition.RandomPools))
        {
            ulong total=0;foreach(var entry in pool.Entries)total=checked(total+entry.Weight);
            if(total==0)throw new InvalidDataException("Compass pool weight sum is zero");
            for(long draw=0;draw<(long)pool.DrawCount*count;draw++)
            {
                ulong pick=RandomBelow(total);int at=0;
                while(pick>=pool.Entries[at].Weight)pick-=pool.Entries[at++].Weight;
                var reward=pool.Entries[at].Reward;
                for(uint n=0;n<reward.Count;n++)
                {
                    if(tickets.Count>=slots.Length)throw Refusal("司南栏已满，请先整理出空位。");
                    ushort slot=slots[tickets.Count];
                    tickets.Add(data is null?LocalWeiyangCompass.Create(reward.TemplateId,slot,Guid.NewGuid())
                        :LocalWeiyangCompass.Create(reward.TemplateId,slot,Guid.NewGuid(),data.CreateCompass(reward.TemplateId,Random.Shared)));
                }
            }
        }
        return tickets.ToImmutable();
    }

    public static LocalGiftBoxPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,ushort slot,
        ImmutableArray<LocalGiftBoxSelection> selections,LocalGiftBoxDefinition definition,DateTimeOffset now,
        byte categoryIndex=0,byte categorySubIndex=0,ImmutableArray<LocalGiftBoxAttributeSelection> attributes=default,
        Func<ulong,ulong>? random=null,uint openCount=1)
    {
        var source=LocalItemRules.All(before).SingleOrDefault(r=>r.Location==0 && r.Slot==slot)
            ??throw new InvalidDataException("Gift box source slot is empty");
        var character=account.Selected??throw new LocalEntryLeaseException();
        ValidateSource(character,before,source,definition,now);
        if(selections.IsDefault || selections.Length>255 || selections.Any(s=>s is null || s.TemplateId==uint.MaxValue || s.Option!=0)
            || selections.Select(s=>s.TemplateId).Distinct().Count()!=selections.Length
            || !definition.RandomUse && definition.Categories.IsDefaultOrEmpty || definition.SelectionCount is <-1 or >255)
            throw new InvalidDataException("Gift box choices are invalid");
        if(attributes.IsDefault)attributes=[];
        if(attributes.Any(a=>a is null) || attributes.Select(a=>a.TemplateId).Distinct().Count()!=attributes.Length)
            throw new InvalidDataException("Gift box attribute choices are invalid");
        if(openCount!=1)ValidateBatch(source,definition,openCount);
        var usage=PlanUsage(character.Gameplay,definition,now,openCount);
        var debits=MaterialDebits(before,source,definition.Materials,now,definition.Usage?.ConsumeSource??true,openCount);
        ImmutableArray<LocalGiftBoxReward> rewards;
        if(definition.RandomUse)
        {
            if(selections.Length!=0 || attributes.Length!=0)throw new InvalidDataException("Random gift cannot accept client reward choices");
            rewards=Draw(character,definition.RandomPools,now,random,eligible=>
            {
                EnsureRandomCapacity(account,before,debits,eligible,usage.Bonus,now);
            },openCount);
            if(openCount!=1)rewards=MergeBatch(rewards);
        }
        else if(definition.SelectionCount==-1)
        {
            if(selections.Length!=0 || definition.Categories.Length!=1)
                throw new InvalidDataException("Fixed gift box cannot accept choices");
            var category=definition.Categories[0];
            rewards=category.Rewards.Where(r=>r.Available).ToImmutableArray();
        }
        else
        {
            if(selections.Length==0 || definition.SelectionCount>0 && selections.Length!=definition.SelectionCount)
                throw new InvalidDataException("Gift box requires its exact selection count");
            // Native request contains item identities, never client-supplied reward quantities.
            var ids=selections.Select(s=>s.TemplateId).ToHashSet();
            var matching=definition.Categories.Where(c=>c.Index==categoryIndex && c.SubIndex==categorySubIndex
                && !c.Rewards.IsDefaultOrEmpty && !c.RequiredItems.IsDefault
                && c.RequiredItems.All(ids.Contains) && selections.All(s=>c.Rewards.Any(r=>r.TemplateId==s.TemplateId))).ToArray();
            if(matching.Length==0)throw new InvalidDataException("Gift box choices do not belong to one resource category");
            if(matching.Length>1)throw new InvalidDataException("Gift box choices match conflicting resource categories");
            var category=matching[0];
            rewards=definition.SelectionCount==0?category.Rewards:selections.Select(s=>category.Rewards.First(r=>r.TemplateId==s.TemplateId)).ToImmutableArray();
            // 选好的单件奖励不存在时保留礼盒；整类领取则发放其余物品。
            if(definition.SelectionCount==0)rewards=rewards.Where(r=>r.Available).ToImmutableArray();
            if(rewards.Any(r=>!r.Available))throw Refusal("所选奖励在当前客户端资源中不存在，请选择其他奖励。");
        }
        if(rewards.IsDefaultOrEmpty)throw Refusal(MissingReward);
        rewards=rewards.AddRange(usage.Bonus.Where(r=>r.Available));
        if(rewards.Length>4096)throw Refusal("一次打开的奖励过多，请减少数量。");
        if(attributes.Any(a=>!rewards.Any(r=>r.TemplateId==a.TemplateId && r.SpecialProduct?.Template.Kind==LocalSpecialItemKind.Avatar)))
            throw new InvalidDataException("Gift box attribute does not belong to a selected avatar");
        var grants=ImmutableArray.CreateBuilder<LocalAssetGrant>();
        var specials=ImmutableArray.CreateBuilder<LocalSpecialAssetGrant>();
        var wallet=new LocalWalletChange();
        foreach(var reward in rewards)
        {
            if(reward.Dedicated is not null || reward.Contract)continue;
            if(reward.Wallet is {} balance)
            {
                if(!ValidWalletReward(reward,balance))
                    throw new InvalidDataException("Gift virtual reward is not a verified wallet grant");
                wallet=wallet with {Gold=checked(wallet.Gold+balance.Gold),Coin=checked(wallet.Coin+balance.Coin),
                    EventCera=checked(wallet.EventCera+balance.EventCera)};
            }
            else if(reward.SpecialProduct is {} product)
            {
                var bag=LocalSpecialAssetsRules.Bag(product.Template.Kind,account.Selected!.Gameplay.SpecialAssets.AvatarExpansion);
                if(product.Template.TemplateId!=reward.TemplateId || reward.Count==0 || reward.Count>bag.Last-bag.First+1)
                    throw new InvalidDataException("Gift special reward identity or quantity is invalid");
                byte ability=AvatarAbility(reward,product,attributes.FirstOrDefault(a=>a.TemplateId==reward.TemplateId)?.Ability);
                for(uint n=0;n<reward.Count;n++)specials.Add(LocalGiftSpecialRewards.Create(product,ability,now));
            }
            else if(reward.Template is {} template && template.TemplateId==reward.TemplateId)
            {
                if(template.Kind==LocalItemKind.Stackable)grants.Add(Grant(template,reward.Count,now));
                else
                {
                    if(reward.Count is 0 or >56)throw LocalAssetMutations.Full("Gift equipment bag is full",0,9);
                    for(uint n=0;n<reward.Count;n++)
                    {
                        // Grades 5 and 6 request high quality. Keep the 100-client seed format.
                        var grant=Grant(template,1,now,reward.EquipmentGrade is 5 or 6?LocalQualityBoxRules.TopSeed:null);
                        if(definition.SetEpicExchangeInstanceType)
                            grant=grant with {Attributes=grant.Attributes with {EpicExchangeInstance=true}};
                        if(definition.SetDisjointInstanceType || definition.SetBanTransportStone)
                            grant=grant with {Attributes=grant.Attributes with {DisjointRestricted=definition.SetDisjointInstanceType,
                                BanTransportStone=definition.SetBanTransportStone}};
                        byte upgrade=DrawUpgrade(reward,random),forge=reward.Forge??0;
                        if(upgrade!=0 || forge!=0)grant=grant with
                        {
                            Attributes=grant.Attributes with {Reinforcement=upgrade,Forge=forge},
                            Raw119=grant.Raw119.SetItem(10,upgrade).SetItem(0x57,forge)
                        };
                        grants.Add(grant);
                    }
                }
            }
            else
                throw new InvalidDataException(reward.UnavailableReason??"Gift box reward requires unsupported instance details");
        }
        var nextCharacter=character with {Gameplay=specials.Count==0?usage.Profile:LocalSpecialAssetsRules.PlanGrant(usage.Profile,specials.ToImmutable())};
        if(definition.Usage?.ConsumeSource!=false)nextCharacter=LocalTitleItemEvents.Used(nextCharacter,source.Template.TemplateId,openCount);
        var assets=LocalAssetMutations.PlanChange(account,before,debits,grants.ToImmutable(),wallet,nextCharacter:nextCharacter);
        return new(nextCharacter,assets,rewards){Debits=debits};
    }

    // 玩家没有选或选了不合法的属性时，用第一个合法属性。
    private static byte AvatarAbility(LocalGiftBoxReward reward,LocalGiftSpecialProduct product,byte? chosen=null)
    {
        if(product.Template.Kind!=LocalSpecialItemKind.Avatar)return 0;
        bool Legal(byte id)=>product.Abilities.TryGetValue(id,out ushort jobs)&&(jobs&product.Template.UsableJobs)!=0;
        // C160 的 FF 表示“使用默认属性”（[hide booster info] 的整类头像盒）。唯一 0 号
        // 属性保持原映射；多属性头像走无选择路径，落到 FixedAbility/最小合法属性，不再整盒拒绝。
        if(chosen is {} selected)
            chosen=selected==byte.MaxValue
                ?product.Abilities.Count==1&&product.Abilities.ContainsKey(0)?(byte?)0:null
                :LocalGiftSpecialRewards.SelectedAbility(product.Abilities,selected);
        if((chosen??reward.FixedAbility) is {} ability&&Legal(ability))return ability;
        return LocalGiftSpecialRewards.DefaultAbility(product);
    }

    private static byte DrawUpgrade(LocalGiftBoxReward reward,Func<ulong,ulong>? random)
    {
        if(reward.Upgrades.IsEmpty)return 0;
        if(reward.Upgrades.Length>32 || reward.Upgrades.Any(p=>p.Level>31)
            || reward.Upgrades.Select(p=>p.Level).Distinct().Count()!=reward.Upgrades.Length)
            throw new InvalidDataException("Gift upgrade table or equipment is invalid");
        ulong total=0;foreach(var row in reward.Upgrades)total=checked(total+row.Weight);
        if(total==0)throw new InvalidDataException("Gift upgrade weight sum is zero");
        ulong pick=reward.Upgrades.Count(p=>p.Weight>0)==1?0:random?.Invoke(total)??RandomBelow(total);
        if(pick>=total)throw new InvalidDataException("Gift upgrade random source is out of range");
        foreach(var row in reward.Upgrades){if(pick<row.Weight)return row.Level;pick-=row.Weight;}
        throw new InvalidDataException("Gift upgrade draw has no result");
    }

    public static LocalAssetGrant Grant(LocalItemTemplate template,uint count,DateTimeOffset now,uint? qualitySeed=null)
    {
        // 活动截止日期已过的奖励按没有截止日期发放，相对期限仍然有效。
        if(template.ResourceExpiration is {} end && end<=now.ToUnixTimeSeconds())template=template with {ResourceExpiration=null};
        if(!LocalItemRules.ValidTemplate(template) || count==0)
            throw new InvalidDataException("Gift box reward template, quantity or expiry is unavailable");
        var raw=new byte[119];
        byte binding=template.InitialSealed?(byte)1:(byte)0;
        raw[13]=binding;
        long? expires=template.ResourceExpiration;
        if(template.RelativeLifetimeSeconds>0)
        {
            long relative=checked(now.ToUnixTimeSeconds()+template.RelativeLifetimeSeconds);
            expires=expires is {} absolute?Math.Min(absolute,relative):relative;
        }
        if(template.DailyDeletion || template.WeeklyDeletionDay is not null)
        {
            var local=now.ToOffset(TimeSpan.FromHours(8));
            var reset=new DateTimeOffset(local.Year,local.Month,local.Day,6,0,0,local.Offset);
            if(template.DailyDeletion)
            {
                if(reset<=local)reset=reset.AddDays(1);
            }
            else
            {
                reset=reset.AddDays((7+template.WeeklyDeletionDay!.Value-(int)reset.DayOfWeek)%7);
                if(reset<=local)reset=reset.AddDays(7);
            }
            expires=expires is {} absolute?Math.Min(absolute,reset.ToUnixTimeSeconds()):reset.ToUnixTimeSeconds();
        }
        if(template.FatigueTimeMonthlyDeletion)
        {
            // Matched PVF [fatiguetime monthly delete]: even a grant on day1
            // before06:00 expires that morning (490709560's explicit explanation).
            var local=now.ToOffset(TimeSpan.FromHours(8));
            var reset=new DateTimeOffset(local.Year,local.Month,1,6,0,0,local.Offset);
            if(reset<=local)reset=reset.AddMonths(1);
            expires=expires is {} absolute?Math.Min(absolute,reset.ToUnixTimeSeconds()):reset.ToUnixTimeSeconds();
        }
        if(expires is {} deadline && (deadline<=now.ToUnixTimeSeconds() || deadline>int.MaxValue))
            throw new InvalidDataException("Gift lifetime exceeds the native expiration range");
        if(expires is {} expiry)BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(56),checked((int)expiry));
        uint quality=template.Kind==LocalItemKind.Stackable?0u:qualitySeed??(uint)RandomNumberGenerator.GetInt32(1,999999999);
        if(template.Kind!=LocalItemKind.Stackable && quality is 0 or >=999999999)
            throw new InvalidDataException("Gift equipment quality is outside the native range");
        return new(template,count,new(quality,template.MaximumDurability,Binding:binding,ExpiresAt:expires),raw.ToImmutableArray());
    }
    private static bool ValidWalletReward(LocalGiftBoxReward reward,LocalWalletChange wallet)
        =>reward.Count>0 && wallet==(reward.TemplateId switch
        {
            0=>new LocalWalletChange(Gold:reward.Count),1=>new(Coin:reward.Count),EventCeraItem=>new(EventCera:reward.Count),_=>null
        });
}
