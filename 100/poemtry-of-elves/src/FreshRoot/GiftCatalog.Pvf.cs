using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace FreshRoot;

// 礼包目录直接从 Script.pvf 解析：扫描 list/stackable.lst 与 stackable 脚本，
// 保留 [stackable type] 为 [booster]/[booster selection]/[booster random]/
// [cera package]/[usable cera package] 的礼盒原文，经 PvfModuleCache 按指纹缓存；
// PVF 不可用且无缓存时回退旧嵌入快照。
public static partial class GiftCatalog
{
    public const int CacheSchemaVersion = 1;

    private static readonly object PayloadGate = new();
    private static readonly string[] GiftFamilies =
    {
        "`[booster]`", "`[booster selection]`", "`[booster random]`",
        "`[cera package]`", "`[usable cera package]`"
    };

    private static Lazy<Dictionary<long, string>> Definitions = new(LoadDefinitions, true);
    private static Dictionary<long, string>? _definitions;
    private static string _lastBuildReport = "";

    public static string BuildReport => string.IsNullOrEmpty(_lastBuildReport) ? "pvf unavailable" : _lastBuildReport;

    public static int Warmup()
    {
        var data = LoadDefinitions();
        return data.Count;
    }

    public static void ResetForTests()
    {
        lock (PayloadGate) _definitions = null;
        _lastBuildReport = "";
        Definitions = new Lazy<Dictionary<long, string>>(LoadDefinitions, true);
    }

    private static Dictionary<long, string> LoadDefinitions()
    {
        lock (PayloadGate)
        {
            if (_definitions != null) return _definitions;
            Dictionary<long, string>? cached = PvfModuleCache.LoadOrBuild<Dictionary<long, string>>(
                "gift-resources", CacheSchemaVersion, BuildFromPvf);
            _definitions = cached ?? LoadLegacy();
            return _definitions;
        }
    }

    private static Dictionary<long, string> LoadLegacy()
    {
        _lastBuildReport = "legacy-embedded";
        using var raw = typeof(GiftCatalog).Assembly.GetManifestResourceStream("FreshRoot.gift-resources.json.gz")
            ?? throw new InvalidDataException("gift-resources.json.gz resource missing");
        using var gzip = new GZipStream(raw, CompressionMode.Decompress);
        return JsonSerializer.Deserialize<Dictionary<long, string>>(gzip)
            ?? throw new InvalidDataException("gift-resources.json.gz is empty");
    }

    private static Dictionary<long, string>? BuildFromPvf()
    {
        if (!PvfResources.Available) { _lastBuildReport = "pvf unavailable"; return null; }
        if (!PvfResources.TryGetList("list/stackable.lst", out var stackable) || stackable.Count == 0)
        {
            _lastBuildReport = "list/stackable.lst missing";
            return null;
        }

        var entries = stackable.ToArray();
        var result = new ConcurrentDictionary<long, string>();
        int failed = 0;
        Parallel.For(0, entries.Length, i =>
        {
            var kv = entries[i];
            if (!PvfResources.TryRead(kv.Value, out string text))
            {
                System.Threading.Interlocked.Increment(ref failed);
                return;
            }
            int idx = text.StartsWith("[stackable type]", StringComparison.Ordinal)
                ? 0
                : text.IndexOf("\n[stackable type]", StringComparison.Ordinal);
            if (idx < 0) return;
            int tag = idx == 0 ? 0 : idx + 1;
            int lineEnd = text.IndexOf('\n', tag);
            if (lineEnd < 0) return;
            int valueStart = lineEnd + 1;
            int valueEnd = text.IndexOf('\n', valueStart);
            string value = (valueEnd < 0 ? text.Substring(valueStart) : text.Substring(valueStart, valueEnd - valueStart)).Trim();
            if (!GiftFamilies.Any(f => value.StartsWith(f, StringComparison.Ordinal))) return;
            result[kv.Key] = text;
        });

        _lastBuildReport = $"gifts={result.Count} failed={failed}";
        if (result.Count == 0) return null;
        return new Dictionary<long, string>(result);
    }
}
