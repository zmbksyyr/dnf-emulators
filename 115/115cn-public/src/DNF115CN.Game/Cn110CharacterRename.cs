#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Game.Protocol.Handlers;

namespace DNF115CN.Game.Protocol;

public static class Cn110CharacterRename
{
    public sealed record Request(byte RosterIndex, byte[] OldName, byte[] NewName, byte Branch, ushort Slot);

    // Native RVA16efad0; C135 has 16-byte blocks, at most 96 bytes of plaintext.
    public static Request Parse(ReadOnlySpan<byte> body)
    {
        if (body.Length is < 16 or > 96 || body.Length % 16 != 0)
            throw new InvalidDataException("Invalid C135 body size");
        uint oldLength = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1));
        if (oldLength is < 1 or > 64 || 9L + oldLength > body.Length)
            throw new InvalidDataException("Invalid previous-name length");
        int next = checked(5 + (int)oldLength);
        uint newLength = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(next));
        if (newLength is < 1 or > 12 || next + 7L + newLength > body.Length)
            throw new InvalidDataException("Invalid replacement-name length");
        byte[] name = body.Slice(next + 4, (int)newLength).ToArray();
        if (name.Contains((byte)0)) throw new InvalidDataException("NUL in character name");
        int tail = next + 4 + (int)newLength;
        return new(body[0], body.Slice(5, (int)oldLength).ToArray(), name, body[tail],
            BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(tail + 1)));
    }

    // Native RVA16efd40; encryption supplies block padding.
    public static byte[] Result(ushort error = 0) => error == 0
        ? [1] : [0, (byte)error, (byte)(error >> 8)];

    // RVA 0x14be0, called by the old-name and new-name validity checks through 0x14c20.
    private const string ForbiddenPunctuation = "%\\\"'<> &*-_|~.,:;`";

    public static byte[] CooldownNotice(long until)
    {
        var local = DateTimeOffset.FromUnixTimeSeconds(until).ToOffset(TimeSpan.FromHours(8));
        string date = local.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        byte[] message = Encoding.GetEncoding(936).GetBytes($"更改角色名称后90天内无法再次更名，{date}后可再次使用。");
        byte[] body = new byte[5 + message.Length];
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(1), message.Length);
        message.CopyTo(body, 5);
        return body;
    }

    public static bool IsUsableName(string name, byte[] bytes)
    {
        if (bytes.Length is < 1 or > 12 || string.IsNullOrWhiteSpace(name) ||
            name.Any(c => char.IsControl(c) || ForbiddenPunctuation.Contains(c)) || name.Contains("stdnf", StringComparison.OrdinalIgnoreCase)) return false;
        try { return Cn115NameCheckHandler.DecodeName(bytes) == name; }
        catch (ArgumentException) { return false; }
        catch (InvalidDataException) { return false; }
    }

    public static bool IsTicket(PvfContentRecord? source)
    {
        if (source == null) return false;
        if (source.Path.Replace('\\', '/').Equals("stackable/cash/chn_character_rename.stk", StringComparison.OrdinalIgnoreCase))
            return true;
        return source.Sections.TryGetProperty("[action type]", out var action) &&
            action.ValueKind == JsonValueKind.Array && action.GetArrayLength() == 1 &&
            action[0].ValueKind == JsonValueKind.Array && action[0].GetArrayLength() == 1 &&
            action[0][0].ValueKind == JsonValueKind.String && action[0][0].GetString() == "[character name change]";
    }

    public static (InventoryConsumption[] Materials, EquipmentSharedConsumption[] Shared) Materials(
        PvfContentRecord script, InventoryItemRecord ticket, CharacterRecord character, Cn115Inventory inventory,
        Cn115ShopInventory delivery, DateTimeOffset now)
    {
        // Native RVA12a1b40: [need material] on cash/event stackables (e.g. 490720240 -> 10015553 x 15)
        // is NPC shop purchase-price metadata, not an extra consumption cost when using the rename card.
        if (script.Sections.TryGetProperty("[need material]", out var section))
        {
            foreach (var pair in section.EnumerateArray().SelectMany(row => row.EnumerateArray().Chunk(2)))
            {
                if (pair.Length != 2 || pair[0].ValueKind != JsonValueKind.Number || !pair[0].TryGetUInt32(out uint id) || id is 0 or uint.MaxValue ||
                    pair[1].ValueKind != JsonValueKind.Number || !pair[1].TryGetUInt32(out uint count) || count == 0 || id == ticket.Item)
                    throw new InvalidDataException("Unsupported rename material rule");
            }
        }
        return (Array.Empty<InventoryConsumption>(), Array.Empty<EquipmentSharedConsumption>());
    }
}
