using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

// CN110 RVAs a18da0/a18e20/a19310/a19500. Called only for committed ground pickups.
public sealed class Cn110AutoArmory(SqliteInventoryStore store, SqliteDungeonGuideStore settings,
    Cn115Inventory inventory, Cn115ShopInventory delivery, Cn115DisjointRules rules,
    IProtocolLog log, uint sellPermille)
{
    public static bool Enabled(IEnumerable<ClientSettingRecord> options) =>
        options.Any(o => o.Key == 172 && o.Value == 1);

    public static bool Eligible(InventoryItemRecord item, PvfContentRecord? equipment, PvfEquipmentArmory catalog,
        IReadOnlyDictionary<uint, uint> registered)
    {
        if (item.Address.Space != 0 || item.Address.Slot < 9 || item.State.Length != 212 ||
            item.Sockets.Length != 0 || item.Auxiliary.Length != 0 || item.Fusion is { Length: > 0 } ||
            item.State[109] != 0 || item.State[19] > 4 || (item.State[10] & 0xe0) != 0 ||
            equipment == null || !catalog.Contains(item.Item) || registered.GetValueOrDefault(item.Item) == 0)
            return false;
        var rule = PvfEquipmentRules.Read(equipment);
        return rule != null && rule.Type is not ("[primer]" or "[oath]" or "[amalgamation stone]") && catalog.Maximum(equipment) > 0;
    }

    public async Task AfterPickupAsync(GameConnectionState connection, CharacterRecord character,
        Cn115Inventory.GroundPickup? pickup, CancellationToken ct)
    {
        if (pickup == null || pickup.Plan.NewItems.Length == 0 ||
            !Enabled(settings.Read(character.AccountId, character.Id))) return;
        var stamp = connection.Session.ReadIdentity();
        if (stamp.Account != character.AccountId || stamp.Character != character.Id || !connection.Session.Owns(stamp)) return;
        bool changed = false;
        foreach (var granted in pickup.Plan.NewItems)
        {
            try
            {
                if (!connection.Session.Owns(stamp)) return;
                var owned = inventory.MaterialItems(character);
                var item = owned.SingleOrDefault(i => i.Address == granted.Address && i.Item == granted.Item && i.State.SequenceEqual(granted.State));
                if (item == null) continue; // Includes overflow mailed instead of inserted into the bag.
                var equipment = inventory.Equipment(item.Item);
                inventory.Armory.Initialize(character);
                var registered = store.Armory(character.AccountId, character.Id).ToDictionary(r => r.Item, r => r.Quantity);
                if (!Eligible(item, equipment, inventory.Armory.Catalog, registered)) continue;
                var rewards = rules.Roll(equipment!, sellPermille, registration: true,
                    zeroPrice: PvfBoostUpTrainingItemRestrictions.ZeroPrice(item.State),
                    banTradableSoul: PvfPackageResultFlags.BansTradableSoul(item.State), instance: item.State);
                var plan = delivery.PlanDisjoint(owned.Where(i => SqliteAccountCommonItemStore.IsAccountSpace(i.Address.Space) || i.Instance != item.Instance).ToArray(), rewards.ToArray());
                if (plan == null) continue; // Retain the equipment when the rewards cannot be placed.
                string key = $"auto-armory:{item.Instance}";
                uint gold = checked((uint)store.Gold(character.AccountId, character.Id));
                if (store.DisjointOnce(character.AccountId, character.Id, key, item.State, [item],
                    plan.NewItems, plan.Updates, gold, new byte[8],
                    [new ArmoryAddition(item.Item, 1, inventory.Armory.Catalog.Maximum(equipment!))],
                    inventory.OptionCollection?.Collect(character, [item]), requireUnreferencedSources: true) == null) continue;
                changed = true;
                log.Write(ProtocolLogLevel.Info, "AUTO-ARMORY", $"Disjointed pickup item={item.Item} instance={item.Instance}", connection.ConnectionId);
            }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or SqliteException)
            {
                log.Write(ProtocolLogLevel.Warn, "AUTO-ARMORY", "Retained pickup: " + ex.Message, connection.ConnectionId);
            }
        }
        // The caller sends bags immediately afterwards; journal and collection must match that inventory.
        if (changed && connection.Session.Owns(stamp))
        {
            await inventory.Armory.SendAsync(connection, character, ct);
            if (inventory.OptionCollection != null) await inventory.OptionCollection.SendAsync(connection, character, ct);
        }
    }
}

public sealed partial class Cn115Inventory
{
    public Cn110AutoArmory? AutoArmory { get; set; }
    public Task AfterGroundPickupAsync(GameConnectionState connection, CharacterRecord character,
        GroundPickup? pickup, CancellationToken ct) => AutoArmory?.AfterPickupAsync(connection, character, pickup, ct) ?? Task.CompletedTask;
}
