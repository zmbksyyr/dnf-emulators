#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public static class Cn110PreferenceWire
{
    public sealed record SaveRequest(string Kind, int Slot, byte[] Value);
    public sealed record ScopedRequest(byte Scope, byte Group, byte[] Entries);

    public static SaveRequest Parse(ushort op, ReadOnlySpan<byte> body)
    {
        switch (op)
        {
            case 1950:
                Length(body, 1402); return new("gamepad-keys", 0, body.Slice(1, 1401).ToArray());
            case 1951:
                Length(body, 12); return new("gamepad-options", 0, body.Slice(2, 10).ToArray());
            case 2180:
                Length(body, 1052);
                if (body[0] > 4) break;
                return new("preset", body[0], body.Slice(1, 1050).ToArray());
            case 2039:
                if (body.Length < 2) break;
                int length = body[0] * 25;
                Length(body, length + 2);
                if (body[length + 1] > 1) break;
                return new("emoticon", body[length + 1], body.Slice(1, length).ToArray());
            case 2167:
                Length(body, 101); var used = new HashSet<short>();
                for (int at = 1; at < 101; at += 2)
                {
                    short channel = BinaryPrimitives.ReadInt16LittleEndian(body.Slice(at));
                    if (channel != -1 && !used.Add(channel)) throw new InvalidDataException("Repeated hidden channel");
                }
                return new("hidden", 0, body.Slice(1, 100).ToArray());
            case 2388:
                Length(body, 32); if (body[0] != 0) break;
                byte[] message = body.Slice(1, 31).ToArray(); int end = Array.IndexOf(message, (byte)0);
                if (end >= 0) message = message[..end];
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback).GetString(message);
                return new("message", 0, message);
        }
        throw new InvalidDataException("Invalid preference request");
    }

    private static void Length(ReadOnlySpan<byte> body, int logical)
    {
        if (body.Length < logical || body.Length > logical + 16) throw new InvalidDataException("Invalid preference length");
    }

    public static bool Supports(byte scope, byte group) => scope <= 1 &&
        ((scope == 1 && group is 2 or 8) || (group is >= 14 and <= 18 or >= 24 and <= 26 && (scope == 1 || group != 25)));

    public static ScopedRequest ParseScoped(ReadOnlySpan<byte> body)
    {
        if (body.Length < 8 || !Supports(body[1], body[2])) throw new InvalidDataException("Unsupported scoped settings");
        byte scope = body[1], group = body[2]; int width = Cn110PreferenceStore.Width(group), capacity = Cn110PreferenceStore.Capacity(group);
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4));
        if (count > capacity || body.Length != ((8 + checked((int)count) * width + 7) & ~7))
            throw new InvalidDataException("Invalid scoped setting count");
        byte[] entries = body.Slice(8, checked((int)count) * width).ToArray(); var used = new HashSet<ushort>();
        for (int at = 0; at < entries.Length; at += width)
        {
            ushort key = BinaryPrimitives.ReadUInt16LittleEndian(entries.AsSpan(at));
            if (key >= capacity || !used.Add(key)) throw new InvalidDataException("Repeated or out of range scoped setting key");
        }
        return new(scope, group, entries);
    }

    public static byte[] RestoreScoped(byte scope, byte group, byte[]? rows)
    {
        if (!Supports(scope, group)) throw new InvalidDataException("Unsupported scoped setting restore");
        int capacity = Cn110PreferenceStore.Capacity(group), width = Cn110PreferenceStore.Width(group) - 2;
        byte[] body = new byte[5122]; body[1] = scope;
        body[2] = group; body[3] = group is 2 or 8 or 25 ? (byte)2 : (byte)3; body[4] = rows == null ? (byte)0 : (byte)1;
        if (width == 2) body.AsSpan(6, capacity * width).Fill(255);
        else if (group == 2)
            for (int key = 0; key < capacity; key++) body.AsSpan(6 + key * width, 2).Fill(255);
        if (rows == null) return body;
        if (rows.Length % (width + 2) != 0) throw new InvalidDataException("Corrupt scoped setting snapshot");
        for (int at = 0; at < rows.Length; at += width + 2)
        {
            ushort key = BinaryPrimitives.ReadUInt16LittleEndian(rows.AsSpan(at));
            if (key >= capacity) throw new InvalidDataException("Corrupt scoped setting key");
            rows.AsSpan(at + 2, width).CopyTo(body.AsSpan(6 + key * width)); body[6 + capacity * width + key] = 1;
        }
        return body;
    }

    public static Dictionary<ushort, byte> ParseGuides(ReadOnlySpan<byte> body)
    {
        if (body.Length < 1 || body[0] == 0) throw new InvalidDataException("Empty skill guide request");
        Length(body, 1 + body[0] * 4); var result = new Dictionary<ushort, byte>();
        for (int at = 1; at < 1 + body[0] * 4; at += 4)
            if (body[at] != 0 || body[at + 3] == 0 || !result.TryAdd(BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(at + 1)), body[at + 3]))
                throw new InvalidDataException("Repeated or empty skill guide entry");
        return result;
    }

    public static byte[] RestoreGuides(KeyValuePair<ushort, byte>[] rows)
    {
        if (rows.Length > 255) throw new InvalidDataException("Too many skill guide entries");
        byte[] body = new byte[1 + rows.Length * 3]; body[0] = checked((byte)rows.Length);
        for (int i = 0; i < rows.Length; i++)
        { BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1 + i * 3), rows[i].Key); body[3 + i * 3] = rows[i].Value; }
        return body;
    }

    public static byte[] DefaultHiddenChannels(IReadOnlyList<PvfToken> tokens)
    {
        byte[] result = Enumerable.Repeat((byte)255, 100).ToArray();
        bool active = false; int count = 0;
        foreach (var token in tokens)
        {
            string? label = token.Label ?? token.Text?.Trim();
            if (label == "default hide channel list") { active = true; continue; }
            if (!active) continue;
            if (token.Kind == 3) break;
            if (token.IsInteger && count < 50)
                BinaryPrimitives.WriteInt16LittleEndian(result.AsSpan(count++ * 2), checked((short)token.Bits));
        }
        return result;
    }
}

