using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

/// <summary>
/// Opt-in CN115 Seria gift shelf route. This is not enabled until the server is
/// explicitly configured after a matching client PVF MOD is installed.
/// </summary>
public sealed record Cn110SeriaGiftShelf(uint Item, uint Shop, uint Npc, uint Row)
{
    public static Cn110SeriaGiftShelf? FromFile(string path)
    {
        if (!File.Exists(path)) return null;
        using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
        var root = doc.RootElement;
        if (root.GetProperty("schema").GetInt32() != 1)
            throw new InvalidDataException("Unsupported custom shop schema");
        if (!root.GetProperty("enabled").GetBoolean()) return null;
        var goods = root.GetProperty("products");
        if (goods.ValueKind != JsonValueKind.Array || goods.GetArrayLength() != 1)
            throw new InvalidDataException("Expected one registered Seria daily gift");
        var p = goods[0];
        if (p.GetProperty("key").GetString() != "daily-gift" ||
            p.GetProperty("shopId").GetUInt32() != 100000690 ||
            p.GetProperty("npcId").GetUInt32() != 2 ||
            p.GetProperty("row").GetUInt32() != 8 ||
            p.GetProperty("quantity").GetUInt32() != 1 ||
            p.GetProperty("priceGold").GetInt64() != Cn110DailyGiftR47.Price ||
            p.GetProperty("goldReward").GetInt64() != Cn110DailyGiftR47.GoldReward ||
            p.GetProperty("cashReward").GetInt64() != Cn110DailyGiftR47.CashReward ||
            p.GetProperty("quota").GetString() != "account-day" ||
            p.GetProperty("limit").GetInt32() != 1 ||
            p.GetProperty("transaction").GetString() != "Cn110DailyGiftR47.Purchase")
            throw new InvalidDataException("Client shop route differs from the fixed atomic daily gift contract");
        var item = p.GetProperty("itemId").GetUInt32();
        if (item != 15000001) throw new InvalidDataException("Unverified Seria daily gift item ID");
        return new(item, 100000690, 2, 8);
    }

    public bool Matches(NpcBuyCn115.Request request) =>
        request.Shop == Shop && request.Npc == Npc && request.Item == Item &&
        request.Row == Row && request.Value == 1 && request.Mode == 7;

    public bool TargetsReservedItem(NpcBuyCn115.Request request) =>
        request.Shop == Shop || request.Item == Item;

    public byte[] BuildPurchaseReply(long gold)
    {
        if (gold < 0 || gold > uint.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(gold));
        // S21 requires a 212-byte inventory item core. This is a virtual
        // currency purchase: actual bag contents remain unchanged, and the
        // handler sends a fresh bag snapshot after the receipt.
        var virtualCore = new byte[212];
        BinaryPrimitives.WriteInt16LittleEndian(virtualCore, 9);
        BinaryPrimitives.WriteUInt32LittleEndian(virtualCore.AsSpan(2), Item);
        BinaryPrimitives.WriteUInt32LittleEndian(virtualCore.AsSpan(6), 1u);
        return NpcBuyCn115.Success((uint)gold, virtualCore);
    }
}
