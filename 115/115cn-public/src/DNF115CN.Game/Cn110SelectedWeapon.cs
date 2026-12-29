using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn110SelectedWeapon(SqliteInventoryStore store, Cn115Inventory inventory, Cn115ShopInventory delivery,
    Cn115BootstrapOptions options, Lazy<Cn110SelectedWeaponCatalog> catalog)
{
    public const uint Action = 395;
    public sealed record Request(short Ticket, ItemAddress Target, uint Opaque, uint Output, uint Currency)
    {
        public EtcItemCn115.Request Envelope => new(Ticket, 0, Action, Target.Space, Target.Slot);
    }

    // CN110 RVA 1730b50. Bytes after the count are cipher padding.
    public static Request Parse(ReadOnlySpan<byte> body)
    {
        if (body.Length != 80 || body.Slice(2, 5).IndexOfAnyExcept((byte)0) >= 0 ||
            BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(7)) != Action ||
            body.Slice(11, 12).IndexOfAnyExcept((byte)0) >= 0 || body.Slice(43, 20).IndexOfAnyExcept((byte)0) >= 0 ||
            BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(63)) != 1)
            throw new InvalidDataException("Invalid selected weapon request");
        short ticket = BinaryPrimitives.ReadInt16LittleEndian(body);
        int space = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(23)), slot = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(27));
        uint opaque = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(31));
        int output = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(35));
        if (ticket < 0 || space is not (0 or 3) || slot is < 0 or > short.MaxValue || output <= 0)
            throw new InvalidDataException("Invalid selected weapon position");
        return new(ticket, new((byte)space, (short)slot), opaque, (uint)output, BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(39)));
    }

    public InventoryUseResult Use(CharacterRecord character, string key, byte[] identity)
    {
        var request = Parse(identity);
        if (store.FindUse(character.AccountId, character.Id, key, identity) is {} replay) return replay;
        var items = store.List(character.AccountId, character.Id);
        var ticket = items.SingleOrDefault(i => i.Address == new ItemAddress(0, request.Ticket));
        var weapon = items.SingleOrDefault(i => i.Address == request.Target);
        static bool Valid(InventoryItemRecord i) => i.State.Length == 212 && BinaryPrimitives.ReadUInt32LittleEndian(i.State.AsSpan(2)) == i.Item;
        if (ticket == null || weapon == null || ticket.Instance == weapon.Instance || !Valid(ticket) || !Valid(weapon) ||
            ticket.Sockets.Length != 0 || ticket.Auxiliary.Length != 0 || ticket.Fusion is { Length: > 0 } || ticket.AvatarSuffix != 0 ||
            BinaryPrimitives.ReadUInt32LittleEndian(ticket.State.AsSpan(6)) == 0 || weapon.State[13] != 0 ||
            EquipmentEnhancementCn115.Read(weapon.State).AmplifyType > 4 ||
            inventory.Rule(weapon.Item)?.Type != "[weapon]" || inventory.Rule(request.Output)?.Type != "[weapon]" ||
            !inventory.CanPlace(character, weapon, weapon.Address))
            throw new InvalidDataException("Ticket or weapon has moved or is ineligible");
        var def = delivery.Stackable(ticket.Item) ?? throw new InvalidDataException("Missing selected ticket");
        var stack = PvfStackableInventoryRules.Read(def);
        var rules = PvfConsumableRules.Read(def, inventory.ItemsNeverExpire);
        var job = inventory.JobToken(character);
        var emancipation = PvfUpgradeTicket.Values(def, "[emancipate ticket]");
        if (def.Sections.TryGetProperty("[transformation item trade limit sub]", out _) ||
            (emancipation.Length != 0 && !(emancipation is [var code] && code.ValueKind == JsonValueKind.Number && code.TryGetInt32(out int value) && value == 21)) ||
            rules.UnhandledSections.Any(field => field is not ("[string data]" or "[action type]" or "[possible job and grow type]" or "[icon marks]" or "[emancipate ticket]" or "[detail explain for stackable]")) ||
            stack.Type != "[primeval legacy item change tickets]" || !Tag("[string data]", "[weaving]") ||
            !Tag("[action type]", stack.Type) || !Cn115StackableSlots.CanPlace(stack, request.Ticket, options) ||
            character.Level < rules.MinimumLevel || (rules.Jobs.Length != 0 && !rules.Jobs.Contains("[all]") && !rules.Jobs.Contains(job)) ||
            !EligibleProfession(PvfUpgradeTicket.Values(def, "[possible job and grow type]"), job, character.Growth) ||
            rules.CooldownMilliseconds != 0 || rules.Package.Length != 0 || rules.Hp != null || rules.Mp != null ||
            rules.Cures.Length != 0 || rules.Sanity != null || rules.Dungeons.Length != 0 || rules.ExcludedDungeons.Length != 0 ||
            rules.ExclusiveDungeons.Length != 0 || Cn115ItemExpiration.IsExpired(ticket.State, stack.ExpirationLocal, DateTimeOffset.UtcNow, inventory.ItemsNeverExpire) ||
            Cn115ItemExpiration.IsExpired(weapon.State, null, DateTimeOffset.UtcNow, inventory.ItemsNeverExpire))
            throw new InvalidDataException("Selected ticket is not usable by this character");
        inventory.TrainingRestrictions?.RequireAllowed(weapon, "restrict upgrade");
        Dictionary<uint,long> costs;
        try { costs = catalog.Value.Quote(ticket.Item, weapon.Item, request.Output, request.Currency); }
        catch (Exception ex) when (ex is IOException or DNF115CN.Pvf.PvfFormatException) { throw new InvalidDataException("Selected weapon tables are unavailable", ex); }
        if (costs.ContainsKey(ticket.Item) || costs.ContainsKey(weapon.Item)) throw new InvalidDataException("Overlapping ticket cost");
        var payment = Cn110EquipmentVault.Quote(inventory, store, delivery, options, character, items, costs);
        var plan = payment.Bag;
        byte[] state = weapon.State.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(2), request.Output);
        if (!inventory.CanPlace(character, weapon with { Item = request.Output, State = state }, weapon.Address))
            throw new InvalidDataException("Selected weapon cannot be placed here");
        return store.EnhanceOnce(character.AccountId, character.Id, key, identity, weapon, state,
            plan.Materials.Append(new EquipmentMaterialConsumption(ticket, 1)).ToArray(), plan.Gold, plan.GoldCost, plan.Shared,
            EtcItemCn115.Result(request.Envelope), replacementItem: request.Output, accountGold: plan.AccountGold,
            vaultMaterials: payment.Vault, vaultInitialCapacity: options.SelectionStorageCapacity)
            ?? throw new InvalidDataException("Weapon or payment changed");
        bool Tag(string name, string expected) => PvfUpgradeTicket.Values(def, name) is [var v] &&
            v.ValueKind == JsonValueKind.String && v.GetString() == expected;
    }

    public static bool EligibleProfession(JsonElement[] pairs, string? job, byte growth)
    {
        if (pairs.Length == 0) return true;
        if (pairs.Length % 2 != 0) return false;
        for (int i=0; i<pairs.Length; i+=2)
            if (pairs[i].ValueKind == JsonValueKind.String && pairs[i].GetString() == job &&
                pairs[i+1].ValueKind == JsonValueKind.Number && pairs[i+1].TryGetInt32(out int value) && value == growth) return true;
        return false;
    }
}
