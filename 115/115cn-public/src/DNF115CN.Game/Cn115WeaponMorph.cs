// 改编自高木《插件管理器》1.4.0 随附修复，来源与使用范围见 1229-来源.md。
#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115WeaponMorph(SqliteInventoryStore store, Cn115Inventory inventory,
    Cn115BootstrapOptions options, TimeProvider clock)
{
    public static uint Product(uint mold, bool ownFamily) => mold switch
    {
        10308836 or 490704411 or 490704803 or 490713334 when ownFamily => 10308800,
        490704427 or 490714419 or 490716456 or 490718315 => 490012391,
        _ => 0
    };

    static bool Valid(InventoryItemRecord item) => item.Address.Space == 0 && item.State.Length == 212 &&
        BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(2)) == item.Item &&
        !Cn110InventorySortLocks.Locked(item.State) && item.State[109] == 0 && item.State[13] == 0 &&
        BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(124)) == 0 &&
        item.Sockets.Length == 0 && item.Auxiliary.Length == 0 && item.AvatarSuffix == 0 && item.Fusion is not { Length: > 0 };

    public static MailAttachment? Plan(InventoryItemRecord weapon, InventoryItemRecord mold,
        bool ownFamily, bool eligible)
    {
        uint id = Product(mold.Item, ownFamily);
        if (!eligible || id == 0 || !Valid(weapon) || !Valid(mold) || weapon.Item is 0 or uint.MaxValue ||
            (weapon.State[10] & 0xe0) != 0 || EquipmentPurifyCn115.IsUnpurified(weapon.State[19]) ||
            BinaryPrimitives.ReadUInt32LittleEndian(weapon.State.AsSpan(56)) is not (0 or uint.MaxValue)) return null;
        var state = new byte[InventoryListCn115.RowSize];
        BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(2), id);
        BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(6), 1);
        state = EquipmentEnhancementCn115.Apply(state, new(0, weapon.Item, 0, 0, 0));
        return new MailAttachment(id, 1, state, [], []);
    }

    public enum MoldKind { Basic, Premium }

    public Func<InventoryItemRecord, bool>? Restricted { get; init; }

    public static bool SameSelection(InventoryItemRecord snapshot, InventoryItemRecord current) =>
        snapshot.Instance == current.Instance && snapshot.Item == current.Item && snapshot.Address == current.Address &&
        snapshot.State.AsSpan().SequenceEqual(current.State);

    public MorphResult CraftSelected(CharacterRecord character, InventoryItemRecord snapshot, MoldKind kind, Func<bool> stillActive) =>
        kind is MoldKind.Basic or MoldKind.Premium && snapshot.Address.Space == 0 && snapshot.Address.Slot >= 9 &&
        snapshot.Address.Slot <= options.EquipmentBagLastSlot
            ? CraftCore(character, snapshot.Instance, null, kind, snapshot, stillActive) : MorphResult.Rejected;

    public MorphResult Craft(CharacterRecord character, long weaponInstance, long moldInstance) =>
        CraftCore(character, weaponInstance, moldInstance, null);

    public MorphResult CraftFromBag(CharacterRecord character, long weaponInstance, MoldKind kind) =>
        kind is MoldKind.Basic or MoldKind.Premium ? CraftCore(character, weaponInstance, null, kind) : MorphResult.Rejected;

    private MorphResult CraftCore(CharacterRecord character, long weaponInstance, long? selected, MoldKind? kind,
        InventoryItemRecord? snapshot = null, Func<bool>? stillActive = null)
    {
        var now = clock.GetUtcNow();
        if (selected is long instance)
            return store.CraftWeaponAppearance(character.AccountId, character.Id, weaponInstance, instance,
                options.ShopConsumableFirstSlot, options.ShopConsumableLastSlot, now.ToUnixTimeSeconds(), Resolve);
        return store.CraftWithBagMold(character.AccountId, character.Id, weaponInstance,
            options.ShopMaterialFirstSlot, options.ShopMaterialLastSlot,
            options.ShopConsumableFirstSlot, options.ShopConsumableLastSlot, now.ToUnixTimeSeconds(), Resolve, Delivery);

        // C1592 only: consume an account-bound Linus result in the same transaction. Other molds,
        // cross-job weapons and tradeable results must still deliver the physical product.
        MorphDelivery Delivery(InventoryItemRecord source, InventoryItemRecord mold, MailAttachment product) =>
            snapshot != null && kind == MoldKind.Premium && mold.Item == 490704427 &&
            inventory.Stackable(product.Item) is { } output && inventory.WeaponSkins is { } skins
                ? skins.LinusDelivery(character, source.Item, output) : MorphDelivery.Product;

        MailAttachment? Resolve(InventoryItemRecord weapon, InventoryItemRecord mold)
        {
            if (snapshot != null && (!SameSelection(snapshot,weapon) || stillActive?.Invoke() != true)) return null;
            if (weapon.Address.Slot < 9 || !Valid(weapon) || Restricted?.Invoke(weapon) == true) return null;
            uint outputId = Product(mold.Item, true);
            if (outputId == 0 || (kind == MoldKind.Basic && outputId != 10308800) ||
                (kind == MoldKind.Premium && outputId != 490012391)) return null;
            if (!Valid(weapon) || !Valid(mold) || !inventory.CanPlace(character,weapon,weapon.Address) ||
                mold.Address.Slot < options.ShopMaterialFirstSlot || mold.Address.Slot > options.ShopMaterialLastSlot) return null;
            var equipment = inventory.Equipment(weapon.Item);
            var material = inventory.Stackable(mold.Item);
            if (equipment == null || material == null) return null;
            try
            {
                // Morphing is independent of dismantling. Keep the special-equipment exclusions below.
                var rule = PvfEquipmentRules.Read(equipment);
                if (rule == null) return null;
                var stack = PvfStackableInventoryRules.Read(material);
                if (rule.Type != "[weapon]" || stack.Type != "[material]" ||
                    Cn115ItemExpiration.IsExpired(mold.State, stack.ExpirationLocal, now, inventory.ItemsNeverExpire) ||
                    equipment.Sections.EnumerateObject().Any(p => p.Name is "[rental]" or "[rental item]" or
                        "[quest item]" or "[expiration date]" or "[usable period]" ||
                        p.Name.Contains("growth", StringComparison.Ordinal) || p.Name.Contains("remodel", StringComparison.Ordinal))) return null;
                var job = PvfEnchantmentRules.ResolveJobToken(character.Job, inventory.JobToken(character));
                bool own = rule.Jobs.Contains("[all]") || (job != null && rule.Jobs.Contains(job));
                var result = Plan(weapon, mold, own, true);
                return result != null && inventory.Stackable(result.Item) is { } output &&
                    PvfStackableInventoryRules.Read(output).Type == "[waste]" ? result : null;
            }
            catch (InvalidDataException) { return null; }
        }
    }
}
