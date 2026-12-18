using System;
using System.Collections.Generic;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;

namespace FreshRoot;

public static partial class QuestRewards
{
    public sealed record QuestEntry(int Lv, uint Exp, long Diff, int Epic, int Ign, long Gold, long[][] Fix, long[][] Sel);
    private sealed record Payload(long[] ExpTable, int[] GoldTable, Dictionary<string, QuestEntry> Quests, Dictionary<string, int>? ItemCats = null);

    public const int CacheSchemaVersion = 1;
    private static Lazy<Payload> Data = new(Load, true);
    public static int Warmup() => Data.Value.Quests.Count;
    public static int ItemCategoryCount => ItemCatMap.Value.Count;
    public static void ResetForTests() => Data = new Lazy<Payload>(Load, true);
    private static Payload Load()
    {
        var cached = PvfModuleCache.LoadOrBuild<Payload>("quest-rewards", CacheSchemaVersion, BuildFromPvf);
        if (cached != null) return cached;
        var asm = typeof(QuestRewards).Assembly;
        using var raw = asm.GetManifestResourceStream("FreshRoot.quest-rewards.json.gz")!;
        using var gz = new GZipStream(raw, CompressionMode.Decompress);
        return JsonSerializer.Deserialize<Payload>(gz)!;
    }

    private static readonly Lazy<Dictionary<long, int>> ItemCatMap = new(() =>
    {
        var dict = new Dictionary<long, int>();
        var src = Data.Value.ItemCats;
        if (src != null)
        {
            foreach (var kv in src)
                if (long.TryParse(kv.Key, out long id))
                    dict[id] = kv.Value;
        }
        return dict;
    });

    public static bool IsEquipment(long itemId) =>
        ItemCatMap.Value.TryGetValue(itemId, out int cat) && cat == 1;

    public static (int Start, int End)? CategoryRange(long itemId)
    {
        if (!ItemCatMap.Value.TryGetValue(itemId, out int cat)) return null;
        return cat switch
        {
            1 => (9, 64),
            2 => (65, 120),
            3 => (121, 176),
            4 => (177, 232),
            5 => (233, 288),
            6 => (289, 344),
            _ => null
        };
    }

    public static (uint Exp, uint Gold, List<(long Item, long Count)> Items) Resolve(CharRow? row, uint questId, ushort selection)
    {
        var items = new List<(long, long)>();
        if (row == null || !Data.Value.Quests.TryGetValue(questId.ToString(), out var q))
            return (0u, 0u, items);

        int playerLv = Math.Clamp(row.Level, 1, 100);
        uint exp = 0u;
        if (playerLv < 100 && q.Exp > 0)
        {
            if (q.Ign != 0 && playerLv - 1 < Data.Value.ExpTable.Length)
            {
                long baseExp = Data.Value.ExpTable[playerLv - 1];
                exp = (uint)Math.Max(0L, baseExp * (1000L + q.Diff) / 1000L);
            }
            else
            {
                exp = q.Exp;
            }
            if (q.Epic != 0 && exp > 0)
            {
                ulong mult = q.Lv <= 10 ? 6uL : 4uL;
                exp = (uint)Math.Min(uint.MaxValue, (ulong)exp * mult);
            }
        }

        uint gold = 0u;
        if (q.Gold > 0 && q.Gold <= 2000000)
        {
            gold = (uint)q.Gold;
        }
        else if (q.Gold == 0)
        {
            int idx = q.Ign != 0 ? playerLv : q.Lv;
            if (idx >= 0 && idx < Data.Value.GoldTable.Length)
                gold = (uint)Math.Max(0, Data.Value.GoldTable[idx]);
        }

        int job = row.Job;
        int branch = CharStore.GetGrowType(row) & 15;
        bool Matches(long[] r) => r.Length >= 4
            && (r[2] < 0 || r[2] == job)
            && (r[3] < 0 || r[3] == branch);

        if (q.Fix != null)
        {
            foreach (var r in q.Fix)
            {
                if (Matches(r) && r[0] > 0 && r[1] > 0)
                    items.Add((r[0], r[1]));
            }
        }

        if (q.Sel != null && q.Sel.Length > 0)
        {
            var candidates = q.Sel.Where(Matches).ToArray();
            if (candidates.Length > 0)
            {
                int pick = selection < candidates.Length ? selection : 0;
                var chosen = candidates[pick];
                if (chosen[0] > 0 && chosen[1] > 0)
                    items.Add((chosen[0], chosen[1]));
            }
        }

        return (exp, gold, items);
    }
}
