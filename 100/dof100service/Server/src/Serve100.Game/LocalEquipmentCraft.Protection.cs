using System.Collections.Immutable;

namespace Serve100.Game;

public static partial class LocalEquipmentCraftRules
{
    private static LocalItemAsset? ResolveProtection(LocalCharacter character,LocalAssetsSnapshot before,
        LocalEquipmentCraftCommand command,LocalItemAsset source,LocalEquipmentCraftEquipmentDefinition equipment,
        LocalEquipmentCraftQuote quote,ILocalEquipmentCraftCatalog catalog,ImmutableArray<LocalItemAsset> inventory)
    {
        if(command.ProtectionSlot<0)
        {
            if(quote.PenaltyType==3 && (source.Attributes.Amalgamation!=0 || source.Attributes.FusionSource is not null
                || source.Attributes.DisjointRestricted || character.Gameplay.BuffRegistration?.Items.Values.Contains(source.InstanceId)==true))
                throw new InvalidDataException("Fused, disassembly-restricted or buff equipment requires protection against destruction");
            return null;
        }
        if(quote.PenaltyType!=3)
            throw new InvalidDataException("Protection requires a stage with a destruction penalty");
        var row=inventory.SingleOrDefault(x=>x.Location==0 && x.Slot==command.ProtectionSlot);
        if(row is null || row.Template.Kind!=LocalItemKind.Stackable
            || catalog.FindEquipmentTicket(row.Template.TemplateId) is not {Kind:LocalEquipmentTicketKind.ProtectReinforce or LocalEquipmentTicketKind.ProtectAmplify} ticket)
            throw new InvalidDataException("The selected slot does not contain an equipment protection ticket");
        RequireConsumable(character,before,command,source,equipment,row,ticket);
        return row;
    }
}
