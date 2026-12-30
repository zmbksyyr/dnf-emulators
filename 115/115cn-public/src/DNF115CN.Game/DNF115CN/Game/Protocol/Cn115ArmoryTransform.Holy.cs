using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115ArmoryTransform
{
    private static readonly short[] HolySlots = [14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 25];

    public bool RequiresHolyTown(EquipmentArmoryTransformCn115.Request request) =>
        request.Items.Any(c => Cn115HolyEquipmentCatalog.IsBaseItem(c.Item) ||
            (c.EquipmentSlot is >= 14 and <= 18 && inventory.Armory.Catalog.IsHolyEnabled(c.Item)));

    public InventoryUseResult Unseal(CharacterRecord character, string key, byte[] identity, byte[] response)
    {
        var replay = store.FindUse(character.AccountId, character.Id, key, identity);
        if (replay != null) return replay;
        inventory.Armory.Initialize(character);
        var change = PlanHoly(character, store.List(character.AccountId, character.Id), 0);
        return CommitHoly(character, key, identity, response, change, [], []);
    }

    // C2474 has no selector. C2260 can also be the first operation, but then
    // the requested suit must be the one established by the five worn pieces.
    private HolyArmoryChange PlanHoly(CharacterRecord character, IReadOnlyList<InventoryItemRecord> items, int target)
    {
        var catalog = inventory.Armory.Catalog;
        if (character.Level < 115 || !catalog.HasHolySets)
            throw new InvalidDataException("Holy armory requires level 115 and a matching PVF");
        int current = store.ArmoryHolyPartSet(character.AccountId, character.Id);
        if (current != 0 && !Cn115HolyEquipmentCatalog.IsHolySetIndex(current))
            throw new InvalidDataException("Invalid active holy set");

        var worn = items.Where(i => i.Address.Space == 3 && HolySlots.Contains(i.Address.Slot))
            .OrderBy(i => i.Address.Slot).ToArray();
        if (!worn.Select(i => i.Address.Slot).SequenceEqual(HolySlots))
            throw new InvalidDataException("Missing equipped holy prerequisite");
        int suit = 0;
        bool basic = Cn115HolyEquipmentCatalog.IsBaseItem(worn[0].Item);
        foreach (var item in worn)
        {
            short slot = item.Address.Slot;
            var source = Fitted(item.Item, slot);
            if (item.Instance <= 0 || item.State.Length != 212 ||
                BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(2)) != item.Item ||
                Cn115ItemExpiration.IsExpired(item.State, null, DateTimeOffset.UtcNow, options.LocalPermanentItems))
                throw new InvalidDataException("Invalid equipped holy prerequisite");
            if (slot <= 18)
            {
                int set = checked((int)PvfNpcShopCatalog.Scalar(source, "[part set index]"));
                if (slot == 14) suit = set;
                bool isBase = Cn115HolyEquipmentCatalog.TryGetSet(item.Item, out int baseSet);
                if (set != suit || !Cn115HolyEquipmentCatalog.IsHolySetIndex(set) || isBase != basic ||
                    (isBase ? current == 0 || baseSet != set : !catalog.IsAscended(source)))
                    throw new InvalidDataException("Five matching ascended armor pieces are required");
            }
            else
            {
                string? rarity = PvfEquipmentArmory.Rarity(source);
                if (slot <= 21 ? rarity != "primeval" : rarity is not ("epic" or "primeval"))
                    throw new InvalidDataException("Invalid accessory or special equipment rarity");
            }
        }
        if (target == 0) target = current == 0 ? suit : current;
        if (current == 0 && target != suit)
            throw new InvalidDataException("First holy designation must match equipped armor");
        return new HolyArmoryChange(current, target, Cn115HolyEquipmentCatalog.AllBaseItems, worn);
    }

    private PvfContentRecord Fitted(uint id, short slot)
    {
        if (inventory.Equipment(id) is not { } item || inventory.Rule(id) is not { MinimumLevel: 115 } rule ||
            rule.Type != Cn115EquipmentSlots.Type(slot))
            throw new InvalidDataException("Invalid level or slot for holy equipment");
        return item;
    }

    private InventoryUseResult SwitchHoly(CharacterRecord character, string key, byte[] identity,
        EquipmentArmoryTransformCn115.Request request, IReadOnlyList<InventoryItemRecord> items,
        Dictionary<uint, uint> available)
    {
        if (!Cn115HolyEquipmentCatalog.TryGetSet(request.Items[0].Item, out int target))
            throw new InvalidDataException("Cannot combine paid and holy transformations");
        var change = PlanHoly(character, items, target);
        var worn = change.Worn.ToDictionary(i => i.Address.Slot);
        var armor = change.Worn.Take(5).Select(i => i.Item).ToArray();
        var replacements = new List<EquipmentReplacement>();
        var returns = new List<ArmoryChange>();
        foreach (var choice in request.Items)
        {
            if (choice.Space != 3 || choice.EquipmentSlot != choice.Slot ||
                !worn.TryGetValue(choice.Slot, out var before) ||
                !Cn115HolyEquipmentCatalog.TryGetSet(choice.Item, out int set) || set != target)
                throw new InvalidDataException("Holy conversion requires one suit and worn sources only");
            var source = Fitted(before.Item, choice.Slot);
            var next = Fitted(choice.Item, choice.Slot);
            CheckSource(before, source, true);
            if (PvfNpcShopCatalog.Scalar(next, "[part set index]") != target ||
                PvfEquipmentArmory.Rarity(source) != PvfEquipmentArmory.Rarity(next))
                throw new InvalidDataException("Invalid holy set or change of rarity");
            if (before.Item == choice.Item) continue;

            byte[] state = before.State.ToArray();
            BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(2), choice.Item);
            bool journalOnly = (state[123] & 0x10) != 0 || Training?.Restrictions?.JournalOnly(before) == true;
            if (journalOnly) state[123] |= 0x10;
            state = Cn110EquipmentWave2.MarkArmory(state);
            if (!inventory.CanPlace(character, before with { Item = choice.Item, State = state }, before.Address))
                throw new InvalidDataException("Character cannot wear the holy equipment");
            replacements.Add(new EquipmentReplacement(before, state));
            if (choice.Slot <= 18) armor[choice.Slot - 14] = choice.Item;
            if (!journalOnly && !Cn115HolyEquipmentCatalog.IsBaseItem(before.Item))
            {
                uint count = available.GetValueOrDefault(before.Item);
                uint maximum = inventory.Armory.Catalog.StockLimit(source);
                if (count >= maximum) throw new InvalidDataException("No room for returned equipment");
                returns.Add(new ArmoryChange(before.Item, count, 1, maximum, 0));
            }
        }
        if (armor.Any(id => !Cn115HolyEquipmentCatalog.TryGetSet(id, out int set) || set != target))
            throw new InvalidDataException("Holy armor must be switched as a complete suit");
        var response = EquipmentArmoryTransformCn115.Result(true, 0, request, options.ArmoryTransformResultValue);
        return CommitHoly(character, key, identity, response, change, replacements, returns);
    }

    private InventoryUseResult CommitHoly(CharacterRecord character, string key, byte[] identity, byte[] response,
        HolyArmoryChange change, IReadOnlyList<EquipmentReplacement> replacements, IReadOnlyList<ArmoryChange> returns)
    {
        uint gold = checked((uint)store.Gold(character.AccountId, character.Id));
        return store.EnhanceOnce(character.AccountId, character.Id, key, identity, null, null, [], gold, 0, [],
            response, replacements: replacements, armory: returns, holyArmory: change)
            ?? throw new InvalidDataException("Worn items, designation or armory stock changed before commit");
    }

    private void CheckSource(InventoryItemRecord before, PvfContentRecord source, bool holy)
    {
        byte[] state = before.State;
        if (state.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(state.AsSpan(2)) != before.Item ||
            state[13] != 0 || state[109] != 0 || Cn110InventorySortLocks.Locked(state) ||
            (holy && (state[10] & 0xe0) != 0) ||
            Cn115ItemExpiration.IsExpired(state, null, DateTimeOffset.UtcNow, options.LocalPermanentItems))
            throw new InvalidDataException("Invalid, locked, sealed or expired transform source instance");
        if (source.Sections.TryGetProperty("[impossible contents]", out var value) &&
            value.ToString().Contains("equipment transform", StringComparison.Ordinal))
            throw new InvalidDataException("PVF forbids equipment transformation");
    }

    // Paid ascended-to-ascended conversion spends an ordinary epic of the
    // requested set and slot first. A zero-count registration is not stock.
    private uint AscendedStock(PvfContentRecord target, string type, Dictionary<uint, uint> available)
    {
        uint set = PvfNpcShopCatalog.Scalar(target, "[part set index]");
        uint best = 0;
        var catalog = inventory.Armory.Catalog;
        if (set != 0)
        {
            foreach (var (id, count) in available)
            {
                if (count == 0 || (best != 0 && id >= best) || !catalog.Contains(id) ||
                    catalog.IsHolyEnabled(id) || Cn115HolyEquipmentCatalog.IsBaseItem(id)) continue;
                if (inventory.Rule(id) is { MinimumLevel: 115 } rule && rule.Type == type &&
                    inventory.Equipment(id) is { } item && PvfEquipmentArmory.Rarity(item) == "epic" &&
                    PvfNpcShopCatalog.Scalar(item, "[part set index]") == set) best = id;
            }
        }
        return best == 0 ? checked((uint)target.Id) : best;
    }
}
