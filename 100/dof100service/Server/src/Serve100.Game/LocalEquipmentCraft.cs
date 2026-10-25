using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public enum LocalEquipmentCraftMethod { Reinforce,Amplify,Forge,Enchant }
public sealed record LocalEquipmentCraftEquipmentDefinition(uint TemplateId,string ResourceHash,string EquipmentType,
    short TargetEquipmentSlot,int MinimumLevel,int Grade,int Rarity)
{
    public bool CanReinforce {get;init;}=true;
    public bool CanAmplify {get;init;}=true;
    public bool CanForge {get;init;}=true;
}
public sealed record LocalEquipmentCraftQuote(long Gold,uint MaterialId,uint MaterialCount,int FailureWeight,int PenaltyType,
    int PenaltyLoss,ImmutableDictionary<uint,uint> DestroyRewards)
{
    public string ResourceHash {get;init;}="";
}
public sealed record LocalEquipmentEnchantDefinition(uint BeadTemplateId,uint CardTemplateId,ImmutableArray<byte> UpgradeLevels,
    ImmutableArray<string> EquipmentTypes,ImmutableArray<uint> TargetTemplateIds,ImmutableArray<uint> LimitedTemplateIds,
    string ResourceHash,string CardResourceHash);
public interface ILocalEquipmentCraftCatalog
{
    LocalEquipmentCraftEquipmentDefinition? FindEquipment(uint template);
    LocalEquipmentEnchantDefinition? FindEnchant(uint template);
    LocalEquipmentCraftQuote QuoteUpgrade(LocalEquipmentCraftEquipmentDefinition equipment,byte currentLevel,LocalEquipmentCraftMethod method);
    LocalEquipmentCraftQuote QuoteForge(LocalEquipmentCraftEquipmentDefinition equipment,byte currentLevel);
    void RequireAccess(LocalCharacter character,LocalEquipmentCraftCommand command);
    ImmutableDictionary<uint,uint> DestructionRewards(LocalEquipmentCraftEquipmentDefinition equipment,int seed)
        =>ImmutableDictionary<uint,uint>.Empty;
    ImmutableArray<ImmutableDictionary<uint,uint>> DestructionCapacityOptions(LocalEquipmentCraftEquipmentDefinition equipment)
        =>[DestructionRewards(equipment,0)];
}
public sealed record LocalEquipmentCraftCommand(ushort Sequence,LocalEquipmentCraftMethod Method,byte List,ushort Slot,uint TemplateId,
    short MaterialSlot=-1,short ProtectionSlot=-1,short Npc=-1,short NpcMaterialSlot=-1,byte SourceList=0,ushort SourceSlot=65535,
    int Selection=-1,string DisplayName="",byte Mode=0) : SessionCommand;
public sealed record LocalEquipmentCraftInput(LocalEquipmentCraftCommand Command,Guid InstanceId,int Draw,
    LocalEquipmentCraftQuote Quote,string SourceHash,string EnchantHash)
{
    public int RewardSeed {get;init;}
}
public sealed record LocalEquipmentCraftResult(bool Succeeded,byte PreviousLevel,byte NewLevel,byte ResultCode,
    short MaterialSlot,uint MaterialRemaining,uint MaterialId,uint CardId=0,byte CardUpgrade=0);
public sealed record LocalEquipmentCraftPlan(LocalAssetsSnapshot Assets,LocalEquipmentCraftResult Result);

