using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public static partial class LocalEquipmentCraftRules
{
    private static LocalEquipmentCraftPlan PlanInheritance(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalEquipmentCraftCommand command,ILocalEquipmentCraftCatalog catalog,ImmutableArray<LocalItemAsset> inventory)
    {
        if(command.List!=0 || command.SourceList!=0 || command.Slot==command.SourceSlot || command.MaterialSlot< -1
            || command.TemplateId==0 || command.InheritTargetId==0 || command.InheritDeviceId==0
            || command.ProtectionSlot!=-1 || command.Npc!=-1 || command.NpcMaterialSlot!=-1 || command.Selection!=-1
            || command.DisplayName!="" || command.Mode!=0 || command.RawMethod!=0 || command.BookAction!=-1 || command.BookItemId!=null)
            throw new InvalidDataException("Invalid portable inheritance request");

        var (source,from)=Equipment(command.Slot,command.TemplateId);
        var (target,to)=Equipment(command.SourceSlot,command.InheritTargetId);
        if(source.InstanceId==target.InstanceId || from.TargetEquipmentSlot!=to.TargetEquipmentSlot
            || from.EquipmentType!=to.EquipmentType || source.Template.Kind!=target.Template.Kind
            || from.TargetEquipmentSlot==12 && (string.IsNullOrEmpty(from.WeaponFamily) || from.WeaponFamily!=to.WeaponFamily)
            || to.Rarity is 4 or 6 && to.Tradable)
            throw new InvalidDataException("Inheritance needs compatible equipment and a non-tradable legendary or epic receiver");

        // Native portable inheritance names the device template. Resolve it
        // only against the owner's real inventory and freeze the exact UID.
        var ticket=catalog.FindEquipmentTicket(command.InheritDeviceId);
        if(ticket is not {Kind:LocalEquipmentTicketKind.PortableInherit} || ticket.TemplateId!=command.InheritDeviceId)
            throw new InvalidDataException("A portable inheritance device is required");
        var device=PortableDevice(inventory,before,ticket.TemplateId,command.MaterialSlot);
        RequireConsumable(account.Selected!,before,command,source,from,device,ticket);
        RequireConsumable(account.Selected!,before,command,target,to,device,ticket);
        var a=source.Attributes;
        if(a.Reinforcement<ticket.MinimumStage || a.Reinforcement>ticket.MaximumStage
            || a.AmplificationType!=0 && (!from.CanAmplify || !to.CanAmplify)
            || a.AmplificationType==0 && a.Reinforcement!=0 && (!from.CanReinforce || !to.CanReinforce)
            || a.Forge!=0 && (!from.CanForge || !to.CanForge)
            || a.Reinforcement==0 && a.AmplificationType==0 && a.Forge==0 && a.Enchantment==0 && source.Raw119[60]==0
                && a.Reinforce11==0 && a.Reinforce12==0)
            throw new InvalidDataException("Equipment has no transferable upgrades or cannot inherit these upgrades");

        var (stripped,inherited)=TransferCraft(source,target,a.Reinforcement,a.Forge,false);
        var next=LocalAssetMutations.PlanChange(account,before,[new(device.InstanceId,1,device)],[],new());
        next=LocalItemRules.WithItems(next,LocalItemRules.All(next).Select(row=>
            row.InstanceId==source.InstanceId?stripped:row.InstanceId==target.InstanceId?inherited:row));
        var result=new LocalEquipmentCraftResult(true,target.Attributes.Reinforcement,a.Reinforcement,0,checked((short)device.Slot),
            device.Count-1,ticket.TemplateId){Consumable=ticket.Kind};
        var quote=new LocalEquipmentCraftQuote(0,ticket.TemplateId,1,0,1,0,ImmutableDictionary<uint,uint>.Empty)
            {ResourceHash=ticket.ResourceHash};
        var input=new LocalEquipmentCraftInput(command,source.InstanceId,0,quote,from.ResourceHash,"")
            {Inheritance=new(target.InstanceId,device.InstanceId,to.ResourceHash)};
        string key=Key(before);
        next=next with {Receipts=next.Receipts.Add(key,new(key,JsonSerializer.Serialize(input),JsonSerializer.Serialize(result)))};
        return new(next,result);

        (LocalItemAsset Item,LocalEquipmentCraftEquipmentDefinition Definition) Equipment(ushort slot,uint id)
        {
            var item=inventory.SingleOrDefault(row=>row.Location==0 && row.Slot==slot);
            if(item is null || item.Template.TemplateId!=id || item.InstanceId==Guid.Empty || item.Count!=1
                || !LocalItemQuickSlots.OpenInventory(item,before) || !Craftable(item,true) || item.Attributes.Binding!=0
                || item.Template.MinimumLevel!=100 || item.Template.Kind==LocalItemKind.Equipment && !item.Template.WornSlotIsNative
                || item.Attributes.Forge!=0 && item.Template.Kind!=LocalItemKind.Weapon || !ValidSockets(item))
                throw new InvalidDataException("Inheritance equipment is missing, locked, sealed, expired or unsupported");
            var definition=catalog.FindEquipment(id);
            if(definition is null || definition.TemplateId!=id || definition.ResourceHash!=item.Template.ResourceHash
                || definition.MinimumLevel!=100 || definition.Rarity is not (3 or 4 or 6 or 7)
                || definition.TargetEquipmentSlot!=item.Template.WornSlot || definition.InheritanceRestricted
                || definition.CanRemodel || definition.RemodelGroup!=0)
                throw new InvalidDataException("Inheritance equipment does not match its eligible level 100 resource");
            return (item,definition);
        }
    }

    private static (LocalItemAsset Source,LocalItemAsset Target) TransferCraft(LocalItemAsset source,
        LocalItemAsset target,byte level,byte forge,bool carve)
    {
        var a=source.Attributes;
        // Transfer only the fields named by the native confirmation. Quality,
        // durability, mythology options, identity and binding stay on each item.
        var b=target.Attributes;
        var stripped=WithAttributes(source,a with
        {
            Reinforcement=0,Reinforce11=carve?a.Reinforce11:(byte)0,Reinforce12=carve?a.Reinforce12:(byte)0,AmplificationType=0,AmplificationValue=0,InitialAmplification=false,
            Forge=0,Enchantment=0,EnchantUpgradeCount=0,
            BanTransportStone=a.BanTransportStone && !a.InheritedTransportRestriction,InheritedTransportRestriction=false
        });
        var inherited=WithAttributes(target,b with
        {
            Reinforcement=level,Reinforce11=carve?(byte)0:a.Reinforce11,Reinforce12=carve?(byte)0:a.Reinforce12,
            AmplificationType=a.AmplificationType,AmplificationValue=a.AmplificationValue,
            InitialAmplification=a.InitialAmplification,Forge=forge,Enchantment=a.Enchantment,EnchantUpgradeCount=a.EnchantUpgradeCount,
            BanTransportStone=true,InheritedTransportRestriction=!b.BanTransportStone || b.InheritedTransportRestriction
        });
        var rawSource=stripped.Raw119.ToArray();
        var rawTarget=inherited.Raw119.ToArray();
        rawSource.AsSpan(60,9).CopyTo(rawTarget.AsSpan(60,9));
        rawSource.AsSpan(60,9).Clear();
        stripped=stripped with {Raw119=rawSource.ToImmutableArray()};
        inherited=inherited with {Raw119=rawTarget.ToImmutableArray()};

        return (stripped,inherited);
    }

    private static LocalItemAsset PortableDevice(ImmutableArray<LocalItemAsset> inventory,LocalAssetsSnapshot before,uint id,short slot)
    {
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var devices=inventory.Where(row=>row.Template.TemplateId==id && row.Template.Kind==LocalItemKind.Stackable
            && LocalItemQuickSlots.OpenInventory(row,before) && (slot<0 || row.Slot==slot)
            && !row.Attributes.Locked && (row.Attributes.ExpiresAt is null || row.Attributes.ExpiresAt>now)).Take(2).ToArray();
        if(devices.Length!=1 || devices[0].InstanceId==Guid.Empty || !LocalItemRules.OrdinaryNew(devices[0]))
            throw new InvalidDataException("Portable device is absent, ambiguous or unusable");
        return devices[0];
    }

    private static bool ValidSockets(LocalItemAsset item)
    {
        // C907 stores a count and two signed template IDs. Open empty
        // sockets use -1. Do not move unknown data in the same byte range.
        int count=item.Raw119[60];
        if(count==0)return item.Raw119.AsSpan(61,8).IndexOfAnyExcept((byte)0)<0;
        if(count>2 || item.Template.Kind!=LocalItemKind.Equipment)return false;
        int first=BinaryPrimitives.ReadInt32LittleEndian(item.Raw119.AsSpan(LocalEquipmentEmblemRules.FirstEmblemOffset,4));
        int second=BinaryPrimitives.ReadInt32LittleEndian(item.Raw119.AsSpan(LocalEquipmentEmblemRules.SecondEmblemOffset,4));
        return first is -1 or >0 && (second==-1 || count==2 && second>0);
    }
}
