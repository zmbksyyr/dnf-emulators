using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115MichaelaEquipmentUpgrade
{
    public Cn110EquipmentBulkPayments? BulkPayments { get; init; }

    public sealed record Outcome(InventoryUseResult Result, bool Worn, uint Before, uint After);

    public sealed class MaterialShortage : Exception
    {
        public MaterialShortage(string message)
            : base(message)
        {
        }
    }

    private readonly SqliteInventoryStore store;
    private readonly Cn115Inventory inventory;
    private readonly Cn115ShopInventory delivery;
    private readonly Cn115BootstrapOptions options;
    private readonly PvfMichaelaEquipmentUpgradeCatalog catalog;

    public Cn115MichaelaEquipmentUpgrade(
        SqliteInventoryStore store,
        Cn115Inventory inventory,
        Cn115ShopInventory delivery,
        Cn115BootstrapOptions options,
        PvfMichaelaEquipmentUpgradeCatalog catalog)
    {
        this.store = store;
        this.inventory = inventory;
        this.delivery = delivery;
        this.options = options;
        this.catalog = catalog;
    }

    public Outcome Upgrade(CharacterRecord character, string key, MichaelaEquipmentUpgradeCn115.Request request)
    {
        byte[] identity = MichaelaEquipmentUpgradeCn115.Identity(request);
        IReadOnlyList<InventoryItemRecord> owned = store.List(character.AccountId, character.Id);
        ItemAddress address = new ItemAddress((byte)request.Space, request.Slot);
        InventoryItemRecord? existing = owned.SingleOrDefault((InventoryItemRecord i) => i.Address == address);
        InventoryUseResult? replayed = store.FindUse(character.AccountId, character.Id, key, identity);
        if (replayed != null)
        {
            uint replayItem = existing?.Item ?? 0u;
            return new Outcome(replayed, request.Space == 3, replayItem, replayItem);
        }
        InventoryItemRecord target = existing ?? throw new InvalidDataException("Michaela target is not owned");
        if (target.State.Length != 212
            || BinaryPrimitives.ReadUInt32LittleEndian(target.State.AsSpan(2)) != target.Item
            || (request.Space == 0 && request.Slot < 9)
            || target.State[13] != 0
            || target.State[109] != 0
            || Cn110InventorySortLocks.Locked(target.State)
            || Cn115ItemExpiration.IsExpired(target.State, null, DateTimeOffset.UtcNow, options.LocalPermanentItems))
        {
            throw new InvalidDataException("Invalid, locked, sealed or expired Michaela upgrade target");
        }
        inventory.TrainingRestrictions?.RequireAllowed(target, "restrict upgrade");
        if (!catalog.Groups.TryGetValue((uint)request.Type, out PvfMichaelaEquipmentUpgradeCatalog.Group? group))
        {
            throw new InvalidDataException("Unknown Michaela upgrade type");
        }
        if (!group.Upgrades.TryGetValue(target.Item, out uint upgraded))
        {
            throw new InvalidDataException("Michaela item is not listed for this type");
        }
        if (inventory.Rule(target.Item) == null || inventory.Rule(upgraded) == null)
        {
            throw new InvalidDataException("Michaela item is not listed for this type");
        }
        byte[] nextState = target.State.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(nextState.AsSpan(2), upgraded);
        byte awakeningLevel = EquipmentAwakeningCn115.Level(target.State);
        if (upgraded != target.Item && awakeningLevel > 0)
        {
            bool keepAwakening = false;
            try
            {
                if (PvfGameContent.Current != null)
                {
                    PvfEquipment115.AwakeningQuote? beforeQuote = PvfEquipment115.Default.Quote(target.Item, awakeningLevel, 1) ?? PvfEquipment115.Default.Quote(target.Item, awakeningLevel, 0);
                    PvfEquipment115.AwakeningQuote? afterQuote = PvfEquipment115.Default.Quote(upgraded, awakeningLevel, 1) ?? PvfEquipment115.Default.Quote(upgraded, awakeningLevel, 0);
                    keepAwakening = beforeQuote != null && afterQuote != null && beforeQuote.Refund.SequenceEqual(afterQuote.Refund);
                }
            }
            catch (InvalidDataException)
            {
                keepAwakening = false;
            }
            if (!keepAwakening)
            {
                nextState[197] = 0;
            }
        }
        if (request.Space == 3 && !inventory.CanPlace(character, target with { Item = upgraded, State = nextState }, address))
        {
            throw new InvalidDataException("Character cannot wear the Michaela result");
        }
        Dictionary<uint, long> costs = new Dictionary<uint, long>();
        foreach (KeyValuePair<uint, uint> material in group.Materials)
        {
            costs[material.Key] = checked(costs.GetValueOrDefault(material.Key) + material.Value);
        }
        if (request.ItemId == 0)
        {
            if (group.Gold != 0)
            {
                costs[0u] = checked(costs.GetValueOrDefault(0u) + group.Gold);
            }
        }
        else
        {
            if (!group.Substitutes.TryGetValue(request.ItemId, out uint substituteCount))
            {
                throw new InvalidDataException("Invalid Michaela substitute");
            }
            costs[request.ItemId] = checked(costs.GetValueOrDefault(request.ItemId) + substituteCount);
        }
        Cn110ArmoryCosts.Payment? payment = null;
        Cn115EquipmentCosts.Plan plan;
        try
        {
            if (BulkPayments != null)
            {
                payment = BulkPayments.QuoteSelected(character, owned, costs);
            }
            plan = payment?.Bag ?? new Cn115EquipmentCosts(store, delivery, options).Quote(character, owned, costs);
        }
        catch (InvalidDataException ex)
        {
            throw new MaterialShortage(ex.Message);
        }
        byte[] response = MichaelaEquipmentUpgradeCn115.Success();
        return new Outcome(
            store.EnhanceOnce(character.AccountId, character.Id, key, identity, target, nextState, plan.Materials, plan.Gold, plan.GoldCost, plan.Shared, response, upgraded, accountGold: plan.AccountGold, vaultMaterials: payment?.Vault, vaultInitialCapacity: options.SelectionStorageCapacity)
                ?? throw new InvalidDataException("Michaela target or payment changed before commit"),
            request.Space == 3,
            target.Item,
            upgraded);
    }
}