// C2377 carries sparse maps. A delayed packet can still be the first update for an unrelated slot.
internal sealed class Cn110SparseSettingOrder
{
    private readonly ConditionalWeakTable<GameConnectionState, History> connections = new();
    private sealed class History
    {
        internal LogicalSession.IdentityStamp Identity;
        internal readonly Dictionary<(byte Scope, byte Group, int Key), (ushort Sequence, long Time)> Slots = new();
    }

    internal static bool Newer(ushort next, ushort previous) => unchecked((ushort)(next - previous)) is > 0 and < 32768;

    internal bool Save<T>(GameConnectionState connection, LogicalSession.IdentityStamp stamp, ushort sequence,
        byte scope, byte group, T[] rows, Func<T, int> key, Func<T[], bool> write)
    {
        var history = connections.GetOrCreateValue(connection);
        lock (history)
        {
            if (!connection.Session.Owns(stamp)) return false;
            if (history.Identity != stamp)
            {
                history.Slots.Clear();
                history.Identity = stamp;
            }
            long now = Environment.TickCount64;
            if (rows.Length == 0) return write(rows);
            var accepted = rows.Where(row => !history.Slots.TryGetValue((scope, group, key(row)), out var last)
                || now - last.Time > 30_000 || Newer(sequence, last.Sequence)).ToArray();
            if (accepted.Length == 0 || !write(accepted)) return false;
            foreach (var row in accepted)
                history.Slots[(scope, group, key(row))] = (sequence, now);
            return true;
        }
    }
}

