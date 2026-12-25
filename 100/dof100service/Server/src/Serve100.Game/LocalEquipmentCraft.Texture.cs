using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalTextureCost(long Gold,uint MaterialId,uint MaterialCount,uint SoulId,uint SoulCount);
public sealed record LocalTextureChangeDefinition(LocalItemTemplate Source,LocalItemTemplate Output,LocalTextureCost Cost,string ResourceHash);
public sealed record LocalTextureChangeInput(uint TemplateId,uint OutputId,string OutputHash,string TableHash,
    ImmutableArray<LocalTexturePayment> Payments);
public sealed record LocalTexturePayment(Guid InstanceId,uint TemplateId,uint Count);

public static partial class LocalEquipmentCraftRules
{
    private static LocalEquipmentCraftPlan PlanTextureChange(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalEquipmentCraftCommand command,ILocalEquipmentCraftCatalog catalog,ImmutableArray<LocalItemAsset> inventory)
    {
        // C1538 names the bag slot, destination texture, and a device ID.
        // FFFFFFFF selects the NPC recipe. No price or output comes from the packet.
        if(command.List!=0 || command.TextureType>4 || command.TextureDeviceId==0 || command.TemplateId!=0
            || command.MaterialSlot!=-1 || command.ProtectionSlot!=-1 || command.Npc!=-1 || command.NpcMaterialSlot!=-1
            || command.SourceList!=0 || command.SourceSlot!=ushort.MaxValue || command.Selection!=-1 || command.Mode!=0
            || command.RawMethod!=0 || command.BookAction!=-1 || command.BookItemId!=null || command.DisplayName!=""
            || command.InheritDeviceId!=0 || command.InheritTargetId!=0)
            throw new InvalidDataException("Invalid armor texture conversion request");
        var item=inventory.SingleOrDefault(row=>row.Location==0 && row.Slot==command.Slot);
        if(item is null || item.InstanceId==Guid.Empty || item.Count!=1 || !LocalItemQuickSlots.OpenInventory(item,before)
            || item.Template is not {Kind:LocalItemKind.Equipment,WornSlotIsNative:true,WornSlot:>=14 and <=18}
            || !Craftable(item,true) || item.Attributes.Binding!=0 || item.Attributes.Amalgamation!=0 || !ValidSockets(item))
            throw new InvalidDataException("Armor for texture conversion is missing, locked, sealed, expired or unsupported");
        uint id=item.Template.TemplateId;
        var recipe=catalog.FindTexture(id,command.TextureType)??throw new InvalidDataException("Texture conversion is unavailable");
        var output=recipe.Output;
        if(recipe.Source.TemplateId!=id || recipe.Source.ResourceHash!=item.Template.ResourceHash
            || recipe.Source.MythologyHash!=item.Template.MythologyHash || recipe.Source.WornSlot!=item.Template.WornSlot
            || recipe.Source.MaximumDurability!=item.Template.MaximumDurability || output.TemplateId==id
            || !output.WornSlotIsNative || output.Kind!=LocalItemKind.Equipment || output.WornSlot!=item.Template.WornSlot
            || output.MinimumLevel!=item.Template.MinimumLevel || output.MythologyOptions!=item.Template.MythologyOptions
            || output.InitialSealed || !LocalItemRules.ValidTemplate(output))
            throw new InvalidDataException("Texture conversion source or destination metadata changed");

        var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
        var cost=recipe.Cost;
        var quote=new LocalEquipmentCraftQuote(cost.Gold,cost.MaterialId,cost.MaterialCount,0,1,0,ImmutableDictionary<uint,uint>.Empty)
            {ResourceHash=recipe.ResourceHash};
        LocalEquipmentTicketDefinition? ticket=null;
        if(command.TextureDeviceId==uint.MaxValue)
        {
            catalog.RequireAccess(account.Selected!,command);
            if(cost.Gold<=0 || before.Gold<cost.Gold || cost.MaterialId==cost.SoulId)
                throw new InvalidDataException("Invalid or unaffordable texture conversion cost");
            Charge(cost.MaterialId,cost.MaterialCount);Charge(cost.SoulId,cost.SoulCount);
        }
        else
        {
            ticket=catalog.FindEquipmentTicket(command.TextureDeviceId);
            if(ticket is not {Kind:LocalEquipmentTicketKind.PortableTextureChange} || ticket.TemplateId!=command.TextureDeviceId
                || item.Attributes.Reinforcement<ticket.MinimumStage || item.Attributes.Reinforcement>ticket.MaximumStage
                || catalog.FindEquipment(id) is not {} equipment)
                throw new InvalidDataException("Invalid portable texture converter");
            var device=PortableDevice(inventory,before,ticket.TemplateId,-1);
            RequireConsumable(account.Selected!,before,command,item,equipment,device,ticket);
            debits.Add(new(device.InstanceId,1,device));
            quote=quote with {Gold=0,MaterialId=ticket.TemplateId,MaterialCount=1,ResourceHash=ticket.ResourceHash};
        }

        // Material variants have different maximum durability. Full armor stays
        // full. A worn item cannot gain extra durability from switching materials.
        ushort durability=item.Attributes.Durability==item.Template.MaximumDurability
            ?output.MaximumDurability:Math.Min(item.Attributes.Durability,output.MaximumDurability);
        var attributes=item.Attributes with {Durability=durability,
            Mythology=item.Attributes.Mythology is {} options ? options with {SourceHash=output.MythologyHash!}:null};
        var converted=item with {Template=output,Attributes=attributes};
        LocalItemRules.Validate(converted,before);
        var next=LocalAssetMutations.PlanChange(account,before,debits.ToImmutable(),[],new(Gold:-quote.Gold));
        next=LocalItemRules.WithItems(next,LocalItemRules.All(next).Select(row=>row.InstanceId==item.InstanceId?converted:row));
        var first=debits[0].Expected!;
        var result=new LocalEquipmentCraftResult(true,attributes.Reinforcement,attributes.Reinforcement,0,
            checked((short)first.Slot),first.Count-debits[0].Count,first.Template.TemplateId){Consumable=ticket?.Kind};
        var payments=debits.Select(d=>new LocalTexturePayment(d.InstanceId,d.Expected!.Template.TemplateId,d.Count)).ToImmutableArray();
        var input=new LocalEquipmentCraftInput(command,item.InstanceId,0,quote,item.Template.ResourceHash,"")
            {TextureChange=new(id,output.TemplateId,output.ResourceHash,recipe.ResourceHash,payments)};
        string key=Key(before);
        next=next with {Receipts=next.Receipts.Add(key,new(key,JsonSerializer.Serialize(input),JsonSerializer.Serialize(result)))};
        return new(next,result);

        void Charge(uint template,uint amount)
        {
            if(template==0 || amount==0)throw new InvalidDataException("Invalid texture material");
            uint left=amount;
            foreach(var row in inventory.Where(row=>row.Template.TemplateId==template && row.Location==0
                && (LocalSharedMaterialRules.IsShared(row) || LocalItemQuickSlots.OpenInventory(row,before))
                && row.Attributes.ExpiresAt is null && LocalSharedMaterialRules.Plain(row)).OrderBy(row=>row.Slot))
            {
                uint take=Math.Min(left,row.Count);
                debits.Add(new(row.InstanceId,take,row));
                left-=take;if(left==0)return;
            }
            throw new InvalidDataException($"Insufficient armor texture material {template}");
        }
    }
}
