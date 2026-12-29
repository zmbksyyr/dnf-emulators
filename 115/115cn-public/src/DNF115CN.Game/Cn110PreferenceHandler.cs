#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn110PreferenceHandler(ushort opCode, Cn110ClientPreferences preferences) : IGameMessageHandler
{
    public byte Category => 1;
    public ushort OpCode => opCode;
    public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct) =>
        preferences.SaveAsync(OpCode, connection, frame, ct);
}

public sealed class Cn110SkillGuides(Cn110PreferenceStore store, IProtocolLog log) : IGameMessageHandler
{
    private sealed class Receipts
    {
        public readonly object Gate = new();
        public LogicalSession.IdentityStamp Owner;
        public readonly HashSet<ushort> Seen = [];
        public readonly Queue<ushort> Order = [];
    }
    private readonly ConditionalWeakTable<GameConnectionState, Receipts> receipts = new();
    public byte Category => 1;
    public ushort OpCode => 1532;

    public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        var stamp = connection.Session.ReadIdentity();
        if (stamp.Account is not long account || stamp.Character is not long character || !connection.Session.Owns(stamp) ||
            connection.Cn115KeyMaterial is not { Length: 334 } keys || frame.Length is < 21 or > 1053 || (frame.Length - 13) % 8 != 0)
            return Task.CompletedTask;
        try
        {
            byte[] plain = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), false);
            var entries = Cn110PreferenceWire.ParseGuides(plain);
            ushort sequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
            var replay = receipts.GetOrCreateValue(connection);
            lock (replay.Gate)
            {
                if (!connection.Session.Owns(stamp)) return Task.CompletedTask;
                if (replay.Owner != stamp)
                {
                    replay.Owner = stamp;
                    replay.Seen.Clear();
                    replay.Order.Clear();
                }
                // C1532 is an increment, not a snapshot. An already committed sequence
                // cannot be used a second time even with a different body or padding.
                if (!replay.Seen.Contains(sequence) && store.SaveGuides(account, character, entries))
                {
                    replay.Seen.Add(sequence); replay.Order.Enqueue(sequence);
                    if (replay.Order.Count > 256) replay.Seen.Remove(replay.Order.Dequeue());
                }
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or SqliteException or OverflowException)
        { log.Write(ProtocolLogLevel.Warn, "SKILL-GUIDES", "C1532 rejected: " + ex.Message, connection.ConnectionId); }
        return Task.CompletedTask;
    }

    // Older builds could save a full VP page without recording any C1532 history.
    // Project only confirmed choices into N1485, never into the character's counters.
    internal static KeyValuePair<ushort, byte>[] ForDisplay(KeyValuePair<ushort, byte>[] saved, SkillPageRecord[]? pages)
    {
        if (pages == null) return saved;
        Dictionary<ushort, byte>? result = null;
        foreach (var page in pages)
        {
            if (page.Points != 0 || page.Enhancement.Length != 21 || page.Evolution.Length != 40) continue;
            var selected = new HashSet<ushort>();
            if (!Collect(page.Enhancement, 7, selected) || !Collect(page.Evolution, 8, selected)) continue;
            result ??= saved.ToDictionary(row => row.Key, row => row.Value);
            if (result.Count + selected.Count(id => !result.ContainsKey(id)) > byte.MaxValue) continue;
            foreach (ushort id in selected) result[id] = 5;
        }
        return result == null ? saved : result.OrderBy(row => row.Key).ToArray();

        static bool Collect(ReadOnlySpan<byte> rows, int width, HashSet<ushort> selected)
        {
            var seen = new HashSet<ushort>();
            for (; !rows.IsEmpty; rows = rows[width..])
            {
                ushort id = BinaryPrimitives.ReadUInt16LittleEndian(rows);
                if (id == 0 || !seen.Add(id) || BinaryPrimitives.ReadUInt32LittleEndian(rows[2..]) is not (1 or 2)) return false;
                selected.Add(id);
            }
            return true;
        }
    }

    public Task RestoreAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct, SkillPageRecord[]? pages = null)
    {
        var stamp = connection.Session.ReadIdentity();
        if (stamp.Account != character.AccountId || stamp.Character != character.Id || !connection.Session.Owns(stamp)) return Task.CompletedTask;
        return Cn110ClientPreferences.SendAsync(connection, stamp, 0, 1485,
            Cn110PreferenceWire.RestoreGuides(ForDisplay(store.ReadGuides(character.AccountId, character.Id), pages)), false, ct);
    }
}
