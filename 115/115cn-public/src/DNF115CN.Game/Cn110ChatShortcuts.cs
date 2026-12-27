#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class Cn110ChatShortcuts(Cn110ChatShortcutStore store)
{
    const byte Group = 7;

    public async Task SaveAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, byte[] plain, CancellationToken ct)
    {
        var stamp = connection.Session.ReadIdentity();
        if (!connection.Session.Owns(stamp) || stamp.Account is not long account || stamp.Character is not long character ||
            connection.ClientSettingsReadyCharacter != character || connection.ChatShortcutSequence is not ushort last) return;
        ushort sequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
        ushort delta = unchecked((ushort)(sequence - last));
        if (delta == 0 || delta >= 32768) return;
        if (plain.Length < 8 || plain[1] > 1 || plain[2] != Group)
            throw new InvalidDataException("Invalid chat shortcut header");
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(plain.AsSpan(4));
        if (count > Cn110ChatShortcutStore.Slots || plain.Length != ((8 + (int)count * Cn110ChatShortcutStore.RowBytes + 7) & ~7))
            throw new InvalidDataException("Invalid chat shortcut payload length");
        var rows = plain.AsSpan(8, (int)count * Cn110ChatShortcutStore.RowBytes).ToArray();
        if (!connection.Session.Owns(stamp) || !store.SaveStableR146(account, character, plain[1], rows, stamp.Authentication, stamp.Selection, sequence)) return;
        if (!connection.Session.Owns(stamp)) return;
        connection.ChatShortcutSequence = sequence;
        await RestoreAsync(connection, stamp, ct);
    }

    public async Task RestoreAsync(GameConnectionState connection, LogicalSession.IdentityStamp stamp, CancellationToken ct)
    {
        if (!connection.Session.Owns(stamp) || stamp.Account is not long account || stamp.Character is not long character ||
            store.Read(account, character) is not { } rows) return;
        ushort? sequence = connection.ChatShortcutSequence;
        await Cn110ClientPreferences.SendAsync(connection, stamp, 0, 2822, Snapshot(1, rows.Account), true, ct);
        if (connection.ChatShortcutSequence != sequence) return;
        await Cn110ClientPreferences.SendAsync(connection, stamp, 0, 2822, Snapshot(0, rows.Character), true, ct);
    }

    private static byte[] Snapshot(byte scope, byte[]? rows)
    {
        byte[] result = new byte[5122];
        result[1] = scope;
        result[2] = Group;
        result[3] = 3;
        if (rows == null) return result;
        Cn110ChatShortcutStore.Validate(rows);
        result[4] = 1;
        for (int at = 0; at < rows.Length; at += Cn110ChatShortcutStore.RowBytes)
        {
            int slot = BinaryPrimitives.ReadUInt16LittleEndian(rows.AsSpan(at));
            rows.AsSpan(at + 2, Cn110ChatShortcutStore.TextBytes).CopyTo(result.AsSpan(6 + slot * Cn110ChatShortcutStore.TextBytes));
            result[6 + Cn110ChatShortcutStore.Slots * Cn110ChatShortcutStore.TextBytes + slot] = 1;
        }
        return result;
    }
}
