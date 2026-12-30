#nullable enable
using System;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115CreatedItemExchange
{
    // [SERVER_POLICY] No authored effect for these 15 goods. A voluntary local exchange,
    // never a native use action: recover half of the original material price, rounded down.
    public static (uint Material, uint Count)? WinterRecovery(PvfContentRecord item)
    {
        if (item.Id is < 8355 or > 8369 || !string.Equals(item.Path.Replace('\\','/'),
            FormattableString.Invariant($"stackable/event/christmas/event_{item.Id}.stk"), StringComparison.OrdinalIgnoreCase)) return null;
        var type = PvfStackableInventoryRules.Read(item);
        if (type.Type != (item.Id <= 8361 ? "[etc]" : "[waste]") || type.AccountCommon || type.AccountInventory) return null;
        uint source = item.Id <= 8361 ? 8353u : LegacyMaterial;
        var cost = Cn115NpcPurchase.MaterialCosts(item, 1);
        if (cost == null || cost.Count != 1 || !cost.TryGetValue(source, out uint price) || price < 2) return null;
        return (source, price / 2);
    }

    private WindowOutcome RecycleWinter(CharacterRecord role, string[] args, Action selected)
    {
        if (args.Length is not (3 or 4) || !uint.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out uint id)
            || id is < 8355 or > 8369 || args[2] != id.ToString(CultureInfo.InvariantCulture)) return Invalid;
        bool commit = args.Length == 4;
        string supplied = commit ? args[3] : "";
        if (commit && (supplied.Length != 16 || !supplied.All(char.IsAsciiHexDigitUpper))) return Invalid;
        long account = role.AccountId, character = role.Id;
        string prefix = FormattableString.Invariant($"winter-recycle-v1:{character}:{id}:");
        string key = prefix + supplied;
        var identity = Encoding.ASCII.GetBytes(key);
        WindowOutcome Replay() => new(true, $"[冬季兑换记录] {id} ×1 已回收，不重复返还。", true, Value:(int)id);
        if (commit && purchases.FindPurchase(account, character, key, identity) is { } old)
        {
            selected();
            return old.Status == CashShopStatus.Replayed ? Replay() : Invalid;
        }
        var item = shop.Stackable(id);
        if (item == null || WinterRecovery(item) is not { } refund || shop.Stackable(refund.Material) is not { } material) return Invalid;
        var dates = calendar.ReadItemDates(item);
        var targetDates = calendar.ReadItemDates(material);
        var rule = PvfConsumableRules.Read(item);
        var now = time.GetUtcNow();
        if (dates.Created == null || !dates.MayUse(now) || !targetDates.MayUse(now) || role.Level < rule.MinimumLevel ||
            !rule.Jobs.SequenceEqual(new[]{"[all]"}) || PvfStackableInventoryRules.Read(material).Type != "[material]") return Invalid;
        var rows = inventory.MaterialItems(role);
        bool Valid(InventoryItemRecord x) => x.Item == id && x.Address.Space == 0 && x.Address.Slot >= 3 && x.State.Length == 212 &&
            x.Sockets.Length == 0 && x.Auxiliary.Length == 0 && x.Fusion is not { Length: > 0 } &&
            BinaryPrimitives.ReadInt16LittleEndian(x.State) == x.Address.Slot &&
            BinaryPrimitives.ReadUInt32LittleEndian(x.State.AsSpan(2)) == id && BinaryPrimitives.ReadUInt32LittleEndian(x.State.AsSpan(6)) > 0 &&
            !Cn115ItemExpiration.IsExpired(x.State, rule.ExpirationLocal, now, false);
        var before = rows.Where(Valid).OrderBy(x => x.Address.Slot).FirstOrDefault();
        if (before == null) return new(false, $"[冬季兑换] 背包没有可回收的 {id}，未扣除。");
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(before.State.AsSpan(6));
        byte[]? left = null;
        if (count > 1)
        {
            left = before.State.ToArray();
            BinaryPrimitives.WriteUInt32LittleEndian(left.AsSpan(6), count - 1);
        }
        var payment = new PurchaseMaterials(new[]{new InventoryConsumption(before, left)}, Array.Empty<EquipmentSharedConsumption>());
        string code = Code(account, character, id, refund.Material, refund.Count, payment, purchases.ReceiptCount(account, prefix), "winter-recycle-v1");
        if (commit && supplied != code) return Invalid;
        var remaining = rows.Where(x => x.Instance != before.Instance || left != null)
            .Select(x => x.Instance == before.Instance ? x with { State = left! } : x).ToArray();
        var plan = shop.Plan(remaining, new[]{(refund.Material, refund.Count)});
        if (plan == null) return new(false, "[冬季兑换] 背包没有足够空间，未扣除。");
        if (!commit) return new(true, $"[冬季兑换] 单机回收 {id} ×1 返还 {refund.Material} ×{refund.Count}，确认：!winter recycle {id} {code}", Code:code);
        void Verify()
        {
            selected();
            var stamp = time.GetUtcNow();
            if (!dates.MayUse(stamp) || !targetDates.MayUse(stamp) || Cn115ItemExpiration.IsExpired(before.State, rule.ExpirationLocal, stamp, false))
                throw new InvalidDataException("Winter recycle validity changed");
        }
        var result = purchases.Purchase(account, character, key, refund.Material, 0, plan.NewItems, stackUpdates:plan.Updates,
            requestIdentity:identity, materials:payment, ensureCurrentSelection:Verify);
        return result.Status switch
        {
            CashShopStatus.Applied => new(true, $"[冬季兑换] 已回收 {id} ×1，返还 {refund.Material} ×{refund.Count}。", true, Value:(int)id),
            CashShopStatus.Replayed => Replay(),
            _ => new(false, "[冬季兑换] 物品状态变化，请重新预览。")
        };
    }
}
