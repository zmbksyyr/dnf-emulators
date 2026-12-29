using System;
using System.Buffers.Binary;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public static class Cn110EquipmentEditWire
{
    // N14 for C205, C272 and C393. A deleted instance is represented by item ID -1.
    public static byte[] Slot(ItemAddress address, byte[]? state)
    {
        if (address.Space is not (0 or 3 or 7) || address.Slot < 0 || state is { Length: not 212 })
            throw new ArgumentException("Invalid equipment slot projection");
        var body = new byte[216];
        body[0] = address.Space;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1), 1);
        if (state == null) BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(5), uint.MaxValue);
        else state.CopyTo(body, 3);
        BinaryPrimitives.WriteInt16LittleEndian(body.AsSpan(3), address.Slot);
        return body;
    }

    public static byte[] SharedMaterial(ItemAddress address, uint item, uint amount)
    {
        var state = new byte[212];
        BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(2), item);
        BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(6), amount);
        return Slot(address, state);
    }

    public static byte[] Gold(uint amount)
    {
        var state = new byte[212];
        BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(6), amount);
        return Slot(new ItemAddress(0, 0), state);
    }

    // In C80 the server selects the actual protection slot and includes it in the receipt.
    // Destruction can additionally return an attached fusion stone not listed in the receipt.
    public static ItemAddress[]? UpgradeSlots(ReadOnlySpan<byte> receipt, bool vaultSource = false)
    {
        if (receipt.Length < 44 || receipt[0] != 1 || receipt[12] == 3) return null;
        short source = BinaryPrimitives.ReadInt16LittleEndian(receipt.Slice(2));
        short protection = BinaryPrimitives.ReadInt16LittleEndian(receipt.Slice(8));
        var target = new ItemAddress(receipt[14], BinaryPrimitives.ReadInt16LittleEndian(receipt.Slice(15)));
        var gold = new ItemAddress(0, 0);
        if (vaultSource)
        {
            return protection < 0 ? [target, gold] : [target, new(0, protection), gold];
        }
        var material = new ItemAddress(0, source);
        return protection < 0 ? [target, material, gold] : [target, material, new(0, protection), gold];
    }

    public static byte[] UnsealCompleted() => [1, 0, 0, 0, 0, 0, 0, 0];
}

public sealed partial class Cn115Inventory
{
    internal Task SendEquipmentEditSlotsAsync(GameConnectionState connection, CharacterRecord character,
        LogicalSession.IdentityStamp stamp, ItemAddress first, ItemAddress second, CancellationToken ct)
        => SendEquipmentEditSlotsAsync(connection, character, stamp, [first, second], ct);

    internal async Task SendEquipmentEditSlotsAsync(GameConnectionState connection, CharacterRecord character,
        LogicalSession.IdentityStamp stamp, ItemAddress[] addresses, CancellationToken ct, bool forging = false)
    {
        if (!connection.Session.Owns(stamp)) return;
        var gold = new ItemAddress(0, 0);
        bool includeGold = addresses.Contains(gold);
        var slots = store.ReadEquipmentEditSlots(character.AccountId, character.Id, addresses);
        foreach (var address in addresses)
        {
            if (!connection.Session.Owns(stamp)) return;
            byte[] body;
            int index = address.Slot - 363;
            var (state, balance) = slots[address];
            if (includeGold && address == gold)
                body = Cn110EquipmentEditWire.Gold(balance);
            else if (includeGold && addresses.Length >= 3 && state == null && address.Space == 0 && index >= 0 && index < SqliteAccountMaterialStore.ItemIds.Count)
            {
                uint material = SqliteAccountMaterialStore.ItemIds[index];
                body = Cn110EquipmentEditWire.SharedMaterial(address, material, balance);
            }
            else
                body = Cn110EquipmentEditWire.Slot(address, forging && state == null ? new byte[212] : state);
            byte[] wire = Cn115PacketCipher.Transform(connection.Cn115KeyMaterial, 14, body, true);
            await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 14, wire), "CN115 equipment slot update", ct);
        }
    }
}
