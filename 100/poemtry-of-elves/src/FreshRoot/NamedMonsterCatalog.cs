using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace FreshRoot;

// 命名怪物集合（PVF list/monster.lst 中 .mob 脚本带 [is named monster] 1）。
public static class NamedMonsterCatalog
{
    public const int CacheSchemaVersion = 1;
    private static readonly object Gate = new();
    private static Lazy<uint[]> _ids = new(Load, true);
    private static uint[]? _current;
    private static string _lastBuildReport = "";

    public static string BuildReport => string.IsNullOrEmpty(_lastBuildReport) ? "pvf unavailable" : _lastBuildReport;
    public static uint[] Ids => _ids.Value;
    public static IReadOnlySet<uint> Set => Ids.ToHashSet();

    public static int Warmup() { var ids = Load(); return ids.Length; }
    public static void ResetForTests()
    {
        lock (Gate) _current = null;
        _lastBuildReport = "";
        _ids = new Lazy<uint[]>(Load, true);
    }

    private static uint[] Load()
    {
        lock (Gate)
        {
            if (_current != null) return _current;
            uint[]? cached = PvfModuleCache.LoadOrBuild<uint[]>("named-monsters", CacheSchemaVersion, BuildFromPvf);
            _current = cached ?? LoadLegacy();
            return _current;
        }
    }

    private static uint[] LoadLegacy()
    {
        _lastBuildReport = "legacy-embedded";
        using var input = typeof(NamedMonsterCatalog).Assembly.GetManifestResourceStream("FreshRoot.named-monsters.json")
            ?? throw new InvalidDataException("named-monsters.json missing");
        return JsonSerializer.Deserialize<uint[]>(input) ?? Array.Empty<uint>();
    }

    private static uint[]? BuildFromPvf()
    {
        if (!PvfResources.Available) { _lastBuildReport = "pvf unavailable"; return null; }
        if (!PvfResources.TryGetList("list/monster.lst", out var monsters) || monsters.Count == 0)
        {
            _lastBuildReport = "list/monster.lst missing";
            return null;
        }
        var entries = monsters.Where(kv => kv.Value.EndsWith(".mob", StringComparison.OrdinalIgnoreCase)).ToArray();
        var found = new ConcurrentBag<uint>();
        int failed = 0;
        Parallel.For(0, entries.Length, i =>
        {
            var kv = entries[i];
            if (!PvfResources.TryRead(kv.Value, out string text)) { System.Threading.Interlocked.Increment(ref failed); return; }
            int named = PvfParse.Int(text, "is named monster", 0);
            if (named == 1) found.Add(kv.Key);
        });
        var result = found.OrderBy(v => v).ToArray();
        _lastBuildReport = $"named={result.Length} scanned={entries.Length} failed={failed}";
        return result.Length > 0 ? result : null;
    }
}
