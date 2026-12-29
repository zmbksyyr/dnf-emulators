using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115DiregieEquipmentUpgrade
{
    public Cn110EquipmentBulkPayments? BulkPayments { get; init; }

    public sealed record Outcome(
        InventoryUseResult Result,
        bool Worn,
        byte Space,
        short Slot,
        uint BeforeItem,
        uint AfterItem,
        byte[] NextState,
        bool UnlockChanged,
        uint Quality,
        uint GoldAfter);

    public sealed class MaterialShortage : Exception
    {
        public MaterialShortage(string message)
            : base(message)
        {
        }
    }

    private readonly SqliteInventoryStore store;
    private readonly SqliteDiregieUnlockStore unlocks;
    private readonly Cn115Inventory inventory;
    private readonly Cn115ShopInventory delivery;
    private readonly Cn115BootstrapOptions options;
    private readonly PvfDiregieEquipmentUpgradeCatalog catalog;

    public Cn115DiregieEquipmentUpgrade(
        SqliteInventoryStore store,
        SqliteDiregieUnlockStore unlocks,
        Cn115Inventory inventory,
        Cn115ShopInventory delivery,
        Cn115BootstrapOptions options,
        PvfDiregieEquipmentUpgradeCatalog catalog)
    {
        this.store = store;
        this.unlocks = unlocks;
        this.inventory = inventory;
        this.delivery = delivery;
        this.options = options;
        this.catalog = catalog;
    }

    public Outcome Upgrade(CharacterRecord character, string key, DiregieEquipmentUpgradeCn115.Request request)
    {
        byte[] identity = DiregieEquipmentUpgradeCn115.Identity(request);
        IReadOnlyList<InventoryItemRecord> owned = store.List(character.AccountId, character.Id);
        ItemAddress address = new ItemAddress(request.Space, unchecked((short)request.Slot));
        InventoryItemRecord? existing = owned.SingleOrDefault((InventoryItemRecord i) => i.Address == address);
        InventoryUseResult? replayed = store.FindUse(character.AccountId, character.Id, key, identity);
        if (replayed != null)
        {
            uint replayQuality = request.Mode == 2 ? (unlocks.Read(character.AccountId, character.Id)?.Quality ?? 0u) : 0u;
            uint replayItem = existing?.Item ?? 0u;
            return new Outcome(replayed, request.Space == 3, request.Space, address.Slot, replayItem, replayItem, existing?.State ?? Array.Empty<byte>(), false, replayQuality, checked((uint)store.Gold(character.AccountId, character.Id)));
        }
        InventoryItemRecord target = existing ?? throw new InvalidDataException("Diregie target is not owned");
        if ((request.Space == 0 && request.Slot < 9)
            || target.State.Length != 212
            || BinaryPrimitives.ReadUInt32LittleEndian(target.State.AsSpan(2)) != target.Item
            || target.State[13] != 0
            || target.State[109] != 0
            || Cn110InventorySortLocks.Locked(target.State)
            || Cn115ItemExpiration.IsExpired(target.State, null, DateTimeOffset.UtcNow, options.LocalPermanentItems))
        {
            throw new InvalidDataException("Invalid, locked, sealed or expired Diregie target instance");
        }
        if (!catalog.Groups.TryGetValue(request.Mode, out PvfDiregieEquipmentUpgradeCatalog.Group? group))
        {
            throw new InvalidDataException("Unknown Diregie upgrade type");
        }
        if (request.Mode == 5)
        {
            if (group.Materials.Count == 0
                && (inventory.TrainingRestrictions == null
                    || inventory.TrainingRestrictions.Read(target) == null
                    || (inventory.TrainingRestrictions.ActiveTraining != null && !inventory.TrainingRestrictions.ActiveTraining(character))))
            {
                throw new InvalidDataException("Free boost-up Diregie upgrade requires boost-up training equipment");
            }
        }
        else
        {
            inventory.TrainingRestrictions?.RequireAllowed(target, "restrict upgrade");
        }
        if (inventory.Rule(target.Item) == null)
        {
            throw new InvalidDataException("Invalid Diregie target instance");
        }
        if (!group.Upgrades.TryGetValue(target.Item, out uint upgraded))
        {
            throw new InvalidDataException("Target is not listed for this Diregie operation");
        }
        if (inventory.Rule(upgraded) == null)
        {
            throw new InvalidDataException("Target is not listed for this Diregie operation");
        }
        Dictionary<uint, long> costs = new Dictionary<uint, long>();
        foreach (KeyValuePair<uint, uint> material in group.Materials)
        {
            costs[material.Key] = checked(costs.GetValueOrDefault(material.Key) + material.Value);
        }
        if (request.Field0 == 0)
        {
            if (group.Gold != 0)
            {
                costs[0u] = checked(costs.GetValueOrDefault(0u) + group.Gold);
            }
        }
        else if (!(group.Materials.ContainsKey(request.Field0) && group.Gold == 0))
        {
            if (!group.Substitutes.TryGetValue(request.Field0, out uint substituteCount))
            {
                throw new InvalidDataException("Payment alternative is absent from PVF");
            }
            costs[request.Field0] = checked(costs.GetValueOrDefault(request.Field0) + substituteCount);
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
        uint resultItem = upgraded;
        DiregieUnlockChange? unlockChange = null;
        uint newQuality = 0;
        if (request.Mode == 2)
        {
            DiregieUnlockState? oldState = unlocks.Read(character.AccountId, character.Id);
            uint currentQuality = oldState != null && oldState.Quality >= (uint)catalog.UnlockMaxQuality && oldState.WeaponInstance != 0L && oldState.WeaponInstance != target.Instance
                ? 0u
                : (oldState?.Quality ?? 0u);
            if (currentQuality >= (uint)catalog.UnlockMaxQuality)
            {
                throw new InvalidDataException("Diregie unlock already complete");
            }
            int total = checked((int)catalog.QualityTotalWeight);
            int roll = RandomNumberGenerator.GetInt32(total);
            int increment = 0;
            foreach (PvfDiregieEquipmentUpgradeCatalog.QualityWeight entry in group.QualityControl)
            {
                if (roll >= entry.Weight)
                {
                    roll -= entry.Weight;
                    continue;
                }
                increment = entry.Increment;
                break;
            }
            if (increment <= 0)
            {
                throw new InvalidDataException("Invalid Diregie quality roll");
            }
            newQuality = checked((uint)Math.Min(catalog.UnlockMaxQuality, checked((long)currentQuality + increment)));
            long revision = checked((oldState?.Revision ?? 0L) + 1L);
            unlockChange = new DiregieUnlockChange(oldState, new DiregieUnlockState(revision, catalog.RulesHash, newQuality, target.Instance));
            resultItem = newQuality >= (uint)catalog.UnlockMaxQuality ? upgraded : target.Item;
        }
        byte[] nextState = target.State.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(nextState.AsSpan(2), resultItem);
        byte awakeningLevel = EquipmentAwakeningCn115.Level(target.State);
        if (resultItem != target.Item && awakeningLevel > 0)
        {
            bool keepAwakening = false;
            try
            {
                if (PvfGameContent.Current != null)
                {
                    PvfEquipment115.AwakeningQuote? beforeQuote = PvfEquipment115.Default.Quote(target.Item, awakeningLevel, 1) ?? PvfEquipment115.Default.Quote(target.Item, awakeningLevel, 0);
                    PvfEquipment115.AwakeningQuote? afterQuote = PvfEquipment115.Default.Quote(resultItem, awakeningLevel, 1) ?? PvfEquipment115.Default.Quote(resultItem, awakeningLevel, 0);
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
        if (request.Space == 3 && !inventory.CanPlace(character, target with { Item = resultItem, State = nextState }, address))
        {
            throw new InvalidDataException("Character cannot wear the Diregie successor");
        }
        byte[] response = DiregieEquipmentUpgradeCn115.Success();
        InventoryUseResult result = store.EnhanceOnce(
            character.AccountId,
            character.Id,
            key,
            identity,
            target,
            nextState,
            plan.Materials,
            plan.Gold,
            plan.GoldCost,
            plan.Shared,
            response,
            resultItem,
            accountGold: plan.AccountGold,
            vaultMaterials: payment?.Vault,
            vaultInitialCapacity: options.SelectionStorageCapacity,
            diregieUnlock: unlockChange)
            ?? throw new InvalidDataException("Diregie target, quality or payment changed before commit");
        return new Outcome(
            result,
            request.Space == 3,
            request.Space,
            address.Slot,
            target.Item,
            resultItem,
            nextState,
            unlockChange != null,
            newQuality,
            checked((uint)store.Gold(character.AccountId, character.Id)));
    }
}
