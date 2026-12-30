using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Fixed-client selector1 C186/C188, backed by the existing gold_consignment table.
/// Read only: this service cannot publish, cancel, buy, debit or deliver an order.
/// </summary>
public sealed class Cn115NativeGoldReadService
{
    private readonly Cn115AuctionStore store;
    private readonly TimeProvider clock;
    private const string Columns = "order_id,seller_account,seller_character,gold,price,created_at,expires_at,status";

    // Pinned Script.pvf 2A13C00B...: list/stackable.lst and chn_Trade_Gold/gold_*m.stk.
    // Item 1 is a resurrection coin. Never substitute it for money.
    private static readonly IReadOnlyDictionary<uint, long> PackGold = new Dictionary<uint, long>
    {
        [2681725] = 1_000_000, [2681726] = 2_000_000, [2681727] = 3_000_000,
        [2681728] = 4_000_000, [2681729] = 5_000_000, [2681730] = 6_000_000,
        [2681731] = 7_000_000, [2681732] = 8_000_000, [2681733] = 9_000_000,
        [2681734] = 10_000_000, [2681735] = 20_000_000, [2681736] = 30_000_000,
        [2683069] = 40_000_000, [2683070] = 50_000_000, [2683071] = 100_000_000,
        [2683072] = 150_000_000, [2683073] = 200_000_000
    };
    private static readonly IReadOnlyDictionary<long, uint> GoldPack =
        PackGold.ToDictionary(pair => pair.Value, pair => pair.Key);

    /// <summary>One pinned PVF denomination map shared by native read and trade adapters.</summary>
    public static bool TryGetGoldAmount(uint packageItemId, out long gold) => PackGold.TryGetValue(packageItemId, out gold);
    public static bool TryGetPackageId(long gold, out uint packageItemId) => GoldPack.TryGetValue(gold, out packageItemId);

    public Cn115NativeGoldReadService(Cn115AuctionStore store, TimeProvider? clock = null)
    {
        this.store = store ?? throw new ArgumentNullException(nameof(store));
        this.clock = clock ?? TimeProvider.System;
    }

    public static byte[] Failure() => new byte[] { 0, 1, 0, 1 };

    /// <summary>
    /// True means selector1 was handled (including rejection). False leaves another
    /// view/opcode to its owner. Responses include the dispatcher success envelope.
    /// </summary>
    public bool TryHandle(ushort opcode, ReadOnlySpan<byte> body, long account, long character,
        out byte[] response, out string outcome)
    {
        response = Failure();
        outcome = "not a native gold command";
        if (opcode < 182 || opcode > 189 || body.IsEmpty || body[0] != 1) return false;
        outcome = "native gold trading contract unavailable";
        if (account <= 0 || character <= 0) { outcome = "native gold requires selected account and character"; return true; }
        try
        {
            long now = clock.GetUtcNow().ToUnixTimeSeconds();
            if (opcode == 186)
            {
                if (!TryParseSearch(body, out int offset, out ushort tag, out long[] amounts, out outcome)) return true;
                (int total, List<Cn115GoldOrder> orders) = Search(amounts, offset, now);
                List<byte[]> rows = orders.Select(BuildCommonRow).ToList();
                byte[] payload = AuctionSearchRowCn115.BuildPayload(1, total, rows);
                response = new byte[1 + payload.Length];
                response[0] = 1;
                payload.CopyTo(response, 1);
                outcome = $"gold query total={total} rows={rows.Count} offset={offset} uiTag={tag}";
            }
            else if (opcode == 188)
            {
                // C188 uses cipher slot 6 (MISTY1-DFO, block8). Exact plaintext is
                // accepted for contract tests; padding never adds an aligned block.
                if (!ExactOrZeroPadding(body, 1, 8)) { outcome = "invalid gold C188 padding"; return true; }
                List<Cn115GoldOrder> orders = Mine(account, character, now);
                if (orders.Count > byte.MaxValue) { outcome = "gold own-list exceeds client u8 count"; return true; }
                response = new byte[4 + orders.Count * 262];
                response[0] = 1;
                response[1] = 1;
                // Explicit local policy: the unproven C188 header byte and own-row
                // fields not copied to common258 are zero. Not claimed client defaults.
                response[2] = 0;
                response[3] = (byte)orders.Count;
                for (int i = 0; i < orders.Count; i++)
                    BuildOwnRow(orders[i]).CopyTo(response, 4 + i * 262);
                outcome = $"gold own-list rows={orders.Count} account={account} character={character}";
            }
        }
        catch (Exception ex) when (ex is SqliteException or InvalidDataException or ArgumentException or OverflowException)
        {
            response = Failure();
            outcome = $"gold read rejected {ex.GetType().Name}: {ex.Message}";
        }
        return true;
    }

    /// <summary>Actual database read and row projection; no availability flag is written.</summary>
    public bool Probe(out string outcome)
    {
        try
        {
            (int total, List<Cn115GoldOrder> orders) = Search(PackGold.Values.ToArray(), 0,
                clock.GetUtcNow().ToUnixTimeSeconds());
            foreach (Cn115GoldOrder order in orders) _ = BuildCommonRow(order);
            outcome = $"native gold read ready total={total} sampled={orders.Count}";
            return true;
        }
        catch (Exception ex) when (ex is SqliteException or InvalidDataException or ArgumentException or OverflowException)
        {
            outcome = $"native gold read unavailable {ex.GetType().Name}: {ex.Message}";
            return false;
        }
    }

