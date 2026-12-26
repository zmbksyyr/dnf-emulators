#nullable enable
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115Inventory
{
    public Cn110UnavailableItems.Result ReconcileUnavailableItems(CharacterRecord character) =>
        Cn110UnavailableItems.Reconcile(store, character, item =>
            RequiresBagQuarantine(item),
            item =>
            {
                if (Rule(item.Item) is { } equipment)
                {
                    if (equipment.Type == "[odd]") return null;
                    var shape = Shape(item.Item);
                    Cn115ShopInventory.SlotRange target;
                    if (shape == TownEquipmentCn115.Shape.Avatar)
                        target = new(1, 0, checked((short)AvatarLastSlot(character)));
                    else if (Cn115CreatureSlots.Range(equipment.Type, options.CreatureBagLastSlot) is { } pet && item.AvatarSuffix == 0)
                        target = new(7, checked((short)pet.First), checked((short)pet.Last));
                    else if (shape == TownEquipmentCn115.Shape.Ordinary && item.AvatarSuffix == 0)
                        target = new(0, 9, checked((short)options.EquipmentBagLastSlot));
                    else return null;
                    return CanPlace(character, item, new(target.Space, target.First)) ? target : null;
                }
                var script = Stackable(item.Item);
                if (script == null) return null;
                var rule = PvfStackableInventoryRules.Read(script);
                var destination = Cn115ShopInventory.StackableDestination(AccountCommonItemsEnabled, options, item.Item, rule);
                return destination.Space == 0 ? destination : null;
            });

    // This predicate is called only for saved space-0 rows. Personal and account vaults may
    // legitimately hold other categories; their rows are not passed through this filter.
    private bool RequiresBagQuarantine(InventoryItemRecord item)
    {
        var eq = Equipment(item.Item);
        if (eq == null && stackables == null) return false;
        var script = eq ?? Stackable(item.Item);
        // A missing catalogue entry is not evidence that an old slot is invalid.
        // Preserve its address instead of hiding it in space 254 on first login.
        if (script == null) return false;
        if (!script.Sections.TryGetProperty(eq == null ? "[stackable type]" : "[equipment type]", out var rows) ||
            rows.ValueKind != System.Text.Json.JsonValueKind.Array || rows.GetArrayLength() != 1 ||
            rows[0].ValueKind != System.Text.Json.JsonValueKind.Array || rows[0].GetArrayLength() == 0 ||
            rows[0][0].ValueKind != System.Text.Json.JsonValueKind.String) return false;
        string type = rows[0][0].GetString()!;
        // Feed, compass and odd equipment have dedicated legacy migrations after this pass.
        if (eq == null) return type == "[creature]";
        return type == "[creature]" || type.EndsWith(" avatar]", System.StringComparison.Ordinal) ||
               type.StartsWith("[artifact ", System.StringComparison.Ordinal);
    }
}
