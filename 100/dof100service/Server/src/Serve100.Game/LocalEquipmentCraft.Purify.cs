using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalPurifyDefinition(uint Count,string EquipmentHash,string MaterialHash);
public interface ILocalPurifyCatalog
{
    void PreparePurify(uint equipment,uint material);
    LocalPurifyDefinition? FindPurify(uint equipment,uint material);
}

public static partial class LocalEquipmentCraftRules
{
    private static LocalEquipmentCraftPlan PlanPurify(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalEquipmentCraftCommand command,ILocalEquipmentCraftCatalog catalog)
    {
        if(command.List!=0 || command.BookItemId is not {} materialId || catalog is not ILocalPurifyCatalog purify
            || purify.FindPurify(command.TemplateId,materialId) is not {} rule)
            throw new InvalidDataException("Purification material is not registered");
        var rows=LocalItemRules.All(before);
        var target=rows.SingleOrDefault(row=>row.Location==0 && row.Slot==command.Slot);
        var material=rows.SingleOrDefault(row=>row.Location==0 && row.Slot==command.MaterialSlot);
        if(target is null || target.Template.Kind==LocalItemKind.Stackable || target.Template.TemplateId!=command.TemplateId
            || target.Template.ResourceHash!=rule.EquipmentHash || !LocalItemQuickSlots.OpenInventory(target,before) || !Available(target)
            || !target.Attributes.InitialAmplification || target.Attributes.AmplificationType is <0x81 or >0x84)
            throw new InvalidDataException("Purification requires an available equipment instance with a saved hidden attribute");
        if(material is null || material.Template.Kind!=LocalItemKind.Stackable || material.Template.TemplateId!=materialId
            || material.Template.ResourceHash!=rule.MaterialHash || !LocalItemQuickSlots.OpenInventory(material,before)
            || !Available(material) || material.Count<rule.Count)
            throw new InvalidDataException("Purification material is unavailable");

        // C204 reveals the saved attribute. A legacy visible-only 0x80 has no roll to reveal.
        LocalItemRules.Validate(target,before);
        var attributes=target.Attributes with {AmplificationType=(byte)(target.Attributes.AmplificationType & 0x7F)};
        var raw=target.Raw119.ToArray();
        raw[19]=attributes.AmplificationType;
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(20),attributes.AmplificationValue);
        var revealed=target with {Attributes=attributes,Raw119=[..raw]};
        var next=LocalAssetMutations.PlanChange(account,before,[new(material.InstanceId,rule.Count,material)],[],new(Gold:0));
        next=LocalItemRules.WithItems(next,LocalItemRules.All(next).Select(row=>row.InstanceId==target.InstanceId?revealed:row));
        var result=new LocalEquipmentCraftResult(true,attributes.Reinforcement,attributes.Reinforcement,0,
            command.MaterialSlot,material.Count-rule.Count,materialId);
        var quote=new LocalEquipmentCraftQuote(0,materialId,rule.Count,0,1,0,ImmutableDictionary<uint,uint>.Empty)
            {ResourceHash=rule.MaterialHash};
        var input=new LocalEquipmentCraftInput(command,target.InstanceId,0,quote,rule.EquipmentHash,"");
        string key=Key(before);
        next=next with {Receipts=next.Receipts.Add(key,new(key,JsonSerializer.Serialize(input),JsonSerializer.Serialize(result)))};
        return new(next,result);
    }
}
