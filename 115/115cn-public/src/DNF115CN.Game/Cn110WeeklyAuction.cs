using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class Cn110WeeklyAuction
{
    private readonly record struct Weighted(int Value, int Weight);
    private readonly int raid;
    private readonly Weighted[] groups;
    private readonly Dictionary<int, Weighted[]> items = new();
    private readonly Dictionary<int, Weighted[]> counts = new();

    public static string PathFor(int raid) => raid switch
    {
        8 => "contents/2022/bakalraid/etc/bakalweeklybidding.etc",
        11 => "contents/2024/asrahanraid/etc/asrahanweeklybidding.etc",
        _ => throw new ArgumentOutOfRangeException(nameof(raid))
    };

    private static bool ResourceError(Exception ex) => ex is InvalidDataException or IOException or
        KeyNotFoundException or InvalidOperationException or ArgumentException or FormatException or OverflowException;

    public static Cn110WeeklyAuction? TryLoad(int raid, Func<string, bool> contains,
        Func<string, IReadOnlyList<PvfToken>> read)
    {
        try
        {
            string path = PathFor(raid);
            return contains(path) ? new Cn110WeeklyAuction(raid, read(path)) : null;
        }
        catch (Exception ex) when (ResourceError(ex))
        {
            System.Diagnostics.Trace.TraceWarning($"Weekly auction disabled for raid {raid}: {ex.Message}");
            return null;
        }
    }

    internal static DNF115CN.Persistence.MailAttachment? TryResolve(uint item, Cn115ContentRewards rewards, Random random)
    {
        try
        {
            var drawn = rewards.ResolveSelections([new PvfContentRewardRecipe.Selection(item, 1, null)], "bidding_item", random);
            if (drawn.Length == 1 && drawn[0].Item.Item == item) return drawn[0].Item;
            System.Diagnostics.Trace.TraceWarning($"Weekly auction item {item} did not resolve to one matching lot.");
        }
        catch (Exception ex) when (ResourceError(ex))
        {
            System.Diagnostics.Trace.TraceWarning($"Skipping weekly auction item {item}: {ex.Message}");
        }
        return null;
    }

    public Cn110WeeklyAuction(int raid, IReadOnlyList<PvfToken> tokens)
    {
        _ = PathFor(raid);
        this.raid = raid;
        groups = Pool(PvfSpecialFields.Integers(tokens, "weekly bidding rate"), 2);
        foreach (var group in PvfSpecialFields.Blocks(One("weekly bidding item"), "group"))
        {
            var values = PvfSpecialFields.Integers(group, "item");
            if (group.Count == 0 || !group[0].IsInteger ||
                !items.TryAdd(group[0].Bits, Pool(values, 7)))
                throw new InvalidDataException("Invalid weekly auction group");
        }
        foreach (var difficulty in PvfSpecialFields.Blocks(One("weekly bidding reward count"), "hard"))
        {
            if (difficulty.Count == 0 || !difficulty[0].IsInteger || difficulty[0].Bits is not (0 or 1))
                throw new InvalidDataException("Invalid weekly auction difficulty");
            var pool = Pool(PvfSpecialFields.Integers(difficulty, "rate list"), 2);
            if (pool.Any(r => r.Value is not (0 or 1)) || !counts.TryAdd(difficulty[0].Bits, pool))
                throw new InvalidDataException("Unsupported weekly auction count");
        }
        if (counts.Count != 2 || !items.Keys.ToHashSet().SetEquals(groups.Select(g => g.Value)) ||
            items.Values.Any(pool => pool.Any(item => item.Value <= 1)))
            throw new InvalidDataException("Incomplete weekly auction table");

        IReadOnlyList<PvfToken> One(string name) => PvfSpecialFields.Blocks(tokens, name).Single();
    }

    private static Weighted[] Pool(int[] values, int width)
    {
        if (values.Length == 0 || values.Length % width != 0)
            throw new InvalidDataException("Incomplete weekly auction pool");
        var rows = values.Chunk(width).ToArray();
        if (rows.Any(r => r[0] < 0 || r[1] < 0 || r.Skip(2).Any(n => n != 0)) ||
            rows.Select(r => r[0]).Distinct().Count() != rows.Length || !rows.Any(r => r[1] > 0))
            throw new InvalidDataException("Unsupported weekly auction row");
        return rows.Select(r => new Weighted(r[0], r[1])).ToArray();
    }

    private static int Pick(Weighted[] values, Random random)
    {
        long roll = random.NextInt64(values.Sum(v => (long)v.Weight));
        return values.First(v => (roll -= v.Weight) < 0).Value;
    }

    public uint Candidate(string period)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(period);
        byte[] key = SHA256.HashData(Encoding.UTF8.GetBytes($"dnf115-weekly-auction/{raid}/{period}"));
        var random = new Random(BinaryPrimitives.ReadInt32LittleEndian(key));
        return checked((uint)Pick(items[Pick(groups, random)], random));
    }

    public int LotCount(string difficulty, Random random) =>
        Pick(counts[difficulty switch { "normal" => 0, "hard" => 1, _ => throw new InvalidDataException("Unknown weekly auction difficulty") }], random);
}