    private static bool TryParseSearch(ReadOnlySpan<byte> body, out int offset, out ushort tag,
        out long[] amounts, out string error)
    {
        offset = 0; tag = 0; amounts = Array.Empty<long>(); error = "invalid gold C186 geometry";
        if (body.Length < 10 || body[0] != 1 || body[7] > 20) return false;
        int length = 10 + body[7] * 4;
        if (!ExactOrZeroPadding(body, length, 16)) return false;
        uint rawOffset = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1, 4));
        if (rawOffset > int.MaxValue || body[5] != 0 || body[6] != 31)
        { error = "unsupported gold C186 filter or offset"; return false; }
        offset = (int)rawOffset;
        tag = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(8, 2));
        // The tag is an opaque UI selection, not an asserted sort order. Stable
        // local ordering is price, order_id; actual requested pack IDs select amounts.
        HashSet<long> selected = new();
        for (int i = 0; i < body[7]; i++)
        {
            uint id = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(10 + i * 4, 4));
            if (!PackGold.TryGetValue(id, out long gold)) { error = "unsupported gold package item ID"; return false; }
            selected.Add(gold);
        }
        // Explicit compatibility policy: only exact, representable PVF denominations
        // appear publicly. Arbitrary legacy amounts are not re-labelled as a pack.
        amounts = selected.Count == 0 ? PackGold.Values.ToArray() : selected.OrderBy(g => g).ToArray();
        error = string.Empty;
        return true;
    }

    private static bool ExactOrZeroPadding(ReadOnlySpan<byte> body, int length, int block) =>
        body.Length == length || (body.Length > length && body.Length % block == 0
            && body.Length - length < block && body[length..].IndexOfAnyExcept((byte)0) < 0);

    private (int Total, List<Cn115GoldOrder> Rows) Search(long[] amounts, int offset, long now)
    {
        using SqliteConnection connection = store.Open();
        using SqliteTransaction transaction = connection.BeginTransaction(deferred: true);
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$now", now);
        for (int i = 0; i < amounts.Length; i++) command.Parameters.AddWithValue("$g" + i, amounts[i]);
        string filter = "status=0 AND expires_at>$now AND gold IN (" +
            string.Join(",", amounts.Select((_, i) => "$g" + i)) + ")";
        command.CommandText = "SELECT COUNT(*) FROM gold_consignment WHERE " + filter;
        long total = Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        if (total > int.MaxValue) throw new InvalidDataException("Gold total exceeds client i32");
        command.Parameters.AddWithValue("$offset", offset);
        command.CommandText = $"SELECT {Columns} FROM gold_consignment WHERE {filter} ORDER BY price,order_id LIMIT 60 OFFSET $offset";
        List<Cn115GoldOrder> orders = new();
        using (SqliteDataReader reader = command.ExecuteReader())
            while (reader.Read()) orders.Add(ReadOrder(reader));
        transaction.Commit();
        return ((int)total, orders);
    }

    private List<Cn115GoldOrder> Mine(long account, long character, long now)
    {
        using SqliteConnection connection = store.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM gold_consignment WHERE status=0 AND expires_at>$now AND seller_account=$a AND seller_character=$c ORDER BY order_id DESC LIMIT 256";
        command.Parameters.AddWithValue("$now", now);
        command.Parameters.AddWithValue("$a", account);
        command.Parameters.AddWithValue("$c", character);
        List<Cn115GoldOrder> orders = new();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read()) orders.Add(ReadOrder(reader));
        return orders;
    }

    private static Cn115GoldOrder ReadOrder(SqliteDataReader reader) => new(
        reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3),
        reader.GetInt64(4), reader.GetInt64(5), reader.GetInt64(6), reader.GetInt32(7));

    private static byte[] BuildCommonRow(Cn115GoldOrder order)
    {
        if (order.OrderId <= 0 || order.Price <= 0 || order.Price > int.MaxValue
            || !GoldPack.TryGetValue(order.Gold, out uint itemId))
            throw new InvalidDataException("Gold order cannot be represented by an exact PVF package");
        byte[] state = new byte[212];
        BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(2), itemId);
        BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(6), 1);
        // Local policy: no bid, region0/member0, no option pairs or metadata tail.
        var metadata = new AuctionSearchRowCn115.Metadata(0, 0, new byte[30], 0, new byte[16]);
        return AuctionSearchRowCn115.BuildRow((ulong)order.OrderId, itemId, 1,
            -1, (int)order.Price, state, metadata);
    }

    private static byte[] BuildOwnRow(Cn115GoldOrder order)
    {
        byte[] common = BuildCommonRow(order);
        byte[] own = new byte[262];
        // Exact consumer 14289e73d..14289e8a1 projects own262 to common258.
        common.AsSpan(0, 8).CopyTo(own.AsSpan(0));
        common.AsSpan(9, 4).CopyTo(own.AsSpan(8));
        common.AsSpan(13, 4).CopyTo(own.AsSpan(12));
        own[29] = common[21];
        common.AsSpan(22, 186).CopyTo(own.AsSpan(30));
        common.AsSpan(208, 30).CopyTo(own.AsSpan(216));
        return own;
    }
}
