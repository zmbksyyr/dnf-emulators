using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace FreshRoot;

// 账号金库（10002）存取策略直接从 Script.pvf 解析：
// 扫描 list/equipment.lst 与 list/stackable.lst 全部脚本的 [attach type]（如 [trade]/[account]/
// [sealing]/[free]/[trade limit]），经 PvfModuleCache 按指纹缓存；PVF 不可用且无缓存时回退旧嵌入快照。
public static partial class AccountCargoPolicy
{
    public const int CacheSchemaVersion = 1;

    private static readonly object PayloadGate = new();
    private static Lazy<Dictionary<long, string>> Attach = new(LoadAttach, true);
    private static Dictionary<long, string>? _attach;
    private static string _lastBuildReport = "";

    public static string BuildReport => string.IsNullOrEmpty(_lastBuildReport) ? "pvf unavailable" : _lastBuildReport;

    public static int Warmup()
    {
        var data = LoadAttach();
        return data.Count;
    }

    public static void ResetForTests()
    {
        lock (PayloadGate) _attach = null;
        _lastBuildReport = "";
        Attach = new Lazy<Dictionary<long, string>>(LoadAttach, true);
    }

    private static Dictionary<long, string> LoadAttach()
    {
        lock (PayloadGate)
        {
            if (_attach != null) return _attach;
            Dictionary<long, string>? cached = PvfModuleCache.LoadOrBuild<Dictionary<long, string>>(
                "account-cargo-policy", CacheSchemaVersion, BuildFromPvf);
            _attach = cached ?? LoadLegacy();
            return _attach;
        }
    }

    private static Dictionary<long, string> LoadLegacy()
    {
        _lastBuildReport = "legacy-embedded";
        using var raw = typeof(AccountCargoPolicy).Assembly.GetManifestResourceStream("FreshRoot.account-cargo-policy.json.gz")
            ?? throw new InvalidDataException("account-cargo-policy.json.gz resource missing");
        using var gzip = new GZipStream(raw, CompressionMode.Decompress);
        var rows=JsonSerializer.Deserialize<Dictionary<long, string>>(gzip)
            ?? throw new InvalidDataException("account-cargo-policy.json.gz is empty");
        // These V34 packages have [trade limit] 1 with [account] and no
        // [attach type]. The embedded snapshot predates that parser rule.
        foreach(long id in new long[]{490710470,490710473,490710858})
            if(rows.TryGetValue(id,out var old) && string.IsNullOrEmpty(old))rows[id]="[account]";
        return rows;
    }

    private static Dictionary<long, string>? BuildFromPvf()
    {
        if (!PvfResources.Available) { _lastBuildReport = "pvf unavailable"; return null; }
        var itemPaths = new Dictionary<long, string>();
        if (PvfResources.TryGetList("list/equipment.lst", out var equipment))
            foreach (var kv in equipment) itemPaths[kv.Key] = kv.Value;
        if (PvfResources.TryGetList("list/stackable.lst", out var stackable))
            foreach (var kv in stackable) itemPaths[kv.Key] = kv.Value;
        if (itemPaths.Count == 0) { _lastBuildReport = "item lists missing"; return null; }

        var entries = itemPaths.ToArray();
        var result = new ConcurrentDictionary<long, string>();
        int failed = 0;
        Parallel.For(0, entries.Length, i =>
        {
            var kv = entries[i];
            if (!PvfResources.TryRead(kv.Value, out string text))
            {
                Interlocked.Increment(ref failed);
                return;
            }
            result[kv.Key] = ParseAttach(text);
        });

        _lastBuildReport = $"items={result.Count} failed={failed}";
        if (result.Count == 0) return null;
        return new Dictionary<long, string>(result);
    }

    private static string ParseAttach(string text)
    {
        static string NextLine(string body, int tagStart)
        {
            int lineEnd = body.IndexOf('\n', tagStart);
            if (lineEnd < 0) return "";
            int valueStart = lineEnd + 1;
            int valueEnd = body.IndexOf('\n', valueStart);
            return (valueEnd < 0 ? body.Substring(valueStart) : body.Substring(valueStart, valueEnd - valueStart)).Trim();
        }
        static string Normalize(string raw)
        {
            string v = raw.Trim().Trim('`').Trim();
            if (v.StartsWith("[", StringComparison.Ordinal) && !v.EndsWith("]", StringComparison.Ordinal) && !v.Contains(']')) v += "]";
            return v;
        }

        // 同一脚本可能有多段 [attach type]，后出现的覆盖前者。
        int idx = text.LastIndexOf("\n[attach type]", StringComparison.Ordinal);
        int tag = idx >= 0 ? idx + 1 : (text.StartsWith("[attach type]", StringComparison.Ordinal) ? 0 : -1);
        if (tag >= 0)
        {
            string value = Normalize(NextLine(text, tag));
            if (value.Length > 0) return value;
        }

        // 新版脚本用 [trade limit] 1 `[account]` 表示账号绑定，旧快照按 [account] 入策略。
        int limitIdx = text.LastIndexOf("\n[trade limit]", StringComparison.Ordinal);
        int limitTag = limitIdx >= 0 ? limitIdx + 1 : (text.StartsWith("[trade limit]", StringComparison.Ordinal) ? 0 : -1);
        if (limitTag >= 0)
        {
            string line = NextLine(text, limitTag);
            int tick = line.IndexOf('`');
            if (tick >= 0)
            {
                int close = line.IndexOf('`', tick + 1);
                if (close > tick + 1) return Normalize(line.Substring(tick + 1, close - tick - 1));
            }
            if (line.Length > 0 && !char.IsDigit(line[0])) return Normalize(line);
        }
        return "";
    }
}