public static class LocalEquipmentCraftRules
{
    private const string Prefix="equipment-craft:";
    private static string Key(LocalAssetsSnapshot assets)=>$"{Prefix}{assets.CharacterId}:{checked(assets.Revision+1)}";
    public static void RequireTown(LocalAccountSnapshot account)
    {
        if(account.Phase!=LocalEntryPhase.TownReady || account.Selected is not {} c || !c.Gameplay.Initialized
            || c.Gameplay.Progression.Hp==0)throw new InvalidDataException("Equipment crafting requires a living ready town character");
    }
    // Only the known ordinary equipment fields may vary. Unknown detail and opaque
    // cores remain under their existing owner; crafting cannot erase them.
    public static bool Ordinary(LocalItemAsset row)
    {
        if(row.Template.Kind==LocalItemKind.Stackable || row.Raw119.Length!=119 || row.Detail.IsDefault || row.Attributes.MagicSeal is not null
            || row.Attributes.Locked || row.Attributes.ExpiresAt is not null || row.Attributes.AmplificationType>4
            || row.Attributes.AmplificationType==0 && row.Attributes.AmplificationValue!=0
            || row.Attributes.Enchantment==0 && row.Attributes.EnchantUpgradeCount!=0
            || row.Attributes.Reinforcement>31 || row.Attributes.Forge>8)return false;
        var raw=row.Raw119.ToArray();raw[10]=0;raw[19]=0;raw[20]=0;raw[21]=0;raw[0x57]=0;
        raw.AsSpan(14,5).Clear();
        // Native sockets belong to their owner: crafting only validates the
        // surrounding ordinary fields and never rewrites the socket block.
        raw.AsSpan(60,9).Clear();
        return row.Raw119[10]==row.Attributes.Reinforcement && row.Raw119[0x57]==row.Attributes.Forge
            && row.Raw119[19]==row.Attributes.AmplificationType
            && BinaryPrimitives.ReadUInt16LittleEndian(row.Raw119.AsSpan(20,2))==row.Attributes.AmplificationValue
            && BinaryPrimitives.ReadUInt32LittleEndian(row.Raw119.AsSpan(14,4))==row.Attributes.Enchantment
            && row.Raw119[18]==row.Attributes.EnchantUpgradeCount
            && LocalItemRules.OrdinaryNew(row with {Raw119=raw.ToImmutableArray(),Attributes=row.Attributes with
                {Reinforcement=0,Forge=0,AmplificationType=0,AmplificationValue=0,Enchantment=0,EnchantUpgradeCount=0}});
    }
    public static LocalItemAsset WithAttributes(LocalItemAsset item,LocalItemAttributes attributes)
    {
        var raw=item.Raw119.ToArray();raw[10]=attributes.Reinforcement;raw[0x57]=attributes.Forge;
        raw[19]=attributes.AmplificationType;BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(20),attributes.AmplificationValue);
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(14),attributes.Enchantment);raw[18]=attributes.EnchantUpgradeCount;
        return item with {Attributes=attributes,Raw119=raw.ToImmutableArray()};
    }
    public static LocalEquipmentCraftPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalEquipmentCraftCommand command,
        ILocalEquipmentCraftCatalog catalog,ILocalItemTemplates templates,int draw,int rewardSeed=0)
    {
        if(!before.Current(account))throw new LocalEntryLeaseException();RequireTown(account);catalog.RequireAccess(account.Selected!,command);
        if(command.List is not (0 or 3) || command.ProtectionSlot!=-1 || command.NpcMaterialSlot!=-1 || command.Mode!=0
            || command.Selection is not (-1 or 0) || !Enum.IsDefined(command.Method) || command.DisplayName is null || command.DisplayName.Length>256
            || command.MaterialSlot< -1)throw new InvalidDataException("Unsupported equipment crafting mode, ticket or context");
        var source=LocalItemRules.All(before).SingleOrDefault(row=>row.Location==command.List && row.Slot==command.Slot)
            ??throw new InvalidDataException("Crafting equipment slot is empty");
        if(!Ordinary(source) || source.Location==0 && source.Slot>LocalItemRules.BagLastSlot(source,before)
            || command.TemplateId!=0 && command.TemplateId!=source.Template.TemplateId || source.Attributes.Durability==0)
            throw new InvalidDataException("Crafting equipment is locked, broken, expired, unsupported or changed");
        var definition=catalog.FindEquipment(source.Template.TemplateId)??throw new InvalidDataException("Equipment crafting resource is unavailable");
        if(definition.TemplateId!=source.Template.TemplateId || definition.ResourceHash!=source.Template.ResourceHash)
            throw new InvalidDataException("Crafting equipment resource differs from the saved instance");
        LocalEquipmentCraftQuote quote;LocalItemAsset? bead=null;LocalEquipmentEnchantDefinition? enchant=null;
        ImmutableArray<ImmutableDictionary<uint,uint>> capacityOptions=[];
        byte old=command.Method==LocalEquipmentCraftMethod.Forge?source.Attributes.Forge:source.Attributes.Reinforcement;
        if(command.Method==LocalEquipmentCraftMethod.Enchant)
        {
            if(command.SourceList!=0 || command.SourceSlot==65535 || command.MaterialSlot!=-1)
                throw new InvalidDataException("Enchanting requires an ordinary inventory bead");
            bead=LocalItemRules.All(before).SingleOrDefault(row=>row.Location==0 && row.Slot==command.SourceSlot)
                ??throw new InvalidDataException("Enchanting bead slot is empty");
            enchant=catalog.FindEnchant(bead.Template.TemplateId)??throw new InvalidDataException("Enchanting bead resource is unavailable");
            if(bead.Raw119.Length!=119 || bead.Detail.IsDefault || bead.Count==0 || bead.Template.Kind!=LocalItemKind.Stackable || bead.Attributes.Locked
                || bead.Attributes.ExpiresAt is {} beadExpiry && beadExpiry<=DateTimeOffset.UtcNow.ToUnixTimeSeconds()
                || bead.Template.ResourceHash!=enchant.ResourceHash || !bead.Detail.IsEmpty
                || bead.Attributes.EnchantUpgradeCount!=bead.Raw119[18]
                || !LocalItemRules.OrdinaryNew(bead with {Attributes=bead.Attributes with {EnchantUpgradeCount=0},Raw119=bead.Raw119.SetItem(18,0)})
                || !enchant.UpgradeLevels.Contains(bead.Raw119[18]) || bead.InstanceId==source.InstanceId
                || !enchant.EquipmentTypes.Contains(definition.EquipmentType,StringComparer.OrdinalIgnoreCase)
                || !enchant.TargetTemplateIds.IsEmpty && !enchant.TargetTemplateIds.Contains(definition.TemplateId)
                || !enchant.LimitedTemplateIds.IsEmpty && !enchant.LimitedTemplateIds.Contains(definition.TemplateId))
                throw new InvalidDataException("Bead identity, upgrade or target equipment is not eligible");
            quote=new(0,bead.Template.TemplateId,1,0,1,0,ImmutableDictionary<uint,uint>.Empty){ResourceHash=enchant.ResourceHash};
        }
        else
        {
            if(source.Attributes.Durability!=source.Template.MaximumDurability
                || command.Method==LocalEquipmentCraftMethod.Forge && old>=8
                || command.Method is LocalEquipmentCraftMethod.Reinforce or LocalEquipmentCraftMethod.Amplify && old>=31
                || command.Method==LocalEquipmentCraftMethod.Forge && (source.Template.Kind!=LocalItemKind.Weapon || !definition.CanForge)
                || command.Method==LocalEquipmentCraftMethod.Reinforce && !definition.CanReinforce
                || command.Method==LocalEquipmentCraftMethod.Amplify && !definition.CanAmplify
                || command.Method==LocalEquipmentCraftMethod.Reinforce && source.Attributes.AmplificationType!=0
                || command.Method==LocalEquipmentCraftMethod.Amplify && (source.Attributes.AmplificationType is <1 or >4 || source.Attributes.AmplificationValue==0))
                throw new InvalidDataException("Equipment is not eligible for this crafting method");
            quote=command.Method==LocalEquipmentCraftMethod.Forge?catalog.QuoteForge(definition,old):catalog.QuoteUpgrade(definition,old,command.Method);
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
            || quote.ResourceHash is not {Length:64})throw new InvalidDataException("Crafting quote or random draw is invalid");
        if(before.Gold<quote.Gold)throw new InvalidDataException("Insufficient gold for equipment crafting");
        var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
        if(bead is not null)debits.Add(new(bead.InstanceId,1,bead));
        else
        {
            var materials=LocalItemRules.All(before).Where(row=>row.Location==0 && row.Template.Kind==LocalItemKind.Stackable
                && row.Template.TemplateId==quote.MaterialId && !row.Attributes.Locked && row.Attributes.ExpiresAt is null)
                .OrderBy(row=>row.Slot==command.MaterialSlot?0:1).ThenBy(row=>row.Slot).ToArray();
            if(command.MaterialSlot>=0 && !materials.Any(row=>row.Slot==command.MaterialSlot))
                throw new InvalidDataException("Requested crafting material slot differs from the resource cost");
            uint left=quote.MaterialCount;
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
                ReturnGrants(option),new(Gold:-quote.Gold));
            var rows=LocalItemRules.All(hypothetical);
            if(rows.Select(row=>(row.Location,row.Slot)).Distinct().Count()!=rows.Length)
                throw new InvalidDataException("Destruction return would duplicate a fixed material position");
            foreach(var row in rows)LocalItemRules.Validate(row,hypothetical,pending:row.InstanceId==Guid.Empty);
            LocalAssetCarryingRules.ValidateTransition(account,before,hypothetical);
        }
        bool success=draw>=quote.FailureWeight;byte level=success?checked((byte)(old+1)):quote.PenaltyType==2
            ?checked((byte)Math.Max(0,old-quote.PenaltyLoss)):quote.PenaltyType==3?(byte)0:old;
        bool destroyed=!success && quote.PenaltyType==3;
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
        var next=LocalAssetMutations.PlanChange(account,before,debits.ToImmutable(),grants.ToImmutable(),new(Gold:-quote.Gold));
        if(!destroyed)
        {
            var attributes=command.Method switch
            {
                LocalEquipmentCraftMethod.Enchant=>source.Attributes with {Enchantment=enchant!.CardTemplateId,EnchantUpgradeCount=bead!.Raw119[18]},
                LocalEquipmentCraftMethod.Forge=>source.Attributes with {Forge=level},
                _=>source.Attributes with {Reinforcement=level}
            };
            next=LocalItemRules.WithItems(next,LocalItemRules.All(next).Select(row=>row.InstanceId==source.InstanceId?WithAttributes(row,attributes):row));
        }
        var material=debits[0].Expected!;short materialSlot=checked((short)material.Slot);
        uint remaining=LocalItemRules.All(next).SingleOrDefault(row=>row.InstanceId==material.InstanceId)?.Count??0;
        var result=new LocalEquipmentCraftResult(success,old,command.Method==LocalEquipmentCraftMethod.Enchant?old:level,
            success?(byte)0:destroyed?(byte)3:quote.PenaltyType==2?(byte)2:(byte)1,materialSlot,remaining,quote.MaterialId,
            enchant?.CardTemplateId??0,bead?.Raw119[18]??0);
        string key=Key(before);var input=new LocalEquipmentCraftInput(command,source.InstanceId,draw,quote,source.Template.ResourceHash,enchant?.CardResourceHash??""){RewardSeed=rewardSeed};
        next=next with {Receipts=next.Receipts.Add(key,new(key,JsonSerializer.Serialize(input),JsonSerializer.Serialize(result)))};
        return new(next,result);
    }
    public static ImmutableHashSet<Guid> ValidateTransition(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacter character,
        LocalAssetsSnapshot next,ILocalEquipmentCraftCatalog? catalog,ILocalItemTemplates? templates)
    {
        var added=next.Receipts.Where(pair=>pair.Key.StartsWith(Prefix,StringComparison.Ordinal)&&!before.Receipts.ContainsKey(pair.Key)).ToArray();
        if(added.Length==0)return [];
        if(catalog is null || templates is null || added.Length!=1 || added[0].Key!=Key(before)
            || added[0].Value.Input.Length>65536 || added[0].Value.Result.Length>65536 || character!=account.Selected)
            throw new InvalidDataException("Equipment crafting requires its dedicated frozen catalog transaction");
        LocalEquipmentCraftInput input;
        try{input=JsonSerializer.Deserialize<LocalEquipmentCraftInput>(added[0].Value.Input)??throw new JsonException();}
        catch(JsonException ex){throw new InvalidDataException("Crafting receipt is invalid",ex);}
        if(input.Command is null || input.Quote is null)throw new InvalidDataException("Crafting receipt omitted its frozen operation");
        var plan=Plan(account,before,input.Command,catalog,templates,input.Draw,input.RewardSeed);
        if(!LocalItemRules.SameAssets(plan.Assets,next))throw new InvalidDataException("Crafting result differs from the exact frozen cost, outcome or resources");
        return ImmutableHashSet.Create(input.InstanceId);
    }
}
