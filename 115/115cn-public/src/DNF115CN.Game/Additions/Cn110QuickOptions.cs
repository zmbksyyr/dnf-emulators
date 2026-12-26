#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn110QuickOptions(SqliteCharacterOptionStore store, IProtocolLog log)
{
    private readonly Cn110SparseSettingOrder order = new();
    public static readonly byte[] Groups = [6, 12, 13];
    public static int Capacity(byte group) => group switch
    { 6 => 175, 12 => 10, 13 => 3, _ => throw new InvalidDataException("Unsupported quick option group") };

    public static ClientSettingsCn115.Request Parse(ReadOnlySpan<byte> body)
    {
        var request = ClientSettingsCn115.Parse(body); byte group = (byte)request.RawTag;
        int capacity = Capacity(group);
        if (request.Scope != 0 || body.Length != ((8 + request.Entries.Length * 4 + 7) & ~7) ||
            request.Entries.Length > capacity || request.Entries.Any(row => row.Key >= capacity) ||
            request.Entries.Select(row => row.Key).Distinct().Count() != request.Entries.Length)
            throw new InvalidDataException("Invalid quick option map");
        return request;
    }

    // Native 16eef80/1783200: character-only descriptor1, ushort values and byte
    // presence map. Keep all raw modes/slot selections, including FFFF (unset).
    public static byte[] Snapshot(byte group, IEnumerable<CharacterOptionRecord> saved)
    {
        int capacity = Capacity(group); var rows = saved.Where(row => row.Group == group && row.Key < capacity).ToArray();
        if (rows.Select(row => row.Key).Distinct().Count() != rows.Length)
            throw new InvalidDataException("Corrupt quick option map");
        byte[] body = new byte[5122]; body[2] = group; body[3] = 1; body[4] = rows.Length == 0 ? (byte)0 : (byte)1;
        body.AsSpan(6, capacity * 2).Fill(255);
        foreach (var row in rows)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(6 + row.Key * 2), row.Value);
            body[6 + capacity * 2 + row.Key] = 1;
        }
        return body;
    }

    public async Task<bool> TrySaveAsync(GameConnectionState connection, byte[] body, CancellationToken ct, ushort? sequence = null)
    {
        if (body.Length < 3 || body[1] != 0 || !Groups.Contains(body[2])) return false;
        var stamp = connection.Session.ReadIdentity();
        if (!connection.Session.Owns(stamp) || stamp.Account is not long account || stamp.Character is not long character) return true;
        var request = Parse(body); byte group = (byte)request.RawTag;
        if (!connection.Session.Owns(stamp)) return true;
        var rows = request.Entries.Select(row => new ClientSettingRecord(row.Key, row.Value)).ToArray();
        bool Write(ClientSettingRecord[] accepted) => store.Save(account, character, group, accepted);
        bool saved = sequence.HasValue ? order.Save(connection, stamp, sequence.Value, 0, group, rows, row => row.Key, Write) : Write(rows);
        log.Write(saved ? ProtocolLogLevel.Info : ProtocolLogLevel.Warn, "QUICK-OPTIONS", $"group={group} entries={request.Entries.Length} saved={saved}", connection.ConnectionId);
        if (saved && connection.Session.Owns(stamp))
            await Cn110ClientPreferences.SendAsync(connection, stamp, 0, 2822, Snapshot(group, store.Read(account, character)), true, ct);
        return true;
    }

    public async Task RestoreAsync(GameConnectionState connection, CancellationToken ct, LogicalSession.IdentityStamp? expected = null)
    {
        var stamp = expected ?? connection.Session.ReadIdentity();
        if (!connection.Session.Owns(stamp) || stamp.Account is not long account || stamp.Character is not long character) return;
        await RestoreAsync(connection, stamp, store.Read(account, character), ct);
    }

    internal static async Task RestoreAsync(GameConnectionState connection, LogicalSession.IdentityStamp stamp,
        CharacterOptionRecord[] saved, CancellationToken ct)
    {
        foreach (byte group in Groups)
            await Cn110ClientPreferences.SendAsync(connection, stamp, 0, 2822, Snapshot(group, saved), true, ct);
    }
}
