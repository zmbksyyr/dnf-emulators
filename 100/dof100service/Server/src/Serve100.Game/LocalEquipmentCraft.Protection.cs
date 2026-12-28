using System.Collections.Immutable;

namespace Serve100.Game;

public static partial class LocalEquipmentCraftRules
{
    internal static IEnumerable<LocalItemAsset> ProtectionCandidates(LocalAssetsSnapshot before,
        LocalEquipmentCraftCommand command,ImmutableArray<LocalItemAsset> inventory)
        =>inventory.Where(row=>row.Template.Kind==LocalItemKind.Stackable && row.Template.FirstBagSlot is 65 or 121
            && row.Slot!=command.MaterialSlot && LocalItemQuickSlots.OpenInventory(row,before) && Available(row));

    private static (LocalItemAsset? Item,byte Floor) ResolveProtection(LocalCharacter character,LocalAssetsSnapshot before,
        LocalEquipmentCraftCommand command,LocalItemAsset source,LocalEquipmentCraftEquipmentDefinition equipment,
        LocalEquipmentCraftQuote quote,ILocalEquipmentCraftCatalog catalog,ImmutableArray<LocalItemAsset> inventory)
    {
        int old=source.Attributes.Reinforcement;
        bool Applies(LocalEquipmentTicketDefinition rule)=>old>=rule.Level && (quote.PenaltyType==3
            || rule.Level>0 && quote.PenaltyType==2 && old-quote.PenaltyLoss<rule.Level);
        if(command.ProtectionSlot<0)
        {
            if(quote.PenaltyType==1)return default;
            // C80 未指定槽时，按券面“持有”规则在角色背包内选券。超级券优先，其次按到期时间和槽号。
            var kind=command.Method==LocalEquipmentCraftMethod.Reinforce
                ?LocalEquipmentTicketKind.ProtectReinforce:LocalEquipmentTicketKind.ProtectAmplify;
            var automatic=ProtectionCandidates(before,command,inventory)
                .Select(item=>(Item:item,Ticket:catalog.FindEquipmentTicket(item.Template.TemplateId)))
                .Where(pair=>pair.Ticket is {} candidate && candidate.Kind==kind && Applies(candidate)
                    && ConsumableApplies(character,equipment,candidate))
                .OrderByDescending(pair=>pair.Ticket!.Level)
                .ThenBy(pair=>pair.Item.Attributes.ExpiresAt??long.MaxValue).ThenBy(pair=>pair.Item.Slot)
                .Select(pair=>pair.Item).FirstOrDefault();
            if(automatic is not null)command=command with {ProtectionSlot=checked((short)automatic.Slot)};
            else if(quote.PenaltyType==3 && (source.Attributes.Amalgamation!=0 || source.Attributes.FusionSource is not null
                || source.Attributes.DisjointRestricted || character.Gameplay.BuffRegistration?.Items.Values.Contains(source.InstanceId)==true))
                throw new InvalidDataException("Fused, disassembly-restricted or buff equipment requires protection against destruction");
            else return default;
        }
        var row=inventory.SingleOrDefault(x=>x.Location==0 && x.Slot==command.ProtectionSlot);
        if(row is null || row.Template.Kind!=LocalItemKind.Stackable
            || catalog.FindEquipmentTicket(row.Template.TemplateId) is not {Kind:LocalEquipmentTicketKind.ProtectReinforce or LocalEquipmentTicketKind.ProtectAmplify} ticket)
            throw new InvalidDataException("The selected slot does not contain an equipment protection ticket");
        RequireConsumable(character,before,command,source,equipment,row,ticket);
        if(!Applies(ticket))throw new InvalidDataException("Protection does not apply to this upgrade penalty");
        return (row,ticket.Level);
    }
}
