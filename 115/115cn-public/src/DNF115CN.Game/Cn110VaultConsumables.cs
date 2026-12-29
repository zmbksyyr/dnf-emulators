#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public static class Cn110VaultConsumables
{
    // Native RVAs17704f0/17706c0 retain the 16B C44 layout and add vaults2/12/49.
    public static StackableUseCn115.Request Parse(ReadOnlySpan<byte> body)
    {
        if (body.Length != 16) throw new InvalidDataException("Unverified C44 request layout");
        if (!Cn115Storage.IsStorage(body[2])) return StackableUseCn115.Parse(body);
        short slot = BinaryPrimitives.ReadInt16LittleEndian(body);
        uint item = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(7));
        if (slot < 0 || item is 0 or uint.MaxValue || body.Slice(11).IndexOfAnyExcept((byte)0) >= 0)
            throw new InvalidDataException("Invalid vault consumable source");
        return new(slot, body[2], BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(3)), item);
    }

    public static InventoryItemRecord Source(Cn115Storage? storage, Cn115Inventory inventory,
        CharacterRecord character, StackableUseCn115.Request request)
    {
        if (!Cn115Storage.IsStorage(request.Space))
            return inventory.Items(character).SingleOrDefault(row => row.Address == new ItemAddress(request.Space, request.Slot) && row.Item == request.Item)
                ?? throw new InvalidDataException("Consumable source mismatch");
        var snapshot = (storage ?? throw new InvalidDataException("Consumable storage service unavailable")).Read(character.AccountId, character.Id);
        int capacity = request.Space switch { 2 => snapshot.FirstCapacity, 12 => snapshot.AccountCapacity, 49 => snapshot.SecondCapacity, _ => 0 };
        if (request.Slot >= capacity) throw new InvalidDataException("Consumable slot outside vault capacity");
        return snapshot.Items.SingleOrDefault(row => row.Address == new ItemAddress(request.Space, request.Slot) && row.Item == request.Item)
            ?? throw new InvalidDataException("Consumable source mismatch");
    }

    public static void RequireRecovery(StackableUseCn115.Request request, PvfConsumableRules.Rule rule,
        bool statPotion, bool helper, PvfClientDisguise.Rule? disguise, PvfClientUnlimitedBuff.Rule? unlimited, bool unlimitedRecovery = false)
    {
        if (Cn115Storage.IsStorage(request.Space) && ((rule.Type != "[waste]" && !unlimitedRecovery) || statPotion || helper || disguise != null || unlimited != null ||
            (rule.Hp == null && rule.Mp == null && rule.Cure == null && rule.Sanity == null)))
            throw new InvalidDataException("This vault port accepts ordinary recovery consumables only");
    }
}
