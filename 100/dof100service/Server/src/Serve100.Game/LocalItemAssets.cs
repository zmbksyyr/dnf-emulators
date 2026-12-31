using System.Collections.Immutable;
using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Text.Json.Nodes;

namespace Serve100.Game;

public enum LocalItemKind { Weapon, Equipment, Stackable }
public sealed record LocalItemTemplate(uint TemplateId,LocalItemKind Kind,ushort FirstBagSlot,ushort LastBagSlot,
    ushort WornSlot,uint StackLimit,ushort MaximumDurability,byte MinimumLevel,ushort UsableJobs,string ResourceHash)
{
    // Existing first-wave Equipment rows used unverified internal slots. Never reinterpret them on load.
    private readonly bool _wornSlotIsNative;
    public bool WornSlotIsNative
    {
        get=>_wornSlotIsNative;
        // Weapon slot12 has its own confirmed rule; this flag only distinguishes Equipment history.
        init=>_wornSlotIsNative=Kind==LocalItemKind.Weapon?false:value;
    }
    // Acquisition of an intact PVF account-bound cash box; opening is a separate operation.
    public bool CashPackage { get; init; }
    public bool CashPackageReward { get; init; }
    // Explicit plain PVF gift/consumable acquisition; use effects have their own commands.
    public bool PvfGiftItem { get; init; }
    // PVF [trade limit] 1 [account]. The instance records whether that trade occurred.
    public bool AccountAfterFirstTrade { get; init; }
    // PVF monster-card stackables use the ordinary material-expert-job bag
    // core, but their acquisition is driven by independent-drop-card.etc.
    public bool MonsterCard { get; init; }
    // 仅在从已校验的卡片附魔表生成有等级的卡片或宝珠时记录。普通物品和旧模板保持原样。
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public byte EnchantStageLimit { get; init; }
    public bool InitialSealed { get; init; }
    // 魔改：无视 PVF 写死的截止日期（礼包/限时道具过期后仍可买、可用）。保留“有期限”的语义，
    // 截止时间统一推到客户端能表示的上限 int.MaxValue（2038-01-19）。
    public long? ResourceExpiration { get; init => field = value is >0 and <=int.MaxValue ? int.MaxValue : value; }
    // Event collection44 and account common inventory45 are fixed, nonordinary containers.
    public bool FateCollection { get; init; }
    public bool AccountCommonInventory { get; init; }
    public bool PetConsumable { get; init; }
    // Energy items must never be repaired as ordinary equipment.
    public bool CharmEnergy { get; init; }
    public LocalWeaponQualification WeaponQualification { get; init; } = LocalWeaponQualification.Unknown;
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? MythologyHash {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public byte MythologyOptions {get;init;}
    public uint RelativeLifetimeSeconds { get; init; }
    public bool DailyDeletion { get; init; }
    public byte? WeeklyDeletionDay { get; init; }
    public bool FatigueTimeMonthlyDeletion { get; init; }
}
public sealed record LocalItemAttributes(uint QualitySeed,ushort Durability,byte Reinforcement=0,byte Forge=0,
    byte AmplificationType=0,ushort AmplificationValue=0,uint Enchantment=0,byte Binding=0,long? ExpiresAt=null,bool Locked=false)
{
    // Read-only overlays from native_item_protection. NativeLockOverlay only
    // marks a lock added on top of a previously clear cargo_locked flag.
    [System.Text.Json.Serialization.JsonIgnore] public bool NativeLockOverlay {get;init;}
    [System.Text.Json.Serialization.JsonIgnore] public bool NativeSortLocked {get;init;}
    [System.Text.Json.Serialization.JsonIgnore] public bool PinnedForSort=>Locked||NativeSortLocked;
    // 同一把武器冲 +11、+12 的失败次数。降级后各自保留，成功才清对应档。
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public byte Reinforce11 {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public byte Reinforce12 {get;init;}
    public byte EnchantUpgradeCount {get;init;}
    // 原生交易次数位于 Core120，超出 Raw119。按实例持久化，与封装标志 Core13 分开。
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool AccountBoundByTrade {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool EpicExchangeInstance {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool DisjointRestricted {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool BanTransportStone {get;init;}
    // 优享礼遇装备租赁：0 非租件，9 主套，10 增益套。到期回收只认这个服务端标记与三条限制。
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public byte PrivilegeLease {get;init;}
    // Using the receiver as material later can lift only the inheritance restriction.
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool InheritedTransportRestriction {get;init;}
    // Opt in only complete new acquisition. Existing opaque attributes may
    // share these bits and must not be reinterpreted or rewritten on load.
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool InitialAmplification {get;init;}
    // Hidden ability type/value are saved facts. Native inventory/ground
    // getters expose only the unidentified sentinel, never the hidden roll.
    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasUnidentifiedAmplification=>AmplificationType==0x80||InitialAmplification&&(AmplificationType&0x80)!=0;
    [System.Text.Json.Serialization.JsonIgnore]
    public byte VisibleAmplificationType=>InitialAmplification?LocalItemAmplificationRules.VisibleType(AmplificationType):AmplificationType;
    [System.Text.Json.Serialization.JsonIgnore]
    public ushort VisibleAmplificationValue=>InitialAmplification?LocalItemAmplificationRules.VisibleValue(AmplificationType,AmplificationValue):AmplificationValue;
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalMagicSealState? MagicSeal { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalMythologyState? Mythology {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public uint ChangeAbility {get;init;}
    // 随机技能称号词条：低 16 位是 randomtitleenchant 表号，高 16 位是表内序号。与卡片附魔互斥。
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public uint RandomTitleEnchant {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public uint PendingChangeAbility {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public uint Amalgamation {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public ulong FusionGrades {get;init;}
    // 与宿主实例一起保存原材料，分离时返还原始品质、耐久和打造信息。
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? FusionSource {get;init;}
}
public sealed record LocalItemAsset(Guid InstanceId,LocalItemTemplate Template,uint Count,byte Location,ushort Slot,
    LocalItemAttributes Attributes,ImmutableArray<byte> Raw119,ImmutableArray<byte> Detail);
public sealed record LocalAssetGrant(LocalItemTemplate Template,uint Count,LocalItemAttributes Attributes,
    ImmutableArray<byte> Raw119=default,ImmutableArray<byte> Detail=default,Guid PreserveIdentity=default);
public sealed record LocalAssetDebit(Guid InstanceId,uint Count,LocalItemAsset? Expected=null);
public sealed record LocalWalletChange(long Gold=0,long Coin=0,long Cera=0,long EventCera=0);
// Each business supplies its own stable source identity and full input/result, never a frame sequence.
public sealed partial record LocalRewardReceipt(string Key,string Input,string Result,long Revision=0)
{
    // Declared in this order because the order is part of the stored JSON.
    public string Key {get;init;}=Key;
    public string Input {get=>Text.Input;init=>_text=new PlainText(value,Text.Result);}
    public string Result {get=>Text.Result;init=>_text=new PlainText(Text.Input,value);}
    public long Revision {get;init;}=Revision;
    private readonly ImmutableArray<LocalAssetGrantResult> _grants=[];
    public ImmutableArray<LocalAssetGrantResult> Grants {get=>_stored is null?_grants:Resolved.Grants;init=>_grants=value;}
    // Metadata receipts attest to an already persisted fact. They must never
    // inherit the asset grants of the gameplay receipt committed alongside
    // them. This property is intentionally ignored by JSON serialization.
    [System.Text.Json.Serialization.JsonIgnore]
    public bool MetadataOnly => Result=="observed"
        && Key.StartsWith("dungeon-first-hunt:v1:",StringComparison.Ordinal);
    // Opt-in complete special acquisition proof. Pending identities are replaced
    // only by the shared asset transaction; old receipts retain their JSON shape.
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public ImmutableArray<LocalSpecialAsset> SpecialGrants {get=>_stored is null?_specialGrants:Resolved.SpecialGrants;init=>_specialGrants=value;}
    private readonly ImmutableArray<LocalSpecialAsset> _specialGrants;
}
public sealed record LocalAssetGrantResult(Guid InstanceId,uint TemplateId,byte Location,ushort Slot,uint Granted);

public static class LocalItemRules
{
    private static readonly System.Buffers.SearchValues<char> HexDigits=System.Buffers.SearchValues.Create("0123456789ABCDEFabcdef");
    public const byte PetConsumableLocation=7;
    public const ushort FirstPetConsumableSlot=216,LastPetConsumableSlot=271;
    public static byte BagLocation(LocalItemTemplate template)=>LocalMedalInventory.Dedicated(template)?LocalMedalInventory.Location:template.PetConsumable?PetConsumableLocation:(byte)0;
    public static ushort BagFirstSlot(LocalItemTemplate template)=>LocalMedalInventory.IsMedal(template)?LocalMedalInventory.FirstSlot:
        LocalMedalInventory.IsGem(template)?LocalMedalInventory.FirstGemSlot:template.FirstBagSlot;
    public const byte CommonInventoryLocation=45;
    public const ushort CommonInventorySlotCount=50;
    public const uint CommonInventoryMaximumCount=int.MaxValue;
    public static bool SharedLocation(byte location)=>location is 12 or 44 or CommonInventoryLocation;
    // 发放物品的落点。账号公共栏物品只能放在公共栏，其余按各自背包页。
    public static byte GrantLocation(LocalItemTemplate template)=>template.AccountCommonInventory?CommonInventoryLocation:BagLocation(template);
    public static ushort GrantFirstSlot(LocalItemTemplate template)=>template.AccountCommonInventory?(ushort)0:BagFirstSlot(template);
    public static ushort GrantLastSlot(LocalItemTemplate template,LocalAssetsSnapshot assets)
        =>template.AccountCommonInventory?(ushort)(CommonInventorySlotCount-1):BagLastSlot(template,assets);
    public static uint StackCapacity(LocalItemTemplate template)=>template.AccountCommonInventory
        ?Math.Min(template.StackLimit,CommonInventoryMaximumCount):template.StackLimit;
    public static ushort BagLastSlot(LocalItemTemplate template,LocalAssetsSnapshot assets)
        =>LocalMedalInventory.IsMedal(template)?LocalMedalInventory.LastSlot:LocalMedalInventory.IsGem(template)?LocalMedalInventory.LastGemSlot:
            template.PetConsumable?LastPetConsumableSlot:LocalEmblemRules.IsEmblem(template)?(ushort)360:checked((ushort)Math.Min(template.LastBagSlot,template.FirstBagSlot+31+assets.BagExpansion));
    public static ushort BagLastSlot(LocalItemAsset row,LocalAssetsSnapshot assets)=>LocalSharedMaterialRules.IsShared(row)?row.Slot:BagLastSlot(row.Template,assets);
    public static readonly ImmutableArray<ushort> OrdinaryWearSlots=[12,13,14,15,16,17,18,19,20,21,22,23,25,32];
    public static bool WearSlot(LocalItemAsset item)=>item.Template.Kind==LocalItemKind.Weapon
        ?item.Slot==12||item.Slot==LocalOffhandWeaponRules.Slot&&LocalOffhandWeaponRules.LightSword(item.Template):
        item.Template.Kind==LocalItemKind.Equipment && item.Template.WornSlotIsNative && item.Slot==item.Template.WornSlot
            && item.Slot!=12 && OrdinaryWearSlots.Contains(item.Slot);
    public static bool ValidTemplate(LocalItemTemplate t)=>t.TemplateId is >0 and <uint.MaxValue
        && Enum.IsDefined(t.Kind) && t.FirstBagSlot<=t.LastBagSlot && t.FirstBagSlot>=3 && (t.LastBagSlot<=344||LocalEmblemRules.IsEmblem(t))
        && t.StackLimit>0 && t.MinimumLevel>0 && t.UsableJobs>0 && t.ResourceHash is {Length:64} && !t.ResourceHash.AsSpan().ContainsAnyExcept(HexDigits)
        && (!(t.CashPackage || t.CashPackageReward) || t.Kind==LocalItemKind.Stackable && t.ResourceExpiration is >0 and <=int.MaxValue)
        && (!t.PvfGiftItem || t.ResourceExpiration is null or >0 and <=int.MaxValue)
        && (!t.AccountAfterFirstTrade || t.PvfGiftItem)
        && (!t.InitialSealed || t.PvfGiftItem)
        && (t.RelativeLifetimeSeconds==0 || t.PvfGiftItem && t.RelativeLifetimeSeconds<=int.MaxValue)
        && (!t.DailyDeletion || t.PvfGiftItem)
        && (!t.FatigueTimeMonthlyDeletion || t.PvfGiftItem && t.Kind==LocalItemKind.Stackable && !t.DailyDeletion && t.WeeklyDeletionDay is null)
        && (t.WeeklyDeletionDay is null || t.PvfGiftItem && t.WeeklyDeletionDay<=6)
        && (t.CashPackage || t.CashPackageReward || t.PvfGiftItem || t.ResourceExpiration is null)
        && t.WeaponQualification is {Valid:true} && (t.Kind==LocalItemKind.Weapon || t.WeaponQualification.Jobs.IsEmpty)
        && (t.MythologyHash is null?t.MythologyOptions==0:t.Kind==LocalItemKind.Equipment&&t.MinimumLevel==100
            &&t.MythologyOptions is 3 or 4&&t.MythologyHash.Length==64&&!t.MythologyHash.AsSpan().ContainsAnyExcept(HexDigits))
        && (t.Kind!=LocalItemKind.Weapon || !t.WornSlotIsNative)
        && (!t.FateCollection || t.Kind==LocalItemKind.Stackable && t.StackLimit==1)
        && (!t.AccountCommonInventory || t.Kind==LocalItemKind.Stackable && !t.FateCollection)
        && (!t.PetConsumable || t.Kind==LocalItemKind.Stackable && !t.AccountCommonInventory && !t.FateCollection
            && t.FirstBagSlot==FirstPetConsumableSlot && t.LastBagSlot==LastPetConsumableSlot)
        && (t.Kind==LocalItemKind.Stackable ? t.WornSlot==ushort.MaxValue && t.MaximumDurability==0
            : t.StackLimit==1 && t.WornSlot is >=12 and <=37);
    public static bool Position(LocalItemAsset item,LocalAssetsSnapshot assets)=>item.Template.FateCollection
        ?item.Location==44 && item.Slot<24 && item.Count==1
        :item.Template.AccountCommonInventory
        ?item.Location==CommonInventoryLocation && item.Slot<CommonInventorySlotCount && item.Count<=CommonInventoryMaximumCount
        :item.Template.PetConsumable
        ?item.Location==PetConsumableLocation && item.Slot is >=FirstPetConsumableSlot and <=LastPetConsumableSlot
        :item.Location switch
    {
        0=>LocalSharedMaterialRules.IsShared(item)?item.Template.Kind==LocalItemKind.Stackable:LocalItemQuickSlots.InventorySlot(item.Template,item.Slot),
        2=>item.Slot<assets.PersonalCargoCapacity,
        12=>item.Slot<assets.AccountCargoCapacity,
        3=>WearSlot(item),
        LocalMedalInventory.Location=>LocalMedalInventory.Slot(item.Template,item.Slot),
        _=>false
    };
    // 存档模板记录取得时的规则，资源解析方式变化后内容可能不同；同一个物品编号就是同一件道具。
    public static bool SameBoxSourceTemplate(LocalItemTemplate saved,LocalItemTemplate prepared)
        =>saved.TemplateId==prepared.TemplateId&&saved.Kind==prepared.Kind;
    public static bool SameAcquisitionWeekday(LocalItemTemplate saved,LocalItemTemplate prepared)
        =>saved.WeeklyDeletionDay==prepared.WeeklyDeletionDay
            ||saved.WeeklyDeletionDay==4&&prepared.WeeklyDeletionDay==0
                &&saved.PvfGiftItem&&prepared.PvfGiftItem&&saved.Kind==LocalItemKind.Stackable&&prepared.Kind==LocalItemKind.Stackable
                &&saved.TemplateId==prepared.TemplateId&&saved.ResourceHash==prepared.ResourceHash
                &&saved.ResourceHash is {Length:64};
    public static bool Same(LocalItemAsset a,LocalItemAsset b)=>a.InstanceId==b.InstanceId && a.Template==b.Template
        && a.Count==b.Count && a.Location==b.Location && a.Slot==b.Slot && a.Attributes==b.Attributes
        && Bytes(a.Raw119,b.Raw119) && Bytes(a.Detail,b.Detail);
    // A position pin stays on the receiving instance. It is not a property of the stack contents.
    internal static bool StackAttributes(LocalItemAttributes a,LocalItemAttributes b)
        =>(a.NativeSortLocked==b.NativeSortLocked?a:a with {NativeSortLocked=b.NativeSortLocked})==b;
    public static bool Stack(LocalItemAsset a,LocalItemAsset b)=>a.Template.Kind==LocalItemKind.Stackable
        && a.Attributes.EnchantUpgradeCount==0
        && (LocalSharedMaterialRules.TrySlot(a.Template.TemplateId,out _)?LocalSharedMaterialRules.Stack(a,b)
            :a.Template==b.Template && StackAttributes(a.Attributes,b.Attributes) && a.Raw119.Length==119 && b.Raw119.Length==119
                && a.Raw119.AsSpan()[10..].SequenceEqual(b.Raw119.AsSpan()[10..]) && Bytes(a.Detail,b.Detail));
    public static bool Bytes(ImmutableArray<byte> a,ImmutableArray<byte> b)=>(a.IsDefault?[]:a).AsSpan().SequenceEqual((b.IsDefault?[]:b).AsSpan());
    public static void Validate(LocalItemAsset item,LocalAssetsSnapshot assets,bool pending=false)
    {
        LocalMythologyRules.Validate(item);
        LocalMagicSealRules.ValidateState(item);
        // Legacy visible-only 0x80 cores remain untouched. A complete hidden
        // result introduced by acquisition must agree with its visible core.
        if(item.Attributes.InitialAmplification
            &&(item.Attributes.AmplificationType==0||!LocalItemAmplificationRules.Complete(item.Attributes.AmplificationType,item.Attributes.AmplificationValue)
                ||item.Template.Kind==LocalItemKind.Stackable||item.Raw119.IsDefault||item.Raw119.Length!=119
                ||item.Raw119[19]!=item.Attributes.VisibleAmplificationType
                ||BinaryPrimitives.ReadUInt16LittleEndian(item.Raw119.AsSpan(20,2))!=item.Attributes.VisibleAmplificationValue))
            throw new InvalidDataException("Hidden amplification lacks its complete saved result or visible sentinel");
        if((!pending && item.InstanceId==Guid.Empty) || !ValidTemplate(item.Template) || item.Count==0 || item.Count>StackCapacity(item.Template)
            || !Position(item,assets) || item.Raw119.IsDefault || item.Raw119.Length!=119 || item.Detail.IsDefault
            || item.Detail.Length>65536 || item.Attributes.Durability>item.Template.MaximumDurability
            || item.Template.Kind!=LocalItemKind.Stackable && (item.Count!=1 || item.Attributes.QualitySeed is 0 or >=999999999))
            throw new InvalidDataException("Invalid asset identity, core, detail, quantity or container");
    }
    private static LocalItemTemplate CanonicalWeaponTemplate(LocalEquippedWeapon weapon)=>new(weapon.TemplateId,LocalItemKind.Weapon,
        9,64,12,1,weapon.MaximumDurability,weapon.MinimumLevel,weapon.UsableJobs,weapon.ResourceHash){WeaponQualification=weapon.Qualification};
    internal static void ValidateFrozenWeaponTemplate(LocalWeaponAsset row)
    {
        if(row.FrozenTemplate is {} template && (!ValidTemplate(template) || template.Kind!=LocalItemKind.Weapon
            || template.TemplateId!=row.Weapon.TemplateId || template.FirstBagSlot!=9 || template.LastBagSlot!=64
            || template.WornSlot!=12 || template.StackLimit!=1 || template.MaximumDurability!=row.Weapon.MaximumDurability
            || template.MinimumLevel!=row.Weapon.MinimumLevel || template.UsableJobs!=row.Weapon.UsableJobs
            || template.ResourceHash!=row.Weapon.ResourceHash || !template.WeaponQualification.Equals(row.Weapon.Qualification)))
            throw new InvalidDataException("Frozen weapon template conflicts with saved weapon columns");
    }
    public static LocalItemAsset FromWeapon(LocalWeaponAsset row)
    {
        ValidateFrozenWeaponTemplate(row);
        var template=row.FrozenTemplate??CanonicalWeaponTemplate(row.Weapon);
        return new(row.Weapon.InstanceId,template,
        1,row.Location,row.Slot,row.Attributes??new(row.Weapon.QualitySeed,row.Weapon.Durability,
            row.Raw119.Length==119?row.Raw119[10]:(byte)0,row.Raw119.Length==119?row.Raw119[0x57]:(byte)0,
            row.Raw119.Length==119?row.Raw119[19]:(byte)0,row.Raw119.Length==119?BinaryPrimitives.ReadUInt16LittleEndian(row.Raw119.AsSpan(20,2)):(ushort)0,
            Binding:row.Raw119.Length==119?row.Raw119[13]:(byte)0),row.Raw119,row.Detail.IsDefault?[]:row.Detail);
    }
    public static LocalWeaponAsset ToWeapon(LocalItemAsset row)
    {
        var weapon=new LocalEquippedWeapon(row.InstanceId,row.Template.TemplateId,row.Attributes.QualitySeed,row.Attributes.Durability,
            row.Template.MaximumDurability,row.Template.MinimumLevel,row.Template.UsableJobs,row.Template.ResourceHash){Qualification=row.Template.WeaponQualification};
        var result=new LocalWeaponAsset(weapon,row.Location,row.Slot,row.Raw119,row.Attributes,row.Detail)
            {FrozenTemplate=row.Template==CanonicalWeaponTemplate(weapon)?null:row.Template};
        // The redundant typed columns remain an invariant of the legacy weapon table.
        _=FromWeapon(result);return result;
    }
    public static ImmutableArray<LocalItemAsset> All(LocalAssetsSnapshot assets)
    {
        if(assets.Weapons.IsEmpty)return assets.Items;
        var all=ImmutableArray.CreateBuilder<LocalItemAsset>(checked(assets.Weapons.Length+assets.Items.Length));
        foreach(var weapon in assets.Weapons)all.Add(FromWeapon(weapon));
        all.AddRange(assets.Items);
        return all.MoveToImmutable();
    }
    public static LocalAssetsSnapshot WithItems(LocalAssetsSnapshot assets,IEnumerable<LocalItemAsset> rows)
    {
        var all=rows.ToArray();return assets with {Weapons=all.Where(x=>x.Template.Kind==LocalItemKind.Weapon).Select(ToWeapon).ToImmutableArray(),
            Items=all.Where(x=>x.Template.Kind!=LocalItemKind.Weapon).ToImmutableArray(),LastMove=null};
    }
    public static bool SameAssets(LocalAssetsSnapshot a,LocalAssetsSnapshot b)
    {
        if(!(a.UniqueAvatarGauge==b.UniqueAvatarGauge && a.Gold==b.Gold && a.AccountCargoGold==b.AccountCargoGold && a.Coin==b.Coin && a.Cera==b.Cera
        && SameCashPurchases(a,b) && LocalOculusGuideBindingRules.Same(a,b) && a.Premium==b.Premium && a.TreasureGauge==b.TreasureGauge && a.Mileage==b.Mileage && a.EventCera==b.EventCera
        && LocalFateExchangeRules.Same(a.Exchange,b.Exchange) && a.PendingExchange==b.PendingExchange
        && a.AccountRevision==b.AccountRevision && a.PersonalCargoCapacity==b.PersonalCargoCapacity && a.AccountCargoCapacity==b.AccountCargoCapacity
        && a.BagExpansion==b.BagExpansion
        && (ReferenceEquals(a.Receipts,b.Receipts) || a.Receipts.Count==b.Receipts.Count && a.Receipts.All(p=>b.Receipts.TryGetValue(p.Key,out var r)&&SameReceipt(p.Value,r)))
        ))return false;
        // SQL usually returns the same order. Index only when the order differs.
        if(a.Items==b.Items&&a.Weapons==b.Weapons)
        {
            foreach(var weapon in a.Weapons)ValidateFrozenWeaponTemplate(weapon);
            return true;
        }
        var left=All(a);var right=All(b);
        if(left.Length!=right.Length)return false;
        int first=0;
        while(first<left.Length&&Same(left[first],right[first]))first++;
        if(first==left.Length)return true;
        var byId=new Dictionary<Guid,LocalItemAsset>(right.Length);
        foreach(var row in right)
            // Several pending grants can share Guid.Empty. Match all their fields.
            if(!byId.TryAdd(row.InstanceId,row))return left.All(x=>right.Any(y=>Same(x,y)));
        for(int i=first;i<left.Length;i++)
            if(!byId.TryGetValue(left[i].InstanceId,out var match)||!Same(left[i],match))return false;
        return true;
    }
    public static bool SameCashPurchases(LocalAssetsSnapshot a,LocalAssetsSnapshot b)=>a.CashPurchases.Count==b.CashPurchases.Count
        && a.CashPurchases.All(pair=>b.CashPurchases.TryGetValue(pair.Key,out var count)&&count==pair.Value);
    public static bool SameReceipt(LocalRewardReceipt a,LocalRewardReceipt b)=>ReferenceEquals(a,b) || a.Key==b.Key
        && (a.SameIndexedValue(b)||a.Revision==b.Revision && a.SameText(b) && a.Grants.SequenceEqual(b.Grants)
        && LocalSpecialReceiptRules.Same(a.SpecialGrants,b.SpecialGrants));
    // Null when a field needs serializer settings that only the whole-profile comparison applies.
    private static readonly JsonPropertyInfo[]? ProfileFields=ReadProfileFields();
    private static JsonPropertyInfo[]? ReadProfileFields()
    {
        var type=JsonSerializerOptions.Default.GetTypeInfo(typeof(LocalGameplayProfile));
        var fields=type.Properties.Where(field=>field.Get is not null).ToArray();
        return type.Kind!=JsonTypeInfoKind.Object||type.NumberHandling is not null
            ||fields.Any(field=>field.IsExtensionData||field.CustomConverter is not null||field.NumberHandling is not null)?null:fields;
    }
    public static bool SameProfile(LocalGameplayProfile a,LocalGameplayProfile b)
    {
        if(ReferenceEquals(a,b))return true;
        // Every kill compares profiles that share almost all of their immutable
        // fields. Only fields holding another object need the JSON comparison.
        if(ProfileFields is {} fields)
        {
            foreach(var field in fields)
            {
                object? x=field.Get!(a),y=field.Get(b);
                if(ReferenceEquals(x,y)||x is ValueType&&x.Equals(y))continue;
                bool written=field.ShouldSerialize?.Invoke(a,x)??true;
                if(written!=(field.ShouldSerialize?.Invoke(b,y)??true))return false;
                if(!written)continue;
                using var before=JsonSerializer.SerializeToDocument(x,field.PropertyType);
                using var after=JsonSerializer.SerializeToDocument(y,field.PropertyType);
                if(!JsonElement.DeepEquals(before.RootElement,after.RootElement))return false;
            }
            return true;
        }
        // Keep full JSON value equality, including every profile extension.
        // Read-only documents avoid allocating a mutable node per quest entry;
        // disposal returns their temporary buffers before the next owner command.
        using var left=JsonSerializer.SerializeToDocument(a);
        using var right=JsonSerializer.SerializeToDocument(b);
        return JsonElement.DeepEquals(left.RootElement,right.RootElement);
    }
    public static bool SameQuantities(LocalAssetsSnapshot a,LocalAssetsSnapshot b)
    {
        static Dictionary<string,long> Totals(LocalAssetsSnapshot assets)=>All(assets).GroupBy(row=>
        {
            // First wear clears the binding/seal flag on an originally sealed
            // instance. That is a state change of the same asset, not a change
            // in its frozen quantity identity; both raw byte copies normalize.
            var identity=LocalBindingOnWearRules.FrozenIdentity(row);
            var attributes=identity.Attributes;
            var raw=identity.Raw119;
            if(row.Template.Kind==LocalItemKind.Stackable)raw=raw.Skip(10).ToImmutableArray();
            return JsonSerializer.Serialize(new {row.Template,Attributes=attributes,Raw119=raw,row.Detail});
        }).ToDictionary(group=>group.Key,group=>group.Sum(row=>(long)row.Count));
        var left=Totals(a);var right=Totals(b);return left.Count==right.Count&&left.All(pair=>right.TryGetValue(pair.Key,out long count)&&count==pair.Value);
    }
    // The native core packs the upgrade into the low five bits of byte10.
    // Complete ordinary weapon/native-equipment and existing PVF gift cores
    // may carry this frozen generated attribute; every other field retains
    // the ordinary-new restrictions, including unsupported detail rejection.
    public static bool SupportedNew(LocalItemAsset row)=>row.Attributes is
        {Amalgamation:0,FusionGrades:0,FusionSource:null,ChangeAbility:0,PendingChangeAbility:0}
        // 新生成的可堆叠道具不允许带来源不明的附加数据；已有道具的使用走 OrdinaryNew。
        &&(row.Template.Kind==LocalItemKind.Stackable?PlainCore(row)||LocalMonsterCardRules.RankedNew(row):OrdinaryNew(row)||ReinforcedOrdinaryNew(row)||ForgedOrdinaryNew(row)
            ||AmplifiedOrdinaryNew(row)||LocalMythologyRules.SupportedNew(row)||LocalOzmaCompound.SupportedNew(row)
            ||LocalPrivilegeLeaseRules.NewLease(row));
    private static bool AmplifiedOrdinaryNew(LocalItemAsset row)
    {
        if((!row.Template.PvfGiftItem&&row.Template.Kind!=LocalItemKind.Weapon&&!row.Template.WornSlotIsNative)
            ||row.Template.Kind==LocalItemKind.Stackable||!row.Attributes.InitialAmplification||row.Attributes.AmplificationType==0
            ||!LocalItemAmplificationRules.Complete(row.Attributes.AmplificationType,row.Attributes.AmplificationValue)
            ||row.Raw119.Length!=119||row.Raw119[19]!=row.Attributes.VisibleAmplificationType
            ||BinaryPrimitives.ReadUInt16LittleEndian(row.Raw119.AsSpan(20,2))!=row.Attributes.VisibleAmplificationValue)return false;
        var raw=row.Raw119.ToArray();Array.Clear(raw,19,3);
        var plain=row with {Attributes=row.Attributes with {AmplificationType=0,AmplificationValue=0,InitialAmplification=false},Raw119=raw.ToImmutableArray()};
        return OrdinaryNew(plain)||LocalMythologyRules.SupportedNew(plain)
            ||row.Attributes.AmplificationType<=4 && (ReinforcedOrdinaryNew(plain)
                ||row.Template.Kind==LocalItemKind.Weapon && ForgedOrdinaryNew(plain));
    }
    private static bool ReinforcedOrdinaryNew(LocalItemAsset row)=>(row.Template.PvfGiftItem
        ||row.Template.Kind==LocalItemKind.Weapon||row.Template.WornSlotIsNative)
        && row.Template.Kind!=LocalItemKind.Stackable && row.Attributes.Reinforcement is >0 and <=31
        && row.Raw119.Length==119 && row.Raw119[10]==row.Attributes.Reinforcement
        && OrdinaryNew(row with {Attributes=row.Attributes with {Reinforcement=0},Raw119=row.Raw119.SetItem(10,0)});
    private static bool ForgedOrdinaryNew(LocalItemAsset row)=>(row.Template.PvfGiftItem
        ||row.Template.Kind==LocalItemKind.Weapon||row.Template.WornSlotIsNative)
        && row.Template.Kind!=LocalItemKind.Stackable && row.Attributes.Forge is >0 and <=8
        && row.Raw119.Length==119 && row.Raw119[0x57]==row.Attributes.Forge
        && (row.Attributes.Reinforcement==0
            ? OrdinaryNew(row with {Attributes=row.Attributes with {Forge=0},Raw119=row.Raw119.SetItem(0x57,0)})
            : row.Attributes.Reinforcement is >0 and <=31 && row.Raw119[10]==row.Attributes.Reinforcement
                && OrdinaryNew(row with {Attributes=row.Attributes with {Forge=0,Reinforcement=0},Raw119=row.Raw119.SetItem(0x57,0).SetItem(10,0)}));
    // 可堆叠道具没有强化、附魔等装备数据，只要未锁定、数据长度正确即可使用。
    public static bool OrdinaryNew(LocalItemAsset row,bool allowTimed=false)=>row.Template.Kind==LocalItemKind.Stackable
        ?!row.Attributes.Locked&&!row.Raw119.IsDefault&&row.Raw119.Length==119
        :PlainCore(row,allowTimed);
    /// <summary>实例上没有绑定、期限以外的任何附加数据。</summary>
    public static bool PlainCore(LocalItemAsset row,bool allowTimed=false)
    {
        bool timed=row.Attributes.ExpiresAt is not null;
        bool zero=true;
        if(row.Raw119.Length==119)
            for(int i=0;i<row.Raw119.Length;i++)
            {
                if(i is >=0 and <=9 or 11 or 12)continue;
                if(allowTimed&&timed&&i is >=56 and <=59)continue;
                if(row.Raw119[i]!=0){zero=false;break;}
            }
        return (!(row.Attributes.DisjointRestricted||row.Attributes.BanTransportStone||row.Attributes.EpicExchangeInstance)
            ||row.Template.Kind is LocalItemKind.Equipment or LocalItemKind.Weapon)
        && !row.Attributes.InitialAmplification&&row.Attributes.MagicSeal is null && row.Attributes.Mythology is null && row.Detail.IsEmpty && row.Attributes.Reinforcement==0
        && row.Attributes.Forge==0 && row.Attributes.AmplificationType==0 && row.Attributes.AmplificationValue==0
        && row.Attributes.Enchantment==0 && row.Attributes.EnchantUpgradeCount==0 && row.Attributes.RandomTitleEnchant==0
        && (row.Attributes.Binding==(row.Template.InitialSealed?1:0) || row.Template.InitialSealed && row.Attributes.Binding==0) && !row.Attributes.Locked
        && row.Raw119.Length==119 && row.Raw119[13]==row.Attributes.Binding
        && (row.Template.CashPackage || row.Template.CashPackageReward || row.Template.PvfGiftItem
            ? (allowTimed&&timed ? row.Attributes.ExpiresAt is >0 and <=int.MaxValue
                : row.Template.RelativeLifetimeSeconds>0 || row.Template.DailyDeletion || row.Template.WeeklyDeletionDay is not null || row.Template.FatigueTimeMonthlyDeletion
                ? row.Attributes.ExpiresAt is >0 and <=int.MaxValue && (row.Template.ResourceExpiration is null || row.Attributes.ExpiresAt<=row.Template.ResourceExpiration)
                : row.Attributes.ExpiresAt==row.Template.ResourceExpiration)
                && (row.Template.ResourceExpiration is >0 and <=int.MaxValue || row.Template.PvfGiftItem && row.Template.ResourceExpiration is null)
                && BinaryPrimitives.ReadInt32LittleEndian(row.Raw119.AsSpan(56,4))==(row.Attributes.ExpiresAt??0)
                && row.Raw119.Where((_,index)=>index is not (>=0 and <=9) and not (11 or 12 or 13) and not (>=56 and <=59)).All(value=>value==0)
            : (row.Attributes.ExpiresAt is null || allowTimed&&row.Attributes.ExpiresAt is >0 and <=int.MaxValue
                    &&BinaryPrimitives.ReadInt32LittleEndian(row.Raw119.AsSpan(56,4))==(int)row.Attributes.ExpiresAt.Value)
                && zero);
    }
}

public static class LocalAssetMutations
{
    internal const string DestinationFullReason="Asset destination category is full";
    internal const string FullBagKey="FullBag";
    internal static InvalidDataException Full(string message,byte location,ushort slot)
    {
        var error=new InvalidDataException(message);
        error.Data[FullBagKey]=location switch
        {
            0=>slot switch {<65 and >=9=>"装备栏",<121=>"消耗品栏",<177=>"材料栏",<233=>"任务物品栏",<289=>"副职业栏",_=>"徽章栏"},
            1=>"装扮栏",7=>slot>=216?"宠物消耗品栏":"宠物栏",LocalMedalInventory.Location=>"勋章宝珠栏",
            LocalItemRules.CommonInventoryLocation=>"账号共享材料栏",_=>"物品栏"
        };
        return error;
    }
    // Build only when a new slot is needed, after debits and stack merges.
    // The current list is authoritative when a grant switches containers.
    private struct GrantSlots
    {
        private byte location;
        private bool[]? occupied;
        public bool[] For(List<LocalItemAsset> items,byte destination,ushort last)
        {
            if(occupied is not null && location==destination && occupied.Length>last)return occupied;
            location=destination;
            occupied=new bool[last+1];
            foreach(var item in items)
                if(item.Location==destination && item.Slot<=last)occupied[item.Slot]=true;
            return occupied;
        }
    }

    public static (LocalAssetsSnapshot Assets,ImmutableArray<LocalMailTransferTarget> Targets) PlanMailTransfer(
        LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalItemAsset source)
    {
        if(!before.Current(account))throw new LocalEntryLeaseException();
        var reserved=account.Selected!.Gameplay.ReservedAssets().SingleOrDefault(a=>a.InstanceId==source.InstanceId);
        if(reserved is null || !LocalItemRules.Same(reserved,source) || source.InstanceId==Guid.Empty
            || source.Attributes.Locked || source.Attributes.ExpiresAt is {} end && end<=DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            throw new InvalidDataException("Mail transfer requires an exact unlocked, unexpired committed escrow instance");
        var rows=LocalItemRules.All(before).ToList();
        if(rows.Any(a=>a.InstanceId==source.InstanceId))throw new InvalidDataException("Mail source is already present in inventory");
        bool shared=LocalSharedMaterialRules.TrySlot(source.Template.TemplateId,out ushort sharedSlot);
        byte destination=LocalItemRules.GrantLocation(source.Template);uint capacity=LocalItemRules.StackCapacity(source.Template);
        if(shared&&!LocalSharedMaterialRules.Plain(source))throw new InvalidDataException("Shared mail material requires a plain frozen instance");
        var targets=ImmutableArray.CreateBuilder<LocalMailTransferTarget>();uint left=source.Count;
        if(source.Template.Kind==LocalItemKind.Stackable)
            foreach(var row in rows.Where(a=>a.Location==destination && (shared?LocalSharedMaterialRules.IsShared(a):a.Slot<=LocalItemRules.GrantLastSlot(source.Template,before)) && LocalItemRules.Stack(a,source) && a.Count<capacity)
                .OrderByDescending(a=>a.Attributes.NativeSortLocked).ThenBy(a=>a.Slot).ToArray())
            {
                uint take=Math.Min(left,capacity-row.Count);
                rows[rows.IndexOf(row)]=row with {Count=checked(row.Count+take)};
                targets.Add(new(row.InstanceId,row.Slot,take));left-=take;if(left==0)break;
            }
        if(left>0)
        {
            ushort first=shared?sharedSlot:LocalItemRules.GrantFirstSlot(source.Template);
            ushort last=shared?sharedSlot:LocalItemRules.GrantLastSlot(source.Template,before);
            var occupied=new GrantSlots().For(rows,destination,last);
            int slot=Array.IndexOf(occupied,false,first,last-first+1);
            if(slot<0)throw new InvalidDataException(DestinationFullReason);
            rows.Add(source with {Location=destination,Slot=checked((ushort)slot),Count=left});
            targets.Add(new(source.InstanceId,checked((ushort)slot),left));
        }
        var next=LocalItemRules.WithItems(before,rows);LocalAssetCarryingRules.ValidateTransition(account,before,next);
        return(next,targets.ToImmutable());
    }
    public static LocalGameplayProfile PlanSpecialGrant(LocalGameplayProfile before,params LocalSpecialAssetGrant[] grants)
        =>LocalSpecialAssetsRules.PlanGrant(before,grants.ToImmutableArray());
    private enum Placement { Standard, BagOnly, GroundPickup }
    internal static LocalAssetsSnapshot PlanGroundPickup(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        ImmutableArray<LocalAssetGrant> grants,LocalWalletChange wallet)
        =>PlanChange(account,before,[],grants,wallet,null,null,Placement.GroundPickup);
    public static LocalAssetsSnapshot PlanChange(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        ImmutableArray<LocalAssetDebit> debits,ImmutableArray<LocalAssetGrant> grants,LocalWalletChange wallet,
        LocalRewardReceipt? receipt=null,LocalCharacter? nextCharacter=null,bool preferQuickSlots=true)
        =>PlanChange(account,before,debits,grants,wallet,receipt,nextCharacter,preferQuickSlots?Placement.Standard:Placement.BagOnly);
    private static LocalAssetsSnapshot PlanChange(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        ImmutableArray<LocalAssetDebit> debits,ImmutableArray<LocalAssetGrant> grants,LocalWalletChange wallet,
        LocalRewardReceipt? receipt,LocalCharacter? nextCharacter,Placement placement)
    {
        if(!before.Current(account))throw new LocalEntryLeaseException();
        if(receipt is not null && before.Receipts.TryGetValue(receipt.Key,out var prior))
        {
            if(prior.Input!=receipt.Input || prior.Result!=receipt.Result)throw new InvalidDataException("Reward receipt conflicts with its original frozen input or result");
            return before;
        }
        static long Balance(long value,long delta,long maximum){long next=checked(value+delta);return next>=0&&next<=maximum?next:throw new InvalidDataException("Wallet funds are insufficient or overflow");}
        var next=PlanItems(account,before,debits,grants,placement) with
        {
            LastMove=null,Gold=Balance(before.Gold,wallet.Gold,uint.MaxValue),
            Coin=Balance(before.Coin,wallet.Coin,uint.MaxValue),Cera=Balance(before.Cera,wallet.Cera,int.MaxValue),
            EventCera=Balance(before.EventCera,wallet.EventCera,int.MaxValue)
        };
        if(receipt is not null)next=LocalReceiptAdditions.Append(next,receipt);
        LocalAssetCarryingRules.ValidateTransition(account,before,next,nextCharacter);return next;
    }
    private static LocalAssetsSnapshot PlanItems(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        ImmutableArray<LocalAssetDebit> debits,ImmutableArray<LocalAssetGrant> grants,Placement placement)
    {
        // Inventory observers use immutable array identity. A death receipt or wallet
        // change alone must not look like a bag or equipment change.
        if(debits.IsEmpty&&grants.IsEmpty)
        {
            foreach(var weapon in before.Weapons)LocalItemRules.ValidateFrozenWeaponTemplate(weapon);
            return before;
        }
        var items=LocalItemRules.All(before).ToList();
        foreach(var debit in debits)
        {
            var row=items.SingleOrDefault(x=>x.InstanceId==debit.InstanceId)??throw new InvalidDataException("Asset source is absent");
            if(row.Attributes.ExpiresAt is {} end && end<=DateTimeOffset.UtcNow.ToUnixTimeSeconds())
                throw new InvalidDataException("Asset source expired");
            if(row.Attributes.Locked)throw new InvalidDataException("Asset source locked");
            if(debit.Count==0 || debit.Count>row.Count || debit.Expected is {} expected && !LocalItemRules.Same(row,expected))
                throw new InvalidDataException("Asset source quantity or identity changed");
            items.Remove(row);if(debit.Count<row.Count)items.Add(row with {Count=row.Count-debit.Count});
        }
        var slots=new GrantSlots();
        foreach(var grant in grants)
        {
            var raw=grant.Raw119.IsDefault?ImmutableArray.CreateRange(new byte[119]):grant.Raw119;
            byte destination=LocalItemRules.GrantLocation(grant.Template);
            ushort first=LocalItemRules.GrantFirstSlot(grant.Template);
            ushort last=LocalItemRules.GrantLastSlot(grant.Template,before);
            uint capacity=LocalItemRules.StackCapacity(grant.Template);
            var sample=new LocalItemAsset(grant.PreserveIdentity,grant.Template,1,destination,first,grant.Attributes,raw,grant.Detail.IsDefault?[]:grant.Detail);
            // Identity-preserving transfers keep their exact reserved instance.
            if(grant.PreserveIdentity==Guid.Empty)sample=LocalBindingOnWearRules.Acquire(sample);
            bool shared=LocalSharedMaterialRules.TrySlot(grant.Template.TemplateId,out ushort sharedSlot);
            if(shared){if(!LocalSharedMaterialRules.Plain(sample))throw new InvalidDataException("Shared material requires an ordinary frozen core");sample=sample with {Location=0,Slot=sharedSlot};}
            if(!LocalItemRules.ValidTemplate(grant.Template) || grant.Count==0
                || grant.Template.AccountCommonInventory && grant.Count>LocalItemRules.CommonInventoryMaximumCount
                || grant.PreserveIdentity==Guid.Empty && !LocalItemRules.SupportedNew(sample))
                throw new InvalidDataException("New asset has unsupported special attributes, opaque core or detail");
            if(grant.PreserveIdentity!=Guid.Empty)
            {
                var original=account.Selected!.Gameplay.ReservedAssets().SingleOrDefault(x=>x.InstanceId==grant.PreserveIdentity);
                if(original is null || !LocalItemRules.Same(original,sample with {Count=grant.Count,Location=original.Location,Slot=original.Slot}))
                    throw new InvalidDataException("Identity-preserving grant must transfer an exact committed reserved asset");
            }
            LocalItemRules.Validate(sample,before,pending:true);uint left=grant.Count;
            if(placement==Placement.BagOnly&&grant.Template.Kind==LocalItemKind.Stackable
                &&!grant.Template.AccountCommonInventory&&!shared&&LocalItemQuickSlots.Eligible(grant.Template))
            {
                // Only bag-only grants relocate a quick stack. C43 merges in place.
                var quick=items.Where(x=>x.Location==destination&&LocalItemQuickSlots.Slot(x.Slot)&&!x.Attributes.NativeSortLocked
                    &&LocalItemRules.Stack(x,sample)).OrderBy(x=>x.Slot).FirstOrDefault();
                if(quick is not null)
                {
                    var occupied=slots.For(items,destination,Math.Max(last,quick.Slot));
                    occupied[quick.Slot]=false;
                    int canonical=Array.IndexOf(occupied,false,first,last-first+1);
                    occupied[canonical>=0?canonical:quick.Slot]=true;
                    if(canonical>=0)
                    {
                        items.Remove(quick);
                        items.Add(quick with {Slot=checked((ushort)canonical)});
                    }
                }
            }
            if(grant.Template.Kind==LocalItemKind.Stackable && grant.PreserveIdentity==Guid.Empty)
                foreach(var row in items.Where(x=>x.Location==destination
                    && (grant.Template.AccountCommonInventory ? x.Slot<LocalItemRules.CommonInventorySlotCount
                        : shared ? LocalSharedMaterialRules.IsShared(x) : x.Slot<=LocalItemRules.BagLastSlot(x,before))
                    && LocalItemRules.Stack(x,sample) && x.Count<capacity)
                    .OrderByDescending(x=>x.Attributes.NativeSortLocked).ThenBy(x=>x.Slot).ToArray())
                {uint take=Math.Min(left,capacity-row.Count);items[items.IndexOf(row)]=row with {Count=checked(row.Count+take)};left-=take;if(left==0)break;}
            while(left>0)
            {
                // Ground pickups fill the ordinary page first, then a free quick position.
                // Medals, shared materials and account storage never use quick positions.
                bool useQuickSlots=placement!=Placement.BagOnly&&destination==0;
                var occupied=slots.For(items,destination,shared?sharedSlot:last);
                int slot=shared?(occupied[sharedSlot]?-1:sharedSlot):
                    useQuickSlots && LocalItemQuickSlots.PreferOnGrant(grant.Template)
                        ?LocalItemQuickSlots.AcquisitionSlots(grant.Template,before,placement==Placement.GroundPickup).FirstOrDefault(n=>!occupied[n],-1)
                        :Array.IndexOf(occupied,false,first,last-first+1);
                if(slot<0)throw Full(DestinationFullReason,destination,first);
                occupied[slot]=true;
                uint take=Math.Min(left,capacity);
                if(grant.PreserveIdentity!=Guid.Empty && (left!=grant.Count || take!=grant.Count || items.Any(x=>x.InstanceId==grant.PreserveIdentity)))
                    throw new InvalidDataException("Identity-preserving transfer must retain one complete instance");
                items.Add(sample with {Slot=checked((ushort)slot),Count=take});left-=take;
            }
        }
        return LocalItemRules.WithItems(before,items);
    }
    public static LocalAssetsSnapshot PlanGrant(LocalAccountSnapshot account,LocalAssetsSnapshot before,params LocalAssetGrant[] grants)
        =>PlanChange(account,before,[],grants.ToImmutableArray(),new());
    public static LocalAssetsSnapshot Consume(LocalAccountSnapshot account,LocalAssetsSnapshot before,params LocalAssetDebit[] debits)
        =>PlanChange(account,before,debits.ToImmutableArray(),[],new());
    public static ImmutableArray<LocalAssetGrantResult> Granted(LocalAssetsSnapshot before,LocalAssetsSnapshot after)
    {
        // Keep the old UID uniqueness and frozen weapon checks even on a receipt-only change.
        if(before.Items==after.Items&&before.Weapons==after.Weapons)
        {
            var ids=new HashSet<Guid>(before.Items.Length+before.Weapons.Length);
            foreach(var weapon in before.Weapons)
            {
                LocalItemRules.ValidateFrozenWeaponTemplate(weapon);
                if(!ids.Add(weapon.Weapon.InstanceId))throw new ArgumentException("Duplicate asset identity");
            }
            foreach(var item in before.Items)
                if(!ids.Add(item.InstanceId))throw new ArgumentException("Duplicate asset identity");
            return [];
        }
        var original=LocalItemRules.All(before);
        var previous=new Dictionary<Guid,uint>(original.Length);
        foreach(var row in original)previous.Add(row.InstanceId,row.Count);
        LocalAssetGrantResult? first=null;
        List<LocalAssetGrantResult>? multiple=null;
        foreach(var row in LocalItemRules.All(after))
        {
            uint old=previous.GetValueOrDefault(row.InstanceId);
            if(row.Count<=old)continue;
            var grant=new LocalAssetGrantResult(row.InstanceId,row.Template.TemplateId,row.Location,row.Slot,row.Count-old);
            if(first is null)first=grant;
            else (multiple??=[first]).Add(grant);
        }
        if(multiple is null)return first is null?[]:[first];
        return multiple.OrderBy(row=>row.Location).ThenBy(row=>row.Slot).ToImmutableArray();
    }
}
