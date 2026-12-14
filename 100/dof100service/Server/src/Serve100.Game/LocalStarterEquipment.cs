using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Serve100.Game;

public static class LocalStarterEquipment
{
    private const uint InitialQuality=50000; // native new-character equipment in the matched creation capture

    public static bool Accepts(byte job,ushort slot,LocalItemTemplate item)=>job<16
        && slot is 12 or 14 or 15 or 16 or 17 or 18 && item.WornSlot==slot
        && (slot==12?item.Kind==LocalItemKind.Weapon:item.Kind==LocalItemKind.Equipment&&item.WornSlotIsNative)
        && item.MinimumLevel<=1 && (item.UsableJobs&(1<<job))!=0 && !item.InitialSealed
        && !item.PvfGiftItem && !item.CashPackage && !item.CashPackageReward && !item.AccountAfterFirstTrade
        && !item.CharmEnergy && item.MythologyHash is null && LocalItemRules.ValidTemplate(item);

    public static LocalAssetsSnapshot Materialize(LocalAssetsSnapshot empty,LocalCharacterTemplate template,Func<Guid> allocate)
    {
        if(template.StarterEquipment.IsDefault || template.StarterEquipment.Length>6
            || template.StarterEquipment.Select(item=>item.WornSlot).Distinct().Count()!=template.StarterEquipment.Length)
            throw new InvalidDataException("Invalid starter equipment slots");
        var rows=ImmutableArray.CreateBuilder<LocalItemAsset>(template.StarterEquipment.Length);
        foreach(var item in template.StarterEquipment)
        {
            if(!Accepts(template.Job,item.WornSlot,item))throw new InvalidDataException("Invalid starter equipment template");
            var attributes=new LocalItemAttributes(InitialQuality,item.MaximumDurability);
            var core=new byte[119];
            BinaryPrimitives.WriteUInt16LittleEndian(core,item.WornSlot);
            BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(2),item.TemplateId);
            BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(6),attributes.QualitySeed);
            BinaryPrimitives.WriteUInt16LittleEndian(core.AsSpan(11),attributes.Durability);
            var row=new LocalItemAsset(allocate(),item,1,3,item.WornSlot,attributes,core.ToImmutableArray(),[]);
            if(!LocalItemRules.OrdinaryNew(row))throw new InvalidDataException("Starter equipment must be ordinary equipment");
            LocalItemRules.Validate(row,empty);
            rows.Add(row);
        }
        return LocalItemRules.WithItems(empty,rows);
    }
}
