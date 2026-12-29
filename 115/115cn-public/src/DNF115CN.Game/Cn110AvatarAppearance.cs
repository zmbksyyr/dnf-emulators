#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
namespace DNF115CN.Game.Protocol;
public sealed partial class Cn115Inventory
{
    sealed class AvatarSourceView
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);
        public LogicalSession.IdentityStamp? Owner;
        public byte[]? Body;
    }
    readonly ConditionalWeakTable<GameConnectionState, AvatarSourceView> avatarSourceViews = new();
    // Native e5c3e0 + 16f3700: twelve explicit part/ushort pairs, bag index +12.
    // Parts retain their actual index, including main aura9, weapon10, aura look11.
    private bool ValidCloneSource(InventoryItemRecord original, InventoryItemRecord look) =>
        original.Address.Space == 3 && original.Address.Slot is >= 0 and <= 11 && look.Address.Space == 1 &&
        IsClone(original.Item) && !IsClone(look.Item) && Rule(original.Item)?.Type is string type && type == Rule(look.Item)?.Type;
    public byte[] BuildAvatarSourcePositions(CharacterRecord character)
    {
        var owned = Items(character).ToDictionary(row => row.Instance);
        var positions = new Dictionary<byte, short>();
        foreach (var link in store.AppearanceLinks(character.AccountId, character.Id))
        {
            if (!owned.TryGetValue(link.Key, out var original) || !owned.TryGetValue(link.Value, out var look) ||
                !ValidCloneSource(original, look))
                continue;
            positions.Add((byte)original.Address.Slot, look.Address.Slot);
        }
        byte[] body = new byte[37]; body[0] = 12;
        for (byte part = 0; part < 12; part++)
        {
            body[part * 3 + 1] = part;
            ushort position = positions.TryGetValue(part, out short slot) ? checked((ushort)(slot + 12)) : ushort.MaxValue;
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(part * 3 + 2), position);
        }
        return body;
    }
    public async Task SendAvatarSourcePositionsAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct, bool force = false)
    {
        var stamp = connection.Session.ReadIdentity();
        if (!OwnsAvatarView(connection, stamp, character) || connection.Cn115KeyMaterial is not { Length: 334 } keys) return;
        var view = avatarSourceViews.GetValue(connection, _ => new());
        await view.Gate.WaitAsync(ct);
        try
        {
            if (!OwnsAvatarView(connection, stamp, character)) return;
            byte[] body = BuildAvatarSourcePositions(character);
            if (!force && view.Owner == stamp && view.Body != null && body.AsSpan().SequenceEqual(view.Body)) return;
            await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 1437, Cn115PacketCipher.Transform(keys, 1437, body, true)), "CN110 clone avatar source positions", ct);
            // Failed sends or a concurrent character switch must not mark the view delivered.
            if (OwnsAvatarView(connection, stamp, character)) { view.Owner = stamp; view.Body = body; }
        }
        finally { view.Gate.Release(); }
    }
    // In mode0 the outfit entries are the visible town model, not the
    // authoritative equipment inventory.  Resolve a complete artifact outfit
    // to its actual owned appearance pieces; mode1 still sends the clone
    // equipment, links, sockets, abilities and instance IDs unchanged.
    public TownSlayerEntityCn115.Equipment[] TownArtifactAppearance(CharacterRecord character,
        TownSlayerEntityCn115.Equipment[] appearance, out bool hasCloneArtifact)
    {
        hasCloneArtifact = false;
        if (ArtifactAvatars?.Outfit(character) == null) return appearance;
        var result = appearance.ToArray();
        for (int i = 0; i < result.Length; i++)
        {
            var entry = result[i];
            if (entry.Slot >= 8 || !IsClone(entry.ItemId)) continue;
            uint look = BinaryPrimitives.ReadUInt32LittleEndian(entry.Tail.AsSpan(13));
            if (look == 0 || IsClone(look)) { hasCloneArtifact = false; return appearance; }
            var visualTail = entry.Tail.ToArray();
            visualTail.AsSpan(13, 4).Clear();
            result[i] = entry with { ItemId = look, Tail = visualTail };
            hasCloneArtifact = true;
        }
        return result;
    }
    public async Task SendTownArtifactVisualAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
    {
        var stamp = connection.Session.ReadIdentity();
        if (!OwnsAvatarView(connection, stamp, character) || !Cn115ArtifactAvatars.InTown(connection) ||
            connection.StreamBroken || connection.Cn115KeyMaterial is not { Length: 334 }) return;
        _ = TownArtifactAppearance(character, Appearance(character), out bool cloned);
        if (!cloned || !OwnsAvatarView(connection, stamp, character)) return;
        await connection.Sink.SendAsync(BuildAppearance(connection, character), "CN115 resolved artifact town visual", ct);
    }
    static bool OwnsAvatarView(GameConnectionState connection, LogicalSession.IdentityStamp stamp, CharacterRecord character) =>
        connection.Session.Owns(stamp) && stamp.Account == character.AccountId && stamp.Character == character.Id;
}
public static class Cn110AppearanceMovement
{
    // Native 14eafe0 tests both directions and the incoming item, not the outgoing one.
    public static string? LockedPart(CharacterRecord character, ItemMoveCn115.Request move)
    {
        foreach (var (slot, mask, name) in new[] { ((short)11, (byte)8, "光环"), ((short)33, (byte)32, "宠物") })
            if ((character.EquipmentSlots & mask) == 0 &&
                (move.OtherBag == 3 && move.OtherSlot == slot && move.Item != 0 || move.Bag == 3 && move.Slot == slot && move.OtherItem != 0)) return name;
        return null;
    }
    // Native 172de90: a 32-byte failure, bag bytes at3 and4; no success trailer.
    public static byte[] Failure(ItemMoveCn115.Request move)
    {
        _ = ItemMoveCn115.BuildRequest(move);
        byte[] body = new byte[32]; body[3] = move.Bag; body[4] = move.OtherBag; return body;
    }
    // Native 1783b10: kind0, byte-count int32, codepage936 text, no terminator.
    public static byte[] UnlockNotice(string part)
    {
        if (part is not ("光环" or "宠物")) throw new ArgumentException("Unsupported appearance part", nameof(part));
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        byte[] text = Encoding.GetEncoding(936).GetBytes($"{part}幻化栏尚未开启，请先使用{part}幻化栏扩展券。");
        byte[] body = new byte[text.Length + 5]; BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(1), text.Length); text.CopyTo(body, 5); return body;
    }
    public static async Task<bool> RejectLockedAsync(GameConnectionState connection, CharacterRecord character,
        ItemMoveCn115.Request move, Cn115Inventory inventory, CancellationToken ct)
    {
        string? part = LockedPart(character, move); if (part == null) return false;
        var stamp = connection.Session.ReadIdentity();
        bool Owns() => connection.Session.Owns(stamp) && stamp.Account == character.AccountId && stamp.Character == character.Id;
        if (!Owns() || connection.Cn115KeyMaterial is not { Length: 334 } keys) return true;
        await connection.Sink.SendAsync(GamePacketCn115.Seal(1, 19, Cn115PacketCipher.Transform(keys, 19, Failure(move), true)), "CN110 locked appearance movement rejected", ct);
        if (!Owns()) return true;
        await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 488, Cn115PacketCipher.Transform(keys, 488, UnlockNotice(part), true)), "CN110 appearance unlock required", ct);
        if (Owns()) await inventory.RefreshAsync(connection, character, ct);
        if (Owns()) await inventory.SendBagsAsync(connection, character, ct);
        return true;
    }
}
