#nullable enable
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115Inventory
{
    // CN-1.0.4-L1225. Migrate existing bag instances before the login inventory snapshot.
    public int RestoreMisplacedQuestItems(CharacterRecord character)
    {
        if (stackables == null) return 0;
        var bag = store.List(character.AccountId, character.Id).Where(i => i.Address.Space == 0).ToArray();
        var occupied = bag.Select(i => i.Address.Slot).ToHashSet();
        var moves = new List<(InventoryItemRecord Item, ItemAddress Destination)>();
        foreach (var item in bag)
        {
            if (item.Item <= 2 || item.Address.Slot < 3 || item.State.Length != 212) continue;
            var script = Stackable(item.Item);
            if (script == null) continue;
            PvfStackableInventoryRules.Rule rule;
            try { rule = PvfStackableInventoryRules.Read(script); }
            catch (InvalidDataException) { continue; }
            if (rule.Type != "[quest]") continue;

            var target = Cn115ShopInventory.StackableDestination(AccountCommonItemsEnabled, options, item.Item, rule);
            if (target.Space != 0 || (item.Address.Slot >= target.First && item.Address.Slot <= target.Last)) continue;
            for (int slot = target.First; slot <= target.Last; slot++)
            {
                if (!occupied.Add((short)slot)) continue;
                moves.Add((item, new ItemAddress(0, (short)slot)));
                break;
            }
        }
        return moves.Count != 0 && store.Relocate(character.AccountId, character.Id, moves) ? moves.Count : 0;
    }
}