public sealed class Cn110ClientPreferences(Cn110PreferenceStore store, SqliteCharacterOptionStore characterOptions, IProtocolLog log,
    Func<byte[]>? defaultHiddenChannels = null)
{
    public static readonly ushort[] SaveOperations = [1950, 1951, 2039, 2180, 2167, 2388];
    private static readonly byte[] ScalarGroups = [14, 15, 16, 17, 18, 24, 25, 26];
    public Cn110ChatShortcuts ChatShortcuts { get; } = new(store.ChatShortcuts);
    public Cn110QuickOptions? QuickOptions { get; set; }
    private readonly Cn110SparseSettingOrder scopedOrder = new();

    private sealed class SaveHistory
    {
        public long AccountRevision;
        public LogicalSession.IdentityStamp Identity;
        public readonly Dictionary<(string Kind, int Slot), (ushort Sequence, long Time, byte[] Digest)> Fields = new();
    }
    private readonly ConditionalWeakTable<GameConnectionState, SaveHistory> saves = new();

    private bool SaveField(GameConnectionState c, LogicalSession.IdentityStamp stamp, long account, long character,
        ushort sequence, Cn110PreferenceWire.SaveRequest request)
    {
        var history = saves.GetOrCreateValue(c);
        lock (history)
        {
            if (!c.Session.Owns(stamp)) return false;
            if (history.Identity != stamp)
            {
                history.Fields.Clear();
                history.Identity = stamp;
            }
            var field = (request.Kind, request.Slot);
            long now = Environment.TickCount64;
            byte[] digest = System.Security.Cryptography.SHA256.HashData(request.Value);
            if (history.Fields.TryGetValue(field, out var last) && now - last.Time <= 30_000)
            {
                if (sequence == last.Sequence) return digest.AsSpan().SequenceEqual(last.Digest);
                if (!Cn110SparseSettingOrder.Newer(sequence, last.Sequence)) return false;
            }
            if (!store.SaveStableR146(account, character, request.Kind, request.Slot, request.Value, stamp.Authentication, stamp.Selection, sequence)) return false;
            history.Fields[field] = (sequence, now, digest);
            if (request.Kind != "message") history.AccountRevision++;
            return true;
        }
    }

    public bool TrySaveScoped(GameConnectionState connection, byte[] body, ushort sequence)
    {
        if (body.Length < 3 || !Cn110PreferenceWire.Supports(body[1], body[2])) return false;
        var stamp = connection.Session.ReadIdentity();
        if (stamp.Account is not long account || stamp.Character is not long character || !connection.Session.Owns(stamp)) return true;
        var request = Cn110PreferenceWire.ParseScoped(body);
        int width = Cn110PreferenceStore.Width(request.Group);
        var rows = request.Entries.Chunk(width).ToArray();
        bool saved;
        if (request.Scope == 1)
        {
            saved = store.SaveScopedStableR146(account, character, request.Group, rows,
                stamp.Authentication, stamp.Selection, sequence);
            if (saved)
            {
                var history = saves.GetOrCreateValue(connection);
                lock (history) history.AccountRevision++;
            }
        }
        else
        {
            saved = characterOptions.SaveStableR146(account, character, request.Group, rows.Select(row =>
                new ClientSettingRecord(BinaryPrimitives.ReadUInt16LittleEndian(row),
                    BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(2)))).ToArray(),
                stamp.Authentication, stamp.Selection, sequence);
        }
        if (!saved) throw new InvalidDataException("Scoped setting replay conflict");
        return true;
    }

    public async Task SaveAsync(ushort op, GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        var stamp = connection.Session.ReadIdentity();
        if (stamp.Account is not long account || stamp.Character is not long character || !connection.Session.Owns(stamp) ||
            connection.Cn115KeyMaterial is not { Length: 334 } keys || frame.Length is < 21 or > 6437 || (frame.Length - 13) % 8 != 0) return;
        byte[] response;
        Cn110PreferenceWire.SaveRequest? request = null;
        try
        {
            byte[] plain = Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), false);
            request = Cn110PreferenceWire.Parse(op, plain);
            bool saved = SaveField(connection, stamp, account, character, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), request);
            response = saved ? [1] : Failure(op, request.Slot);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or SqliteException or OverflowException)
        {
            response = Failure(op, request?.Slot ?? 0);
            if (op == 2388 && ex is DecoderFallbackException) response = [0, 159, 0];
            log.Write(ProtocolLogLevel.Warn, "PREFERENCES", $"C{op} rejected: {ex.Message}", connection.ConnectionId);
        }
        if (connection.Session.ReadIdentity() != stamp) return;
        await SendAsync(connection, stamp, 1, op, response, false, ct).ConfigureAwait(false);
        if (response[0] == 1 && request?.Kind == "emoticon" && connection.Session.Owns(stamp) &&
            store.Read(account, "emoticon", request.Slot) is { } current && current.AsSpan().SequenceEqual(request.Value))
            await SendAsync(connection, stamp, 0, 2243, Emoticons(request.Slot, request.Value), false, ct).ConfigureAwait(false);
    }

    private static byte[] Failure(ushort op, int slot) => op switch { 2180 => [0, (byte)slot], 2388 => [0, 7, 0], _ => [0] };
    private static byte[] Emoticons(int set, byte[] entries) => [(byte)set, checked((byte)(entries.Length / 25)), .. entries];

    public async Task RestoreAccountAsync(GameConnectionState connection, long account, CancellationToken ct)
    {
        var stamp = connection.Session.ReadIdentity();
        if (stamp.Account != account || account <= 0) return;
        var history = saves.GetOrCreateValue(connection);
        var sent = new Dictionary<(ushort Op, int Slot), byte[]>();
        bool current() => !connection.StreamBroken && !connection.Disconnected.IsCancellationRequested &&
            connection.Session.ReadIdentity() == stamp;
        long revision;
        lock (history) revision = history.AccountRevision;
        bool first = true;
        while (current())
        {
            ct.ThrowIfCancellationRequested();
            var snapshot = store.ReadAccountSnapshot(account);
            foreach (var packet in AccountNotifications(snapshot, sent))
            {
                if (!current()) return;
                var key = (packet.Op, packet.Slot);
                if (sent.TryGetValue(key, out var old) && old.AsSpan().SequenceEqual(packet.Body)) continue;
                await SendAsync(connection, stamp, 0, packet.Op, packet.Body, packet.Compressed, ct).ConfigureAwait(false);
                sent[key] = packet.Body;
                // Finish the initial SQLite snapshot in order. During a correction, merge newer saves.
                if (!first && Volatile.Read(ref history.AccountRevision) != revision) break;
            }
            lock (history)
            {
                if (revision == history.AccountRevision) return;
                revision = history.AccountRevision;
            }
            first = false;
        }
    }

    private IEnumerable<(ushort Op, int Slot, byte[] Body, bool Compressed)> AccountNotifications(
        Dictionary<(string Kind, int Slot), byte[]> snapshot, Dictionary<(ushort Op, int Slot), byte[]> sent)
    {
        byte[] presets = new byte[5250]; presets[0] = 1;
        for (int slot = 0; slot < 5; slot++) snapshot.GetValueOrDefault(("preset", slot))?.CopyTo(presets, slot * 1050);
        yield return (2509, 0, presets, true);
        for (int set = 0; set < 2; set++)
            yield return (2243, set, Emoticons(set, snapshot.GetValueOrDefault(("emoticon", set)) ?? []), false);
        byte[] gamepad = new byte[1411]; gamepad[0] = 1;
        snapshot.GetValueOrDefault(("gamepad-keys", 0))?.CopyTo(gamepad, 0); snapshot.GetValueOrDefault(("gamepad-options", 0))?.CopyTo(gamepad, 1401);
        yield return (2128, 0, gamepad, false);
        byte[] hidden = snapshot.GetValueOrDefault(("hidden", 0)) ?? defaultHiddenChannels?.Invoke() ?? Enumerable.Repeat((byte)255, 100).ToArray();
        if (hidden.Length != 100) throw new InvalidDataException("Invalid default hidden channel snapshot");
        yield return (2469, 0, hidden, false);
        foreach (byte group in new byte[] { 2, 8 }.Concat(ScalarGroups))
        {
            byte[]? rows = snapshot.GetValueOrDefault(("scoped", group));
            if (rows != null || group is 2 or 8 or 25 || sent.ContainsKey((2822, group)))
                yield return (2822, group, Cn110PreferenceWire.RestoreScoped(1, group, rows), true);
        }
    }

    public async Task RestoreCharacterAsync(GameConnectionState connection, long account, long character, CancellationToken ct)
    {
        var stamp = connection.Session.ReadIdentity();
        if (stamp.Account != account || stamp.Character != character || !connection.Session.Owns(stamp)) return;
        var saved = characterOptions.Read(account, character);
        // Groups18-20 already belong to the old dungeon-guide snapshot and remain there.
        foreach (byte group in ScalarGroups.Where(g => g is not (18 or 25)))
        {
            var values = saved.Where(r => r.Group == group && r.Key < Cn110PreferenceStore.Capacity(group)).ToArray();
            byte[] rows = new byte[values.Length * 4];
            for (int i = 0; i < values.Length; i++)
            { BinaryPrimitives.WriteUInt16LittleEndian(rows.AsSpan(i * 4), values[i].Key); BinaryPrimitives.WriteUInt16LittleEndian(rows.AsSpan(i * 4 + 2), values[i].Value); }
            await RestoreScopedAsync(connection, stamp, 0, group, values.Length == 0 ? null : rows, ct).ConfigureAwait(false);
        }
        if (QuickOptions != null) await Cn110QuickOptions.RestoreAsync(connection, stamp, saved, ct).ConfigureAwait(false);
        await ChatShortcuts.RestoreAsync(connection, stamp, ct).ConfigureAwait(false);
    }

    private static Task RestoreScopedAsync(GameConnectionState connection, LogicalSession.IdentityStamp stamp,
        byte scope, byte group, byte[]? rows, CancellationToken ct) =>
        SendAsync(connection, stamp, 0, 2822, Cn110PreferenceWire.RestoreScoped(scope, group, rows), true, ct);

    internal static async Task SendAsync(GameConnectionState connection, LogicalSession.IdentityStamp stamp,
        byte category, ushort op, byte[] plain, bool compressed, CancellationToken ct)
    {
        if (connection.Session.ReadIdentity() != stamp || connection.Cn115KeyMaterial is not { Length: 334 } keys) return;
        if (compressed)
        {
            using var stream = new MemoryStream();
            using (var zip = new ZLibStream(stream, CompressionLevel.Optimal, true)) zip.Write(plain);
            plain = stream.ToArray();
        }
        byte[] cipher = Cn115PacketCipher.Transform(keys, op, SkillLearningCn115.Pad(plain, compressed ? 8 : 16), true);
        await connection.Sink.SendAsync(GamePacketCn115.Seal(category, op, cipher, compressed), $"CN110 preferences {op}", ct).ConfigureAwait(false);
    }
}
