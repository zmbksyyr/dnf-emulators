using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

public sealed record LocalGiftBoxSelection(uint TemplateId,byte Option);
public sealed record LocalGiftBoxAttributeSelection(uint TemplateId,byte Ability);
public sealed record LocalGiftBoxRequestChoices(ImmutableArray<LocalGiftBoxSelection> Items,
    ImmutableArray<LocalGiftBoxAttributeSelection> Attributes);
public sealed record LocalGiftUpgrade(byte Level,uint Weight);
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

    public void ValidateEquipmentModifiers()
    {
        if(Upgrades.IsDefault)throw new InvalidDataException("Gift upgrade table is uninitialized");
        if(EquipmentGrade is null && Forge is null && Upgrades.IsEmpty && BroadcastUpgrade is null)return;
        if(Template is null || Template.TemplateId!=TemplateId || !LocalItemRules.ValidTemplate(Template)
            || UnavailableReason is not null || SpecialProduct is not null || Wallet is not null)
            throw new InvalidDataException("Gift equipment modifiers require a complete item template");
        // Some selection tables list stackable orbs under [equipment]. Their grade is a
        // category label. They have no equipment core to hold upgrades or a quality seed.
        if(Template.Kind==LocalItemKind.Stackable)
        {
            if(EquipmentGrade is 3 or 4 && Forge is null && Upgrades.IsEmpty && BroadcastUpgrade is null)return;
            throw new InvalidDataException("Gift stackable has incompatible equipment modifiers");
        }
        if(EquipmentGrade is <4 or >6 || Forge is >8 || Forge is >0 && Template.Kind!=LocalItemKind.Weapon
            || BroadcastUpgrade is >31 || BroadcastUpgrade is not null && Upgrades.IsEmpty)
            throw new InvalidDataException("Gift equipment grade, forge or broadcast threshold is invalid");
        if((!Upgrades.IsEmpty || Forge is >0) && !Template.PvfGiftItem
            && Template.Kind!=LocalItemKind.Weapon && !Template.WornSlotIsNative)
            throw new InvalidDataException("Gift upgrade requires equipment with a supported native core");
    }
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
        // Reopened event shops deliver a permanent stack. Compare the same PVF
        // chooser without its archived date, leaving the saved instance untouched.
        var expected=definition.Template;
        if(!definition.RandomUse && definition.SelectionCount>0 && source.Attributes.ExpiresAt is null
            && source.Template is {PvfGiftItem:false,ResourceExpiration:null}
            && expected is {PvfGiftItem:true,ResourceExpiration:int.MaxValue,RelativeLifetimeSeconds:0,
                DailyDeletion:false,WeeklyDeletionDay:null,FatigueTimeMonthlyDeletion:false})
            expected=expected with {PvfGiftItem=false,ResourceExpiration=null};
        if(!LocalItemRules.SameBoxSourceTemplate(source.Template,expected) || source.Attributes.Locked || !LocalItemRules.OrdinaryNew(source)
            || source.Attributes.ExpiresAt is {} expiry && expiry<=now.ToUnixTimeSeconds()
            || definition.UsableFrom is {} start && start>now.ToUnixTimeSeconds()
            || character.Level<source.Template.MinimumLevel || character.Level>definition.MaximumLevel
            || character.Job>=16 || (source.Template.UsableJobs&(1<<character.Job))==0
            || !LocalItemQuickSlots.OpenInventory(source,before))
            throw new InvalidDataException("Gift box source, expiry or character is unavailable");
    }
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
                    if(tickets.Count>=slots.Length)throw new InvalidDataException("Compass inventory is full");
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
        if(attributes.Any(a=>a is null || a.Ability==255) || attributes.Select(a=>a.TemplateId).Distinct().Count()!=attributes.Length)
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
                RequireRestrictedEquipment(definition,eligible.SelectMany(p=>p.Entries.Where(e=>e.Weight>0).Select(e=>e.Reward)).Concat(usage.Bonus));
                EnsureRandomCapacity(account,before,debits,eligible,usage.Bonus,now);
            },openCount);
            if(openCount!=1)rewards=MergeBatch(rewards);
        }
        else if(definition.SelectionCount==-1)
        {
            if(selections.Length!=0 || definition.Categories.Length!=1)
                throw new InvalidDataException("Fixed gift box cannot accept choices");
            var category=definition.Categories[0];
            if(category.UnavailableReason is {} reason)throw new InvalidDataException(reason);
            rewards=category.Rewards;
        }
        else
        {
            if(selections.Length==0 || definition.SelectionCount>0 && selections.Length!=definition.SelectionCount)
                throw new InvalidDataException("Gift box requires its exact selection count");
            // Native request contains item identities, never client-supplied reward quantities.
            var ids=selections.Select(s=>s.TemplateId).ToHashSet();
            var matching=definition.Categories.Where(c=>c.Index==categoryIndex && c.SubIndex==categorySubIndex
                && !c.Rewards.IsDefaultOrEmpty && !c.RequiredItems.IsDefault
                && c.RequiredItems.All(ids.Contains) && selections.All(s=>c.Rewards.Any(r=>r.TemplateId==s.TemplateId))
                && (definition.SelectionCount!=0 || c.Rewards.Length==ids.Count)).ToArray();
            if(matching.Length==0)throw new InvalidDataException("Gift box choices do not belong to one resource category");
            var category=matching[0];
            if(category.UnavailableReason is {} reason)throw new InvalidDataException(reason);
            rewards=selections.Select(s=>category.Rewards.Single(r=>r.TemplateId==s.TemplateId)).ToImmutableArray();
            if(matching.Skip(1).Any(c=>c.UnavailableReason is not null || rewards.Any(r=>
                c.Rewards.Single(other=>other.TemplateId==r.TemplateId)!=r)))
                throw new InvalidDataException("Gift box choices are ambiguous across resource categories");
        }
        rewards=rewards.AddRange(usage.Bonus);
        if(rewards.IsDefaultOrEmpty || rewards.Length>4096)
            throw new InvalidDataException("Gift box complete rewards are unavailable");
        if(attributes.Any(a=>!rewards.Any(r=>r.TemplateId==a.TemplateId && r.SpecialProduct?.Template.Kind==LocalSpecialItemKind.Avatar)))
            throw new InvalidDataException("Gift box attribute does not belong to a selected avatar");
        if(definition.SetEpicExchangeInstanceType && (definition.RandomUse || definition.SelectionCount<0
            || rewards.Any(r=>r.Template is not {Kind:LocalItemKind.Weapon or LocalItemKind.Equipment}
                || r.SpecialProduct is not null || r.Wallet is not null)))
            throw new InvalidDataException("Epic exchange gift requires ordinary selected equipment");
        RequireRestrictedEquipment(definition,rewards);
        var grants=ImmutableArray.CreateBuilder<LocalAssetGrant>();
        var specials=ImmutableArray.CreateBuilder<LocalSpecialAssetGrant>();
        var wallet=new LocalWalletChange();
        foreach(var reward in rewards)
        {
            reward.ValidateEquipmentModifiers();
            if(reward.Wallet is {} balance)
            {
                if(!ValidWalletReward(reward,balance))
                    throw new InvalidDataException("Gift virtual reward is not a verified wallet grant");
                wallet=wallet with {Gold=checked(wallet.Gold+balance.Gold),Coin=checked(wallet.Coin+balance.Coin)};
            }
            else if(reward.SpecialProduct is {} product)
            {
                var bag=LocalSpecialAssetsRules.Bag(product.Template.Kind,account.Selected!.Gameplay.SpecialAssets.AvatarExpansion);
                if(product.Template.TemplateId!=reward.TemplateId || reward.Count==0 || reward.Count>bag.Last-bag.First+1)
                    throw new InvalidDataException("Gift special reward identity or quantity is invalid");
                byte ability=reward.FixedAbility??attributes.SingleOrDefault(a=>a.TemplateId==reward.TemplateId)?.Ability
                    ??(product.Abilities.Count==1?product.Abilities.Keys.Single():(byte)255);
                if(product.Template.Kind!=LocalSpecialItemKind.Avatar)ability=0;
                for(uint n=0;n<reward.Count;n++)specials.Add(LocalGiftSpecialRewards.Create(product,ability,now));
            }
            else if(reward.Template is {} template && template.TemplateId==reward.TemplateId)
            {
                if(template.Kind==LocalItemKind.Stackable)grants.Add(Grant(template,reward.Count,now));
                else
                {
                    if(reward.Count is 0 or >56)throw new InvalidDataException("Gift equipment quantity exceeds the bag capacity");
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

    private static void RequireRestrictedEquipment(LocalGiftBoxDefinition definition,IEnumerable<LocalGiftBoxReward> rewards)
    {
        if((definition.SetDisjointInstanceType || definition.SetBanTransportStone)
            && rewards.Any(r=>r.Template is not {Kind:LocalItemKind.Weapon or LocalItemKind.Equipment}
                || !LocalItemRules.ValidTemplate(r.Template)
                || r.SpecialProduct is not null || r.Wallet is not null || r.UnavailableReason is not null))
            throw new InvalidDataException("Gift instance restrictions require complete ordinary equipment rewards");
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
        if(!LocalItemRules.ValidTemplate(template) || count==0 || template.ResourceExpiration is {} end && end<=now.ToUnixTimeSeconds())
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
        =>reward.Count>0 && wallet.Cera==0 && (reward.TemplateId==0 && wallet.Gold==reward.Count && wallet.Coin==0
            || reward.TemplateId==1 && wallet.Coin==reward.Count && wallet.Gold==0);
}
