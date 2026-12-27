#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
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
        public readonly HashSet<string> Seen = [];
        public readonly Queue<string> Order = [];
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
            string key = $"{stamp.Authentication}:{stamp.Selection}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}:{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(plain))}";
            var replay = receipts.GetOrCreateValue(connection);
            lock (replay.Gate)
            {
                if (!replay.Seen.Contains(key) && connection.Session.Owns(stamp) && store.SaveGuides(account, character, entries))
                {
                    replay.Seen.Add(key); replay.Order.Enqueue(key);
                    if (replay.Order.Count > 256) replay.Seen.Remove(replay.Order.Dequeue());
                }
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or SqliteException or OverflowException)
        { log.Write(ProtocolLogLevel.Warn, "SKILL-GUIDES", "C1532 rejected: " + ex.Message, connection.ConnectionId); }
        return Task.CompletedTask;
    }

    public Task RestoreAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
    {
        var stamp = connection.Session.ReadIdentity();
        if (stamp.Account != character.AccountId || stamp.Character != character.Id || !connection.Session.Owns(stamp)) return Task.CompletedTask;
        return Cn110ClientPreferences.SendAsync(connection, stamp, 0, 1485,
            Cn110PreferenceWire.RestoreGuides(store.ReadGuides(character.AccountId, character.Id)), false, ct);
    }
}
