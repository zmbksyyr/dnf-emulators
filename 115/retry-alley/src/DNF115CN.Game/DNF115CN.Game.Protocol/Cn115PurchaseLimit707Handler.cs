#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Current sub_143337520 sends one u32. Successful sub_144FB52D0 consumes
/// two counted lists for each scope 0,1,3. Triples are item/count/extra quota.
/// </summary>
public sealed class Cn115PurchaseLimit707Handler(SqliteCashShopStore store,
    Func<uint, PvfContentRecord?> itemSource, Func<DateTimeOffset, string> purchaseDay,
    Func<DateTimeOffset, string>? purchaseWeek, IProtocolLog log) : IGameMessageHandler
{
    public const ushort RequestOpCode = 707;
    public const int MaximumRows = 4096;
    public byte Category => 1;
    public ushort OpCode => RequestOpCode;
    public Func<long,long,DateTimeOffset?>? IsolatedFixtureUtc { get; init; }

    public sealed record Entry(byte Scope, uint Item, uint Purchased);

    public static uint ParseRequest(ReadOnlySpan<byte> body)
    {
        int block = Cn115CipherDispatch.Slots[Cn115CipherDispatch.SelectAlgo(RequestOpCode)].BlockSize;
        int padded = ((4 + block - 1) / block) * block;
        if ((body.Length != 4 && body.Length != padded) || body[4..].IndexOfAnyExcept((byte)0) >= 0)
            throw new InvalidDataException("C707 requires one u32 with zero cipher padding");
        return BinaryPrimitives.ReadUInt32LittleEndian(body);
    }

    public static IReadOnlyList<Entry> Project(IReadOnlyList<SqliteCashShopStore.PurchaseLimitRow> rows,
        long character, Func<uint, PvfContentRecord?> itemSource, string day, string? week)
    {
        List<Entry> entries = new();
        foreach (var row in rows)
        {
            if (row.ScopeCharacter != 0 && row.ScopeCharacter != character)
                continue;
            PvfContentRecord? item = itemSource(row.Item);
            if (item is null)
                continue;
            CashPurchaseLimit? rule = Cn115NpcPurchase.DailyLimit(item, 1, day, week);
            if (rule is null || row.Window != rule.Window
                || row.ScopeCharacter != (rule.AccountWide ? 0 : character))
                continue;
            entries.Add(new Entry(rule.AccountWide ? (byte)1 : (byte)0, row.Item, row.Quantity));
        }
        return entries.OrderBy(row => row.Scope).ThenBy(row => row.Item).ToArray();
    }

    public static byte[] BuildSnapshot(IReadOnlyList<Entry> entries)
    {
        if (entries.Count > MaximumRows || entries.Any(row => row.Scope is not (0 or 1 or 3)
                || row.Item is 0 or uint.MaxValue)
            || entries.Select(row => (row.Scope, row.Item)).Distinct().Count() != entries.Count)
            throw new InvalidDataException("Invalid C707 snapshot rows");
        byte[] body = new byte[25 + 12 * entries.Count];
        body[0] = 1;
        int offset = 1;
        foreach (byte scope in new byte[] { 0, 1, 3 })
        {
            Entry[] rows = entries.Where(row => row.Scope == scope).OrderBy(row => row.Item).ToArray();
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(offset), checked((uint)rows.Length));
            offset += 4;
            foreach (Entry row in rows)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(offset), row.Item);
                BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(offset + 4), row.Purchased);
                offset += 12;
            }
            // [SERVER_POLICY] Extra quota is zero and pair lists are empty.
            // Their authoritative grant sources are absent in this server.
            offset += 4;
        }
        return body;
    }

    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (connection.Session.State != SessionState.CharacterSelected
            || connection.Session.AccountId is not long account
            || connection.Session.SelectedCharacterId is not long character)
            return;
        try
        {
            uint selector = ParseRequest(Cn115AvatarFamilyWire.OpenBody(connection, OpCode, frame.Span));
            DateTimeOffset now = IsolatedFixtureUtc?.Invoke(account,character) ?? DateTimeOffset.UtcNow;
            // [SERVER_POLICY] Every selector requests the complete authoritative
            // snapshot. Current NPC purchase transactions support one character
            // or account rule per item. Regional grants have no persisted source.
            var entries = Project(store.NpcPurchaseLimits(account, character), character,
                itemSource, purchaseDay(now), purchaseWeek?.Invoke(now));
            byte[] body = BuildSnapshot(entries);
            if (connection.Session.SelectedCharacterId != character || connection.Session.AccountId != account
                || connection.Session.State != SessionState.CharacterSelected)
                return;
            byte[] encrypted = Cn115PacketCipher.Transform(connection.Cn115KeyMaterial!, OpCode, body, true);
            await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, encrypted),
                "CN115 persisted NPC purchase-limit snapshot S707", ct).ConfigureAwait(false);
            log.Write(ProtocolLogLevel.Info, "PURCHASE-LIMIT", $"C707 selector={selector} owner={character} rows={entries.Count} bytes={body.Length} sha256={Convert.ToHexString(SHA256.HashData(body))}", connection.ConnectionId);
        }
        catch (Exception error) when (error is InvalidDataException or ArgumentException or InvalidOperationException or OverflowException or SqliteException)
        {
            log.Write(ProtocolLogLevel.Warn, "PURCHASE-LIMIT", $"C707 rejected: {error.Message}", connection.ConnectionId);
        }
    }
}
