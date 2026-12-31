using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public enum LocalEquipmentCraftMethod { Reinforce,Amplify,Forge,Enchant,Ticket,Remodel,Inherit,TextureChange,BlackCrowRemodel,Fuse,Separate,Residue,BlackCrowSelect,BlackCrowTransfer,MedalGem,MedalUpgrade,GuildCompoundGem,GuildCompoundMedal,Purify,Carve,Convert,ChronicleBreath,PreyUpgrade,PreyImprint,PreyFusion,DarkRevelation }
public enum LocalEquipmentTicketKind { Reinforce,Amplify,Book,Forge,PortableReinforce,PortableAmplify,PortableForge,PortableInherit,PortableTextureChange,ProtectReinforce,ProtectAmplify }
public sealed record LocalEquipmentTicketDefinition(uint TemplateId,LocalEquipmentTicketKind Kind,byte Level,
    ImmutableArray<(int Value,int Weight)> RandomValues,string ResourceHash)
{
    // Percent from the PVF ticket resource. Book and guaranteed tickets stay at 100.
    public int ChancePercent {get;init;}=100;
    public int RandomSlot {get;init;}
    public int RandomSeal {get;init;}
    public ImmutableHashSet<int> RandomRarities {get;init;}=ImmutableHashSet<int>.Empty;
    public bool Portable=>Kind is LocalEquipmentTicketKind.PortableReinforce or LocalEquipmentTicketKind.PortableAmplify
        or LocalEquipmentTicketKind.PortableForge or LocalEquipmentTicketKind.PortableInherit or LocalEquipmentTicketKind.PortableTextureChange;
    public int MinimumEquipmentLevel {get;init;}=1;
    public int MaximumEquipmentLevel {get;init;}=100;
    public int MinimumCharacterLevel {get;init;}=1;
    public int MaximumCharacterLevel {get;init;}=100;
    public int MinimumStage {get;init;}
    public int MaximumStage {get;init;}=30;
    public int SuccessBonus {get;init;}
    public ImmutableHashSet<uint> TargetIds {get;init;}=ImmutableHashSet<uint>.Empty;
    // Amplification books are keyed by (action, item id) in etc/amplifyitem.etc.
    // A definition without a registration keeps the legacy random refresh action.
    public int BookAction {get;init;}=2;
    public int BookOption {get;init;}=5;
    public int BookMaterialCount {get;init;}=1;
    public int BookMaximumUpgradeLevel {get;init;}=99;
    public int BookMinimumLevel {get;init;}=55;
    public ImmutableArray<(int Value,int Weight)> BookTypeWeights {get;init;}=ImmutableArray<(int Value,int Weight)>.Empty;
}
public sealed record LocalEquipmentCraftEquipmentDefinition(uint TemplateId,string ResourceHash,string EquipmentType,
    short TargetEquipmentSlot,int MinimumLevel,int Grade,int Rarity)
{
    public bool CanReinforce {get;init;}=true;
    public bool CanAmplify {get;init;}=true;
    public bool CanForge {get;init;}=true;
    public bool CanEnchant {get;init;}=true;
    // Wisdom-product remodelling is keyed by the equipment resource's remodel
    // group; zero means the item has no upgrade_remodel row.
    public bool CanRemodel {get;init;}
    public int RemodelGroup {get;init;}
    public bool InheritanceRestricted {get;init;}
    public bool Tradable {get;init;}
    public string? WeaponFamily {get;init;}
}
public sealed record LocalEquipmentCraftQuote(long Gold,uint MaterialId,uint MaterialCount,int FailureWeight,int PenaltyType,
    int PenaltyLoss,ImmutableDictionary<uint,uint> DestroyRewards)
{
    public string ResourceHash {get;init;}="";
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int CompensationStep {get;init;}
    // Remodelling has per-stage failure penalties instead of a single penalty.
    public ImmutableArray<(int Loss,int Weight)> RemodelPenalties {get;init;}=ImmutableArray<(int Loss,int Weight)>.Empty;
}
public sealed record LocalEquipmentEnchantDefinition(uint BeadTemplateId,uint CardTemplateId,ImmutableArray<byte> UpgradeLevels,
    ImmutableArray<string> EquipmentTypes,ImmutableArray<uint> TargetTemplateIds,ImmutableArray<uint> LimitedTemplateIds,
    string ResourceHash,string CardResourceHash)
{
    public int MinimumLevel {get;init;}=1;
    public int MaximumLevel {get;init;}=int.MaxValue;
    public int MinimumItemLevel {get;init;}
    public int MaximumItemLevel {get;init;}=int.MaxValue;
    // [need material]：每次附魔除宝珠外还要扣的材料。
    public ImmutableDictionary<uint,uint> Materials {get;init;}=ImmutableDictionary<uint,uint>.Empty;
    // [random title enchant]：宝珠没有固定卡片，每次按权重抽一条词条。
    public ImmutableArray<(uint Option,int Weight)> RandomOptions {get;init;}=[];
    internal uint Roll(int seed)
    {
        if(RandomOptions.IsEmpty)return 0;
        long left=(seed&int.MaxValue)%RandomOptions.Sum(option=>(long)option.Weight);
        foreach(var option in RandomOptions)
        {
            if(left<option.Weight)return option.Option;
            left-=option.Weight;
        }
        throw new InvalidDataException("Random title enchant weights are incomplete");
    }
}
public interface ILocalEquipmentCraftCatalog
{
    LocalEquipmentCraftEquipmentDefinition? FindEquipment(uint template);
    LocalEquipmentEnchantDefinition? FindEnchant(uint template);
    LocalEquipmentTicketDefinition? FindEquipmentTicket(uint template);
    void PrepareUse(uint target,uint material);
    void PrepareTexture(uint source,byte texture,uint device) => throw new InvalidDataException("Texture conversion is unavailable");
    LocalTextureChangeDefinition? FindTexture(uint source,byte texture)=>null;
    LocalEquipmentCraftQuote QuoteUpgrade(LocalEquipmentCraftEquipmentDefinition equipment,byte currentLevel,LocalEquipmentCraftMethod method);
    LocalEquipmentCraftQuote QuoteForge(LocalEquipmentCraftEquipmentDefinition equipment,byte currentLevel);
    void RequireAccess(LocalCharacter character,LocalEquipmentCraftCommand command);
    ImmutableDictionary<uint,uint> DestructionRewards(LocalEquipmentCraftEquipmentDefinition equipment,int seed)
        =>ImmutableDictionary<uint,uint>.Empty;
    ImmutableArray<ImmutableDictionary<uint,uint>> DestructionCapacityOptions(LocalEquipmentCraftEquipmentDefinition equipment)
        =>[DestructionRewards(equipment,0)];
    (uint Piece,uint Count)? DestructionPieces(uint template,int seed)=>null;
}
public sealed record LocalEquipmentCraftCommand(ushort Sequence,LocalEquipmentCraftMethod Method,byte List,ushort Slot,uint TemplateId,
    short MaterialSlot=-1,short ProtectionSlot=-1,short Npc=-1,short NpcMaterialSlot=-1,byte SourceList=0,ushort SourceSlot=65535,
    int Selection=-1,string DisplayName="",byte Mode=0) : SessionCommand
{
    public byte RawMethod {get;init;}
    // 只由房间服务在 C581 后绑定，C80 客户端请求不包含这两项。
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public LocalUpgradeFunds RoomFunds {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public Guid RoomInstance {get;init;}
    // Native205 action: 0 invest, 1 reinvest (twist), 2 random upgrade. -1
    // marks a use that did not come from the amplification book packet.
    public int BookAction {get;init;}=-1;
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public uint? BookItemId {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public uint InheritTargetId {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public uint InheritDeviceId {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public byte TextureType {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public uint TextureDeviceId {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public uint FusionMaterial {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public LocalChannelKind FusionChannel {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int BlackCrowSecondDraw {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int BlackCrowThirdDraw {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public uint BlackCrowOutput {get;init;}
    // C1855 只传槽位和模板。付费版本由本连接的 C1854 窗口写入，供事务重算。
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public long BlackCrowPreviewRevision {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public uint GemTemplate {get;init;}
    public ImmutableArray<ushort> CompoundSlots {get;init;}=[];
    public byte CompoundGrade {get;init;}
    public byte CompoundCount {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalPreySelection? PreySelection {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalTownPoint? ForgeLobby {get;init;}
}
public sealed record LocalEquipmentBookLevel(int Required,int Actual);
public sealed record LocalEquipmentCraftInput(LocalEquipmentCraftCommand Command,Guid InstanceId,int Draw,
    LocalEquipmentCraftQuote Quote,string SourceHash,string EnchantHash)
{
    public int RewardSeed {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public LocalGuildCraftBuffs GuildBuffs {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalEquipmentInheritanceInput? Inheritance {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalTextureChangeInput? TextureChange {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public ImmutableArray<LocalTexturePayment> Payments {get;init;}
}
public sealed record LocalEquipmentInheritanceInput(Guid Target,Guid Device,string TargetHash);
public sealed record LocalEquipmentCraftResult(bool Succeeded,byte PreviousLevel,byte NewLevel,byte ResultCode,
    short MaterialSlot,uint MaterialRemaining,uint MaterialId,uint CardId=0,byte CardUpgrade=0)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalEquipmentTicketKind? Consumable {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public short? ConsumedProtectionSlot {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public uint BlackCrowOption {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public uint ProducedTemplate {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public LocalUpgradeFunds RoomSpent {get;init;}
}
public sealed record LocalEquipmentCraftPlan(LocalAssetsSnapshot Assets,LocalEquipmentCraftResult Result);

public static partial class LocalEquipmentCraftRules
{
    private const string Prefix="equipment-craft:";
    internal static string Key(LocalAssetsSnapshot assets)=>$"{Prefix}{assets.CharacterId}:{checked(assets.Revision+1)}";
    public static void RequireTown(LocalAccountSnapshot account)
    {
        if(account.Phase!=LocalEntryPhase.TownReady || account.Selected is not {} c || !c.Gameplay.Initialized
            || c.Gameplay.Progression.Hp==0)throw new InvalidDataException("Equipment crafting requires a living ready town character");
    }
    // Only the known ordinary equipment fields may vary. Unknown detail and opaque
    // cores remain under their existing owner; crafting cannot erase them.
    internal static bool Available(LocalItemAsset row)=>!row.Attributes.PinnedForSort &&
        (row.Attributes.ExpiresAt is not {} end || end>DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    public static bool Ordinary(LocalItemAsset row)=>Craftable(row,false);
    // 保留词条和原有期限。存档校验仅检查格式，操作时再判断是否到期。
    internal static bool UpgradeShape(LocalItemAsset row)=>
        Craftable(row with {Attributes=row.Attributes with {MagicSeal=null}},true,allowTimed:true);
    internal static bool RepairableMythology(LocalItemAsset row)=>row.Template.MythologyHash is not null
        &&Craftable(row with {Attributes=row.Attributes with {MagicSeal=null}},true);
    private static bool Craftable(LocalItemAsset row,bool allowMythology,bool allowTimed=false)
    {
        if(row.Template.Kind==LocalItemKind.Stackable || row.Raw119.Length!=119 || row.Detail.IsDefault || row.Attributes.MagicSeal is not null
            || row.Attributes.Locked || !allowTimed && row.Attributes.ExpiresAt is not null || row.Attributes.AmplificationType>4
            || row.Attributes.AmplificationType==0 && row.Attributes.AmplificationValue!=0
            || row.Attributes.Enchantment==0 && row.Attributes.EnchantUpgradeCount!=0
            || row.Attributes.Enchantment!=0 && row.Attributes.RandomTitleEnchant!=0
            || row.Attributes.Reinforcement>31 || row.Attributes.Forge>8)return false;
        var raw=row.Raw119.ToArray();raw[10]=0;raw[19]=0;raw[20]=0;raw[21]=0;raw[0x57]=0;
        raw.AsSpan(14,5).Clear();raw.AsSpan(97,4).Clear();
        // Native sockets belong to their owner: crafting only validates the
        // surrounding ordinary fields and never rewrites the socket block.
        raw.AsSpan(60,9).Clear();
        var ordinary=row with {Raw119=raw.ToImmutableArray(),Attributes=row.Attributes with
            {Reinforcement=0,Forge=0,AmplificationType=0,AmplificationValue=0,InitialAmplification=false,Enchantment=0,EnchantUpgradeCount=0,RandomTitleEnchant=0}};
        return row.Raw119[10]==row.Attributes.Reinforcement && row.Raw119[0x57]==row.Attributes.Forge
            && row.Raw119[19]==row.Attributes.AmplificationType
            && BinaryPrimitives.ReadUInt16LittleEndian(row.Raw119.AsSpan(20,2))==row.Attributes.AmplificationValue
            && BinaryPrimitives.ReadUInt32LittleEndian(row.Raw119.AsSpan(14,4))==row.Attributes.Enchantment
            && row.Raw119[18]==row.Attributes.EnchantUpgradeCount
            && BinaryPrimitives.ReadUInt32LittleEndian(row.Raw119.AsSpan(97,4))==row.Attributes.RandomTitleEnchant
            && (row.Template.MythologyHash is null ? LocalItemRules.OrdinaryNew(ordinary,allowTimed&&row.Attributes.ExpiresAt is not null)
                : allowMythology && LocalMythologyRules.SupportedNew(ordinary));
    }
    // Wisdom products own an opaque five-byte custom-ability record in Detail.
    // Remodelling preserves it, so only its length is constrained here.
    public static bool Remodelable(LocalItemAsset row)
        =>(row.Detail.IsDefault || row.Detail.Length is 0 or 5)
            &&Craftable(row with {Detail=ImmutableArray<byte>.Empty},false,allowTimed:true);
    public static LocalItemAsset WithAttributes(LocalItemAsset item,LocalItemAttributes attributes)
    {
        var raw=item.Raw119.ToArray();raw[10]=attributes.Reinforcement;raw[0x57]=attributes.Forge;
        raw[19]=attributes.AmplificationType;BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(20),attributes.AmplificationValue);
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(14),attributes.Enchantment);raw[18]=attributes.EnchantUpgradeCount;
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(97),attributes.RandomTitleEnchant);
        return item with {Attributes=attributes,Raw119=raw.ToImmutableArray()};
    }
    public static LocalEquipmentCraftPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalEquipmentCraftCommand command,
        ILocalEquipmentCraftCatalog catalog,ILocalItemTemplates templates,int draw,int rewardSeed=0,LocalGuildCraftBuffs guildBuffs=default)
    {
        if(!before.Current(account))throw new LocalEntryLeaseException();RequireTown(account);
        if(command.Method is LocalEquipmentCraftMethod.MedalGem or LocalEquipmentCraftMethod.MedalUpgrade
            or LocalEquipmentCraftMethod.GuildCompoundGem or LocalEquipmentCraftMethod.GuildCompoundMedal)
            return PlanMedalFeature(account,before,command,catalog,draw,rewardSeed);
        if(command.Method==LocalEquipmentCraftMethod.Purify)return PlanPurify(account,before,command,catalog);
        if(command.Method==LocalEquipmentCraftMethod.BlackCrowRemodel)return PlanBlackCrow(account,before,command,catalog,draw);
        if(command.Method is LocalEquipmentCraftMethod.BlackCrowSelect or LocalEquipmentCraftMethod.BlackCrowTransfer)
            return PlanBlackCrowTools(account,before,command,catalog);
        if(command.Method is LocalEquipmentCraftMethod.Fuse or LocalEquipmentCraftMethod.Separate or LocalEquipmentCraftMethod.Residue)
            return PlanFusion(account,before,command,catalog,rewardSeed);
        var inventory=LocalItemRules.All(before);
        if(IsPreyCraft(command.Method))return PlanPrey(account,before,command,catalog,inventory);
        if(command.Method==LocalEquipmentCraftMethod.Carve || command.Method==LocalEquipmentCraftMethod.Inherit && command.InheritDeviceId==uint.MaxValue)
            return PlanEquipmentTransfer(account,before,command,catalog,inventory);
        if(command.Method==LocalEquipmentCraftMethod.Convert)
            return PlanConversion(account,before,command,catalog,inventory,draw);
        if(command.Method==LocalEquipmentCraftMethod.ChronicleBreath)
            return PlanBreath(account,before,command,catalog,inventory);
        if(command.Method==LocalEquipmentCraftMethod.TextureChange)
            return PlanTextureChange(account,before,command,catalog,inventory);
        if(command.TextureType!=0 || command.TextureDeviceId!=0)
            throw new InvalidDataException("Texture fields require a texture conversion request");
        if(command.Method==LocalEquipmentCraftMethod.Inherit)
            return PlanInheritance(account,before,command,catalog,inventory);
        if(command.InheritTargetId!=0 || command.InheritDeviceId!=0)
            throw new InvalidDataException("Inheritance fields require an inheritance request");
        var materialRow=command.MaterialSlot<0?null:inventory.SingleOrDefault(row=>row.Location==0 && row.Slot==command.MaterialSlot);
        var consumable=materialRow?.Template.Kind==LocalItemKind.Stackable?catalog.FindEquipmentTicket(materialRow.Template.TemplateId):null;
        if(command.ProtectionSlot< -1 || command.ProtectionSlot>=0 &&
            (command.Method is not (LocalEquipmentCraftMethod.Reinforce or LocalEquipmentCraftMethod.Amplify)
             || command.ProtectionSlot==command.MaterialSlot || consumable is {Portable:false}))
            throw new InvalidDataException("Protection requires a separate slot and a normal reinforcement or amplification attempt");
        if(command.List is not (0 or 3) || command.NpcMaterialSlot!=-1
            || command.Mode>1 || command.Mode==1 && consumable?.Kind!=LocalEquipmentTicketKind.PortableForge
            || consumable is null && command.Method==LocalEquipmentCraftMethod.Ticket
            || consumable?.Kind!=LocalEquipmentTicketKind.Book && command.Selection is not (-1 or 0) || command.Selection is < -1 or > 6
            || !Enum.IsDefined(command.Method) || command.DisplayName is null || command.DisplayName.Length>256
            || command.MaterialSlot< -1 || command.TemplateId==0 && command.Method!=LocalEquipmentCraftMethod.Enchant)
            throw new InvalidDataException("Unsupported equipment crafting mode, ticket or context");
        if(consumable is null)catalog.RequireAccess(account.Selected!,command);
        var source=inventory.SingleOrDefault(row=>row.Location==command.List && row.Slot==command.Slot)
            ??throw new InvalidDataException("Crafting equipment slot is empty");
        // 旧迁移档从 native_item_growth 读了附魔属性，却没填核心 14..18。
        // 全空旧镜像在任一打造路径按原附魔值补齐，非零冲突仍拒绝。
        if(source.Attributes.Enchantment!=0&&source.Raw119.Length==119
            &&source.Raw119.AsSpan(14,5).IndexOfAnyExcept((byte)0)<0)
        {
            var raw=source.Raw119.ToArray();
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(14),source.Attributes.Enchantment);
            raw[18]=source.Attributes.EnchantUpgradeCount;
            source=source with {Raw119=raw.ToImmutableArray()};
        }
        if(!Available(source) || !(command.Method==LocalEquipmentCraftMethod.Remodel?Remodelable(source):UpgradeShape(source))
            || source.Location==0 && source.Slot>LocalItemRules.BagLastSlot(source,before)
            || command.TemplateId!=0 && command.TemplateId!=source.Template.TemplateId)
            throw new InvalidDataException("Crafting equipment is locked, expired, unsupported or changed");
        var definition=catalog.FindEquipment(source.Template.TemplateId)??throw new InvalidDataException("Equipment crafting resource is unavailable");
        if(definition.TemplateId!=source.Template.TemplateId || definition.ResourceHash!=source.Template.ResourceHash)
            throw new InvalidDataException("Crafting equipment resource differs from the saved instance");
        if(consumable is not null)
        {
            RequireConsumable(account.Selected!,before,command,source,definition,materialRow!,consumable);
            if(!consumable.Portable)return PlanTicket(account,before,command,source,definition,materialRow!,consumable,draw,rewardSeed);
        }
        LocalEquipmentCraftQuote quote;LocalItemAsset? bead=null,protection=null;LocalEquipmentEnchantDefinition? enchant=null;
        ImmutableArray<ImmutableDictionary<uint,uint>> capacityOptions=[];
        byte old=command.Method==LocalEquipmentCraftMethod.Forge?source.Attributes.Forge:source.Attributes.Reinforcement;
        if(command.Method==LocalEquipmentCraftMethod.Enchant)
        {
            if(command.SourceList!=0 || command.SourceSlot==65535 || command.MaterialSlot!=-1)
                throw new InvalidDataException("Enchanting requires an ordinary inventory bead");
            bead=LocalItemRules.All(before).SingleOrDefault(row=>row.Location==0 && row.Slot==command.SourceSlot)
                ??throw new InvalidDataException("Enchanting bead slot is empty");
            enchant=catalog.FindEnchant(bead.Template.TemplateId)??throw new InvalidDataException("Enchanting bead resource is unavailable");
            if(bead.Raw119.Length!=119 || bead.Detail.IsDefault || bead.Count==0 || bead.Template.Kind!=LocalItemKind.Stackable || !Available(bead)
                || bead.Template.ResourceHash!=enchant.ResourceHash || !bead.Detail.IsEmpty
                || bead.Attributes.EnchantUpgradeCount!=bead.Raw119[18]
                || !LocalItemRules.OrdinaryNew(bead with {Attributes=bead.Attributes with {EnchantUpgradeCount=0},Raw119=bead.Raw119.SetItem(18,0)})
                || !enchant.UpgradeLevels.Contains(bead.Raw119[18]) || bead.InstanceId==source.InstanceId || !definition.CanEnchant
                || !enchant.EquipmentTypes.Contains(definition.EquipmentType,StringComparer.OrdinalIgnoreCase)
                || !enchant.TargetTemplateIds.IsEmpty && !enchant.TargetTemplateIds.Contains(definition.TemplateId)
                || !enchant.LimitedTemplateIds.IsEmpty && !enchant.LimitedTemplateIds.Contains(definition.TemplateId))
                throw new InvalidDataException("Bead identity, upgrade or target equipment is not eligible");
            if(account.Selected!.Level<enchant.MinimumLevel || account.Selected.Level>enchant.MaximumLevel
                || definition.MinimumLevel<enchant.MinimumItemLevel || definition.MinimumLevel>enchant.MaximumItemLevel)
                throw new InvalidDataException("Bead character level or target equipment level is not eligible");
            quote=new(0,bead.Template.TemplateId,1,0,1,0,ImmutableDictionary<uint,uint>.Empty){ResourceHash=enchant.ResourceHash};
        }
        else
        {
            if(command.Method==LocalEquipmentCraftMethod.Forge && old>=8
                || command.Method is LocalEquipmentCraftMethod.Reinforce or LocalEquipmentCraftMethod.Amplify && old>=31
                || command.Method==LocalEquipmentCraftMethod.Remodel && (old>=31 || source.Attributes.AmplificationType!=0)
                || command.Method==LocalEquipmentCraftMethod.Forge && (source.Template.Kind!=LocalItemKind.Weapon || !definition.CanForge)
                || command.Method==LocalEquipmentCraftMethod.Reinforce && !definition.CanReinforce
                || command.Method==LocalEquipmentCraftMethod.Amplify && !definition.CanAmplify
                || command.Method==LocalEquipmentCraftMethod.Remodel && !definition.CanRemodel
                || command.Method==LocalEquipmentCraftMethod.Reinforce && source.Attributes.AmplificationType!=0
                || command.Method==LocalEquipmentCraftMethod.Amplify && source.Attributes.AmplificationType is <1 or >4)
                throw new InvalidDataException("Equipment is not eligible for this crafting method");
            quote=command.Method==LocalEquipmentCraftMethod.Forge?catalog.QuoteForge(definition,old):catalog.QuoteUpgrade(definition,old,command.Method);
            if(consumable is not null)
            {
                // A portable device pays for one normal attempt, including its failure and destruction rules.
                if(old<consumable.MinimumStage || old>consumable.MaximumStage || consumable.SuccessBonus is <0 or >100000
                    || quote.FailureWeight is <0 or >100000)
                    throw new InvalidDataException("Portable crafting stage or probability is outside its resource limits");
                long chance=(100000L-quote.FailureWeight)*(100000L+consumable.SuccessBonus)/100000;
                quote=quote with {Gold=0,MaterialId=consumable.TemplateId,MaterialCount=1,FailureWeight=100000-(int)Math.Min(chance,100000)};
            }
            if(command.Method==LocalEquipmentCraftMethod.Reinforce&&source.Template.Kind==LocalItemKind.Weapon
                &&old is 10 or 11&&quote.CompensationStep>0)
            {
                int failures=old==10?source.Attributes.Reinforce11:source.Attributes.Reinforce12;
                quote=quote with {FailureWeight=Math.Max(0,quote.FailureWeight-failures*quote.CompensationStep)};
            }
            quote=guildBuffs.Apply(quote,command.Method,old);
            // 热更新：GM 覆盖强化/增幅成功率（十万分比）；按目标等级查表，覆盖 PVF 与强化器/便携装置计算后的最终成功率。
            if((command.Method is LocalEquipmentCraftMethod.Reinforce or LocalEquipmentCraftMethod.Amplify)
                &&LocalHotUpdateOverrides.UpgradeSuccessWeight(command.Method==LocalEquipmentCraftMethod.Reinforce?"reinforce":"amplify",old+1,account.Selected!.Id) is int successWeight and >=0)
                quote=quote with {FailureWeight=100000-Math.Clamp(successWeight,0,100000)};
            quote=LocalUpgradePotion.Apply(account.Selected!.Gameplay,command.Method,quote,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            if(command.Method==LocalEquipmentCraftMethod.Remodel)
            {
                // A remodel stage may destroy the item; its group break bonus is the only return.
                foreach(var reward in quote.DestroyRewards)
                    if(reward.Value==0 || templates.Get(reward.Key) is not {Kind:LocalItemKind.Stackable})
                        throw new InvalidDataException("Remodel destruction return template is unavailable");
            }
            if(command.Method is LocalEquipmentCraftMethod.Reinforce or LocalEquipmentCraftMethod.Amplify)
            {
                (protection,byte floor)=ResolveProtection(account.Selected!,before,command,source,definition,quote,catalog,inventory);
                // 普通券防碎归零，超级券阻止破碎或跌破券面保底等级。成功不消耗。
                if(protection is not null)
                    quote=quote with {PenaltyType=2,PenaltyLoss=old-floor,DestroyRewards=ImmutableDictionary<uint,uint>.Empty};
            }
            if(quote.PenaltyType==3)
            {
                // Freeze an independent destruction seed before the attempt. An
                // unsupported return recipe rejects both success/failure chances.
                var fixedReturns=quote.DestroyRewards;
                var options=catalog.DestructionCapacityOptions(definition);
                if(options.IsDefaultOrEmpty || options.Length>64)throw new InvalidDataException("Destruction capacity options are unavailable");
                capacityOptions=options.Select(option=>
                {
                    if(option is null || option.Count>32)throw new InvalidDataException("Destruction capacity option is invalid");
                    var merged=fixedReturns.ToBuilder();
                    foreach(var pair in option)merged[pair.Key]=checked(merged.GetValueOrDefault(pair.Key)+pair.Value);
                    return merged.ToImmutable();
                }).ToImmutableArray();
                var rewards=fixedReturns.ToBuilder();
                foreach(var reward in catalog.DestructionRewards(definition,rewardSeed))
                    rewards[reward.Key]=checked(rewards.GetValueOrDefault(reward.Key)+reward.Value);
                quote=quote with {DestroyRewards=rewards.ToImmutable()};
                foreach(var reward in quote.DestroyRewards)
                    if(reward.Value==0 || templates.Get(reward.Key) is not {Kind:LocalItemKind.Stackable})
                        throw new InvalidDataException("Destruction return template is unavailable");
            }
        }
        if(draw is <0 or >=100000 || quote.Gold<0 || quote.MaterialId is 0 or uint.MaxValue || quote.MaterialCount==0
            || quote.FailureWeight is <0 or >100000 || quote.PenaltyType is <1 or >3 || quote.PenaltyLoss<0
            || quote.RemodelPenalties.Length>8 || quote.ResourceHash is not {Length:64})
            throw new InvalidDataException("Crafting quote or random draw is invalid");
        if(command.Method==LocalEquipmentCraftMethod.Remodel)RemodelPenaltyLoss(quote.RemodelPenalties,0);
        var spent=default(LocalUpgradeFunds);
        if(command.RoomFunds!=default&&command.Method==LocalEquipmentCraftMethod.Reinforce&&consumable is null)
        {
            if(command.List!=0||command.RoomInstance!=source.InstanceId)
                throw new InvalidDataException("The displayed upgrade item changed");
            spent=new((uint)Math.Min(quote.Gold,command.RoomFunds.Gold),
                quote.MaterialId==3037?Math.Min(quote.MaterialCount,command.RoomFunds.Cubes):0);
        }
        long goldCost=quote.Gold-spent.Gold;
        if(before.Gold<goldCost)throw new InvalidDataException("Insufficient gold for equipment crafting");
        var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
        if(bead is not null)
        {
            debits.Add(new(bead.InstanceId,1,bead));
            foreach(var cost in enchant!.Materials.OrderBy(pair=>pair.Key))
            {
                uint left=cost.Value;
                foreach(var row in inventory.Where(row=>row.Location==0 && row.Template.Kind==LocalItemKind.Stackable
                    && row.Template.TemplateId==cost.Key && row.InstanceId!=bead.InstanceId && Available(row)).OrderBy(row=>row.Slot))
                {uint take=Math.Min(left,row.Count);if(take>0)debits.Add(new(row.InstanceId,take,row));left-=take;if(left==0)break;}
                if(left!=0)throw new InvalidDataException("Insufficient enchanting materials");
            }
        }
        else if(consumable is not null)debits.Add(new(materialRow!.InstanceId,1,materialRow));
        else
        {
            var materials=LocalItemRules.All(before).Where(row=>row.Location==0 && row.Template.Kind==LocalItemKind.Stackable
                && row.Template.TemplateId==quote.MaterialId && Available(row))
                .OrderBy(row=>row.Slot==command.MaterialSlot?0:1).ThenBy(row=>row.Slot).ToArray();
            if(command.MaterialSlot>=0 && !materials.Any(row=>row.Slot==command.MaterialSlot)
                && !(spent.Cubes==quote.MaterialCount&&command.MaterialSlot==367))
                throw new InvalidDataException("Requested crafting material slot differs from the resource cost");
            uint left=quote.MaterialCount-spent.Cubes;
            foreach(var row in materials){uint take=Math.Min(left,row.Count);if(take>0)debits.Add(new(row.InstanceId,take,row));left-=take;if(left==0)break;}
            if(left!=0)throw new InvalidDataException("Insufficient equipment crafting materials");
        }
        ImmutableArray<LocalAssetGrant> ReturnGrants(IReadOnlyDictionary<uint,uint> returns)
            =>returns.OrderBy(pair=>pair.Key).Select(pair=>
            {
                var template=templates.Get(pair.Key)??throw new InvalidDataException("Craft destruction return template is unavailable");
                if(template.Kind!=LocalItemKind.Stackable || pair.Value==0)throw new InvalidDataException("Craft destruction return is not a material");
                return new LocalAssetGrant(template,pair.Value,new(0,0));
            }).ToImmutableArray();
        foreach(var option in capacityOptions)
        {
            // Validate every reachable return family before accepting either
            // chance result. A full bag cannot filter out paid failures.
            var hypothetical=LocalAssetMutations.PlanChange(account,before,debits.ToImmutable().Add(new(source.InstanceId,1,source)),
                ReturnGrants(option),new(Gold:-goldCost));
            var rows=LocalItemRules.All(hypothetical);
            if(rows.Select(row=>(row.Location,row.Slot)).Distinct().Count()!=rows.Length)
                throw new InvalidDataException("Destruction return would duplicate a fixed material position");
            foreach(var row in rows)LocalItemRules.Validate(row,hypothetical,pending:row.InstanceId==Guid.Empty);
            LocalAssetCarryingRules.ValidateTransition(account,before,hypothetical);
        }
        bool success=draw>=quote.FailureWeight;byte level;byte code;bool destroyed;
        if(success){level=checked((byte)(old+1));code=0;destroyed=false;}
        else if(command.Method==LocalEquipmentCraftMethod.Remodel)
        {
            // Remodel failures pick one weighted penalty (-1 destroys, 0 keeps, otherwise loses stages).
            int loss=RemodelPenaltyLoss(quote.RemodelPenalties,rewardSeed);
            destroyed=loss<0;level=destroyed?(byte)0:checked((byte)Math.Max(0,old-loss));code=destroyed?(byte)3:loss==0?(byte)1:(byte)2;
        }
        else
        {
            level=quote.PenaltyType==2?checked((byte)Math.Max(0,old-quote.PenaltyLoss)):quote.PenaltyType==3?(byte)0:old;
            destroyed=quote.PenaltyType==3;code=destroyed?(byte)3:quote.PenaltyType==2?(byte)2:(byte)1;
        }
        // 全额由直播间支付时没有背包材料，保护券和碎掉的装备不能写成 ACK80 材料槽。
        var material=debits.Count==0?null:debits[0].Expected;
        if(!success && protection is not null)debits.Add(new(protection.InstanceId,1,protection));
        var grants=ImmutableArray.CreateBuilder<LocalAssetGrant>();
        if(destroyed)
        {
            debits.Add(new(source.InstanceId,1,source));
            foreach(var reward in quote.DestroyRewards.OrderBy(pair=>pair.Key))
            {
                var template=templates.Get(reward.Key)??throw new InvalidDataException("Craft destruction reward template is unavailable");
                if(template.Kind!=LocalItemKind.Stackable || reward.Value==0)throw new InvalidDataException("Craft destruction reward is not a material");
                grants.Add(new(template,reward.Value,new(0,0)));
            }
        }
        var next=LocalAssetMutations.PlanChange(account,before,debits.ToImmutable(),grants.ToImmutable(),new(Gold:-goldCost));
        if(!destroyed)
        {
            var attributes=command.Method switch
            {
                LocalEquipmentCraftMethod.Enchant=>source.Attributes with {Enchantment=enchant!.CardTemplateId,EnchantUpgradeCount=bead!.Raw119[18],
                    RandomTitleEnchant=enchant.Roll(rewardSeed)},
                LocalEquipmentCraftMethod.Forge=>source.Attributes with {Forge=level},
                _=>source.Attributes with {Reinforcement=level}
            };
            if(command.Method==LocalEquipmentCraftMethod.Reinforce&&source.Template.Kind==LocalItemKind.Weapon
                &&old is 10 or 11&&quote.CompensationStep>0)
            {
                byte Update(byte count)=>success?(byte)0:(byte)Math.Min(count+1,100);
                attributes=old==10?attributes with {Reinforce11=Update(attributes.Reinforce11)}
                    :attributes with {Reinforce12=Update(attributes.Reinforce12)};
            }
            next=LocalItemRules.WithItems(next,LocalItemRules.All(next).Select(row=>row.InstanceId==source.InstanceId?WithAttributes(row,attributes):row));
        }
        short materialSlot=material==null?(short)-1:checked((short)material.Slot);
        uint remaining=material==null?0:LocalItemRules.All(next).SingleOrDefault(row=>row.InstanceId==material.InstanceId)?.Count??0;
        var result=new LocalEquipmentCraftResult(success,old,command.Method==LocalEquipmentCraftMethod.Enchant?old:level,
            command.Method==LocalEquipmentCraftMethod.Enchant?(success?(byte)0:(byte)1):code,materialSlot,remaining,quote.MaterialId,
            enchant?.CardTemplateId??0,bead?.Raw119[18]??0)
            {RoomSpent=spent,Consumable=consumable?.Kind,ConsumedProtectionSlot=!success && protection is not null?checked((short)protection.Slot):null};
        string key=Key(before);var input=new LocalEquipmentCraftInput(command,source.InstanceId,draw,quote,source.Template.ResourceHash,enchant?.CardResourceHash??""){RewardSeed=rewardSeed,GuildBuffs=guildBuffs};
        next=next with {Receipts=next.Receipts.Add(key,new(key,JsonSerializer.Serialize(input),JsonSerializer.Serialize(result)))};
        return new(next,result);
    }
    private static void RequireConsumable(LocalCharacter character,LocalAssetsSnapshot before,
        LocalEquipmentCraftCommand command,LocalItemAsset source,LocalEquipmentCraftEquipmentDefinition definition,
        LocalItemAsset ticketRow,LocalEquipmentTicketDefinition ticket)
    {
        if(ticketRow.Count is 0 or >int.MaxValue || ticketRow.Slot>LocalItemRules.BagLastSlot(ticketRow,before) || ticketRow.Raw119.Length!=119
            || !ticketRow.Detail.IsEmpty || !Available(ticketRow)
            || ticketRow.InstanceId==source.InstanceId || ticketRow.Raw119[10]!=ticketRow.Attributes.Reinforcement
            || ticketRow.Raw119[19]!=ticketRow.Attributes.AmplificationType
            || BinaryPrimitives.ReadUInt16LittleEndian(ticketRow.Raw119.AsSpan(20,2))!=ticketRow.Attributes.AmplificationValue)
            throw new InvalidDataException("Equipment ticket instance is locked, expired or unsupported");
        if(ticket.TemplateId!=ticketRow.Template.TemplateId || ticket.ResourceHash!=ticketRow.Template.ResourceHash)
            throw new InvalidDataException("Equipment ticket resource differs from the saved instance");
        bool matches=ticket.Kind switch
        {
            LocalEquipmentTicketKind.Book=>command.Method==LocalEquipmentCraftMethod.Ticket,
            LocalEquipmentTicketKind.ProtectReinforce=>command.ProtectionSlot==ticketRow.Slot && command.Method==LocalEquipmentCraftMethod.Reinforce,
            LocalEquipmentTicketKind.ProtectAmplify=>command.ProtectionSlot==ticketRow.Slot && command.Method==LocalEquipmentCraftMethod.Amplify,
            LocalEquipmentTicketKind.Reinforce or LocalEquipmentTicketKind.PortableReinforce=>command.Method==LocalEquipmentCraftMethod.Reinforce,
            LocalEquipmentTicketKind.Amplify or LocalEquipmentTicketKind.PortableAmplify=>command.Method==LocalEquipmentCraftMethod.Amplify,
            LocalEquipmentTicketKind.Forge or LocalEquipmentTicketKind.PortableForge=>command.Method==LocalEquipmentCraftMethod.Forge,
            LocalEquipmentTicketKind.PortableInherit=>command.Method==LocalEquipmentCraftMethod.Inherit,
            LocalEquipmentTicketKind.PortableTextureChange=>command.Method==LocalEquipmentCraftMethod.TextureChange,
            _=>false
        };
        if(!matches || command.BookAction>=0 && ticket.Kind!=LocalEquipmentTicketKind.Book
            || command.BookItemId is {} bookId && (ticket.Kind!=LocalEquipmentTicketKind.Book || bookId!=ticket.TemplateId))
            throw new InvalidDataException("Crafting consumable differs from the requested equipment action");
        if(!ConsumableApplies(character,definition,ticket))
            throw new InvalidDataException("Character or equipment is outside the consumable's permitted levels or target list");
    }
    private static bool ConsumableApplies(LocalCharacter character,LocalEquipmentCraftEquipmentDefinition definition,
        LocalEquipmentTicketDefinition ticket)
        =>character.Level>=ticket.MinimumCharacterLevel && character.Level<=ticket.MaximumCharacterLevel
            && definition.MinimumLevel>=ticket.MinimumEquipmentLevel && definition.MinimumLevel<=ticket.MaximumEquipmentLevel
            && definition.TargetEquipmentSlot is >=12 and <=25 and not (13 or 24)
            && (ticket.TargetIds.IsEmpty || ticket.TargetIds.Contains(definition.TemplateId));
    private static (bool Succeeded,byte Level) RollEquipmentTicket(LocalEquipmentTicketDefinition ticket,
        LocalItemAsset source,LocalEquipmentCraftEquipmentDefinition definition,byte old,int draw)
    {
        if(ticket.RandomValues.IsDefaultOrEmpty)
            return draw<ticket.ChancePercent*1000?(true,ticket.Level):(false,old);
        bool slot=ticket.RandomSlot switch
        {
            0=>true,1=>definition.TargetEquipmentSlot==12,2=>definition.TargetEquipmentSlot is >=14 and <=18,
            3=>definition.TargetEquipmentSlot is >=19 and <=21,6=>definition.TargetEquipmentSlot==25,_=>false
        };
        // er_seal 校验装备当前封装位，不涉及魔法封印词条。
        bool seal=ticket.RandomSeal switch {0=>true,1=>source.Attributes.Binding==1,2=>source.Attributes.Binding==0,_=>false};
        if(!slot || !seal || !ticket.RandomRarities.Contains(definition.Rarity))
            throw new InvalidDataException("Random equipment ticket target does not meet grade, part or seal restrictions");
        // er_enchant 是十万分比。未分配的区间（如 2683049 的最后 800 档）消耗券并保持原等级。
        foreach(var (level,weight) in ticket.RandomValues)
        {
            if(draw<weight)return (true,checked((byte)level));
            draw-=weight;
        }
        return (false,old);
    }
    private static LocalEquipmentCraftPlan PlanTicket(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalEquipmentCraftCommand command,LocalItemAsset source,LocalEquipmentCraftEquipmentDefinition definition,
        LocalItemAsset ticketRow,LocalEquipmentTicketDefinition ticket,int draw,int rewardSeed)
    {
        if(draw is <0 or >=100000 || ticket.ChancePercent is <1 or >100)
            throw new InvalidDataException("Equipment ticket random draw or probability is invalid");
        byte old=ticket.Kind==LocalEquipmentTicketKind.Forge?source.Attributes.Forge:source.Attributes.Reinforcement;
        if(ticket.Kind is LocalEquipmentTicketKind.Reinforce or LocalEquipmentTicketKind.Amplify or LocalEquipmentTicketKind.Forge
            && ticket.RandomValues.IsDefaultOrEmpty && old>=ticket.Level)
            throw new InvalidDataException("Fixed ticket must raise the current equipment level");
        byte newLevel,newType=source.Attributes.AmplificationType;
        // Probability tickets roll here; a failed roll keeps the current level,
        // consumes the ticket and reports result code 1 like the reference server.
        bool succeeded;
        switch(ticket.Kind)
        {
            case LocalEquipmentTicketKind.Reinforce:
                if(!definition.CanReinforce || source.Attributes.AmplificationType!=0)
                    throw new InvalidDataException("Equipment target cannot receive a reinforcement ticket");
                (succeeded,newLevel)=RollEquipmentTicket(ticket,source,definition,old,draw);
                newType=0;break;
            case LocalEquipmentTicketKind.Amplify:
                if(!definition.CanAmplify || source.Attributes.AmplificationType is <1 or >4)
                    throw new InvalidDataException("Equipment target cannot receive an amplification ticket");
                (succeeded,newLevel)=RollEquipmentTicket(ticket,source,definition,old,draw);break;
            case LocalEquipmentTicketKind.Forge:
                if(!definition.CanForge || source.Template.Kind!=LocalItemKind.Weapon || ticket.Level>8)
                    throw new InvalidDataException("Equipment target cannot receive a forging ticket");
                (succeeded,newLevel)=RollEquipmentTicket(ticket,source,definition,old,draw);break;
            case LocalEquipmentTicketKind.Book:
                succeeded=true;
                // The registered action decides whether the book cleans, twists or
                // rewrites an existing amplification. Level stays untouched unless
                // the random upgrade action supplies its own weighted levels.
                if(definition.MinimumLevel<ticket.BookMinimumLevel)
                {
                    var error=new InvalidDataException("Equipment level is below the amplification book minimum");
                    error.Data[nameof(LocalEquipmentBookLevel)]=new LocalEquipmentBookLevel(ticket.BookMinimumLevel,definition.MinimumLevel);
                    throw error;
                }
                if(!definition.CanAmplify || definition.Rarity is <2 or >7 || definition.TargetEquipmentSlot is <12 or >25 or 13)
                    throw new InvalidDataException("Equipment target is not eligible for the amplification book");
                int action=command.BookAction>=0?command.BookAction:ticket.BookAction;
                if(ticket.BookAction<0)
                    throw new InvalidDataException("Amplification book registration is unavailable");
                if(action is <0 or >2 || action!=ticket.BookAction)
                    throw new InvalidDataException("Amplification book action differs from its registration");
                if(action==0 && (source.Attributes.AmplificationType!=0 || source.Attributes.Reinforcement!=0)
                    || action==1 && (source.Attributes.AmplificationType is <1 or >4
                        || source.Attributes.Reinforcement>ticket.BookMaximumUpgradeLevel))
                    throw new InvalidDataException("Equipment target cannot receive this amplification book");
                newType=BookType(ticket,command,source,rewardSeed);
                newLevel=action==2?BookLevel(ticket,draw):source.Attributes.Reinforcement;break;
            default:throw new InvalidDataException("Unsupported equipment ticket kind");
        }
        uint consumed=checked((uint)ticket.BookMaterialCount);
        if(consumed==0 || ticketRow.Count<consumed)
            throw new InvalidDataException("Equipment ticket stack cannot cover its material count");
        var debits=ImmutableArray.Create(new LocalAssetDebit(ticketRow.InstanceId,consumed,ticketRow));
        var next=LocalAssetMutations.PlanChange(account,before,debits,ImmutableArray<LocalAssetGrant>.Empty,new(Gold:0));
        var attributes=ticket.Kind switch
        {
            LocalEquipmentTicketKind.Book=>source.Attributes with {Reinforcement=newLevel,AmplificationType=newType,InitialAmplification=false},
            LocalEquipmentTicketKind.Forge=>source.Attributes with {Forge=newLevel},
            _=>source.Attributes with {Reinforcement=newLevel,AmplificationType=newType}
        };
        if(ticket.Kind==LocalEquipmentTicketKind.Reinforce&&succeeded&&newLevel>=11)
            attributes=attributes with {Reinforce11=0,Reinforce12=newLevel>=12?(byte)0:attributes.Reinforce12};
        next=LocalItemRules.WithItems(next,LocalItemRules.All(next).Select(row=>row.InstanceId==source.InstanceId?WithAttributes(row,attributes):row));
        uint remaining=LocalItemRules.All(next).SingleOrDefault(row=>row.InstanceId==ticketRow.InstanceId)?.Count??0;
        var result=new LocalEquipmentCraftResult(succeeded,old,newLevel,checked((byte)(succeeded?0:1)),
            checked((short)ticketRow.Slot),remaining,ticketRow.Template.TemplateId){Consumable=ticket.Kind};
        var quote=new LocalEquipmentCraftQuote(0,ticketRow.Template.TemplateId,consumed,0,1,0,ImmutableDictionary<uint,uint>.Empty)
            {ResourceHash=ticket.ResourceHash};
        string key=Key(before);
        var input=new LocalEquipmentCraftInput(command,source.InstanceId,draw,quote,source.Template.ResourceHash,""){RewardSeed=rewardSeed};
        next=next with {Receipts=next.Receipts.Add(key,new(key,JsonSerializer.Serialize(input),JsonSerializer.Serialize(result)))};
        return new(next,result);
    }
    // The registration names the attribute option. Option 5 lets the client name
    // one of the four attributes; option 6 draws from the archive's global weights;
    // options 1..4 are fixed. A twist or upgrade may never keep the existing one.
    private static byte BookType(LocalEquipmentTicketDefinition ticket,LocalEquipmentCraftCommand command,LocalItemAsset source,int rewardSeed)
    {
        byte old=source.Attributes.AmplificationType;
        int selected=command.Selection;
        if(ticket.BookOption==6)
        {
            long total=0;foreach(var pair in ticket.BookTypeWeights)if(pair.Value!=old)total+=pair.Weight;
            if(total<=0)throw new InvalidDataException("Amplification book random attributes are unavailable");
            long target=(long)(unchecked((uint)rewardSeed)&int.MaxValue)%total;
            foreach(var pair in ticket.BookTypeWeights)
            {
                if(pair.Value==old)continue;
                target-=pair.Weight;
                if(target<0)return checked((byte)pair.Value);
            }
            throw new InvalidDataException("Amplification book attribute draw is outside the registered weights");
        }
        int type=ticket.BookOption==5?selected:ticket.BookOption;
        if(type is <1 or >4)throw new InvalidDataException("Amplification book option is invalid");
        if(ticket.BookOption!=5 && selected!=0 && selected!=type)
            throw new InvalidDataException("Amplification book option differs from its resource");
        if(old==type)throw new InvalidDataException("Amplification book cannot select the existing attribute");
        return checked((byte)type);
    }
    private static byte BookLevel(LocalEquipmentTicketDefinition ticket,int draw)
    {
        long total=0;foreach(var pair in ticket.RandomValues)total+=pair.Weight;
        if(total<=0)throw new InvalidDataException("Equipment ticket random values are unavailable");
        long target=(long)draw*total/100000;long cumulative=0;
        foreach(var pair in ticket.RandomValues){cumulative+=pair.Weight;if(target<cumulative)return checked((byte)pair.Value);}
        return checked((byte)ticket.RandomValues[^1].Value);
    }
    private static int RemodelPenaltyLoss(ImmutableArray<(int Loss,int Weight)> penalties,int seed)
    {
        if(penalties.IsDefaultOrEmpty)return 0;
        long total=0;
        foreach(var penalty in penalties)
        {
            if(penalty.Loss is < -1 or >31 || penalty.Weight is <=0 or >100000)
                throw new InvalidDataException("Remodel penalty is invalid");
            total+=penalty.Weight;
        }
        if(total!=100000)throw new InvalidDataException("Remodel penalty weights are incomplete");
        long target=(long)(unchecked((uint)seed)&int.MaxValue)%total,cumulative=0;
        foreach(var penalty in penalties){cumulative+=penalty.Weight;if(target<cumulative)return penalty.Loss;}
        return penalties[^1].Loss;
    }
    // 强化、增幅碎掉的史诗按收据里冻结的种子算出碎片，和材料返还在同一事务入账。
    public static ImmutableDictionary<uint,uint>? DestroyedPieces(LocalAssetsSnapshot before,LocalAssetsSnapshot next,
        ILocalEquipmentCraftCatalog catalog)
    {
        if(!next.Receipts.TryGetValue(Key(before),out var receipt)
            || JsonSerializer.Deserialize<LocalEquipmentCraftResult>(receipt.Result) is not {ResultCode:3}
            || JsonSerializer.Deserialize<LocalEquipmentCraftInput>(receipt.Input) is not
                {Command.Method:LocalEquipmentCraftMethod.Reinforce or LocalEquipmentCraftMethod.Amplify} input)return null;
        uint template=LocalItemRules.All(before).Single(row=>row.InstanceId==input.InstanceId).Template.TemplateId;
        return catalog.DestructionPieces(template,input.RewardSeed) is {} pieces
            ?ImmutableDictionary<uint,uint>.Empty.Add(pieces.Piece,pieces.Count):null;
    }
    public static ImmutableHashSet<Guid> ValidateTransition(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacter character,
        LocalAssetsSnapshot next,ILocalEquipmentCraftCatalog? catalog,ILocalItemTemplates? templates)
    {
        var added=LocalReceiptAdditions.Enumerate(before,next,prefix:Prefix).ToArray();
        if(added.Length==0)return [];
        if(catalog is null || templates is null || added.Length!=1 || added[0].Key!=Key(before)
            || added[0].Value.Input.Length>65536 || added[0].Value.Result.Length>65536 || character!=account.Selected)
            throw new InvalidDataException("Equipment crafting requires its dedicated frozen catalog transaction");
        LocalEquipmentCraftInput input;
        try{input=JsonSerializer.Deserialize<LocalEquipmentCraftInput>(added[0].Value.Input)??throw new JsonException();}
        catch(JsonException ex){throw new InvalidDataException("Crafting receipt is invalid",ex);}
        if(input.Command is null || input.Quote is null)throw new InvalidDataException("Crafting receipt omitted its frozen operation");
        var plan=Plan(account,before,input.Command,catalog,templates,input.Draw,input.RewardSeed,input.GuildBuffs);
        if(!LocalItemRules.SameAssets(plan.Assets,next))throw new InvalidDataException("Crafting result differs from the exact frozen cost, outcome or resources");
        return input.Inheritance is {} transfer
            ?ImmutableHashSet.Create(input.InstanceId,transfer.Target):ImmutableHashSet.Create(input.InstanceId);
    }
}
