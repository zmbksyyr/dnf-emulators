using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace FreshRoot;

// 附魔宝珠目录直接从 Script.pvf 解析：扫描全部 stackable/**/*.stk 筛选 `[enchant waste]` /
// `[auto enchant]` 宝珠，并按文件名 ID 回查附魔卡脚本（`[material expert job]`/`[string data]`/
// `[unable use rarity]`），同时读取 etc/randomtitleenchant.etc 的随机称号权重表；
// 经 PvfModuleCache 按指纹缓存，PVF 不可用且无缓存时回退旧嵌入快照。
public static partial class EnchantCatalog
{
    public const int CacheSchemaVersion = 1;

    private static readonly object PayloadGate = new();
    private static string _lastBuildReport = "";

    public static string BuildReport => string.IsNullOrEmpty(_lastBuildReport) ? "pvf unavailable" : _lastBuildReport;

    public static int Warmup()
    {
        var data = LoadData();
        return data.Beads.Count;
    }

    public static void ResetForTests()
    {
        _lastBuildReport = "";
        Data = new Lazy<Catalog>(LoadData, true);
    }

    private static Catalog LoadData()
    {
        lock (PayloadGate)
        {
            Catalog? cached = PvfModuleCache.LoadOrBuild<Catalog>("enchant-beads", CacheSchemaVersion, BuildFromPvf);
            if (cached != null) return cached;
            return LoadLegacy();
        }
    }

    private static Catalog LoadLegacy()
    {
        _lastBuildReport = "legacy-embedded";
        using var raw = typeof(EnchantCatalog).Assembly.GetManifestResourceStream("FreshRoot.enchant-beads.json.gz")
            ?? throw new InvalidDataException("enchant-beads.json.gz resource missing");
        using var gzip = new GZipStream(raw, CompressionMode.Decompress);
        return JsonSerializer.Deserialize<Catalog>(gzip)
            ?? throw new InvalidDataException("enchant-beads.json.gz is empty");
    }

    private sealed class EnchantCardSpec
    {
        public string[] Types { get; set; } = Array.Empty<string>();
        public int[]? Rarities { get; set; }
    }

    private sealed class ParsedBead
    {
        public long Id;
        public Bead Def = new();
    }

    private sealed class CardResult
    {
        public EnchantCardSpec? Spec;
    }

    private static readonly string[] RarityNames = { "common", "uncommon", "rare", "unique", "epic", "chronicle", "legendary", "mythology" };
    private static readonly string[] DefaultJobNames = { "swordman", "fighter", "gunner", "mage", "priest", "at gunner", "thief", "at fighter", "at mage", "demonic swordman", "creator mage", "at swordman", "knight", "demonic lancer", "at priest", "gun blader" };

    private static Catalog? BuildFromPvf()
    {
        if (!PvfResources.Available) { _lastBuildReport = "pvf unavailable"; return null; }
        string[] stackPaths = PvfResources.FindPaths("stackable/", ".stk");
        if (stackPaths.Length == 0) { _lastBuildReport = "no stackable scripts"; return null; }

        var idPaths = new Dictionary<long, List<string>>();
        for (int i = 0; i < stackPaths.Length; i++)
        {
            long? id = ItemIdFromFileName(stackPaths[i]);
            if (id is not long value) continue;
            if (!idPaths.TryGetValue(value, out var list)) idPaths[value] = list = new List<string>();
            list.Add(stackPaths[i]);
        }

        var cardCache = new ConcurrentDictionary<long, CardResult>();
        CardResult ResolveCardCached(long cardId) => cardCache.GetOrAdd(cardId, cid => new CardResult { Spec = ResolveCard(cid, idPaths) });

        var results = new ParsedBead?[stackPaths.Length];
        var stats = new ConcurrentDictionary<string, int>();
        void Stat(string key) => stats.AddOrUpdate(key, 1, (_, n) => n + 1);

        Parallel.For(0, stackPaths.Length, i =>
        {
            string path = stackPaths[i];
            if (!PvfResources.TryRead(path, out string text)) { Stat("read-failed"); return; }
            if (text.IndexOf("`[enchant waste]`", StringComparison.Ordinal) < 0 && text.IndexOf("`[auto enchant]`", StringComparison.Ordinal) < 0) return;
            long? idOrNull = ItemIdFromFileName(path);
            if (idOrNull is not long beadId) { Stat("bad-filename"); return; }
            try
            {
                var sections = ParseSections(text);
                string family = Section(sections, "stackable type").Trim();
                var def = new Bead
                {
                    Targets = SectionInts(sections, "target item id"),
                    Limited = SectionInts(sections, "bead limited usable item"),
                    Materials = SectionInts(sections, "need material"),
                    Jobs = SectionTokens(sections, "usable job").Select(x => x.Trim()).Where(x => x.Length > 0).ToArray(),
                };
                string minText = Section(sections, "minimum level").Trim();
                if (int.TryParse(minText, out int minLevel)) def.MinLevel = minLevel;
                string maxText = Section(sections, "maximum level").Trim();
                if (int.TryParse(maxText, out int maxLevel)) def.MaxLevel = maxLevel;

                if (family.StartsWith("`[auto enchant]`", StringComparison.Ordinal))
                {
                    var types = SectionTokens(sections, "string data").Select(NormalizeType).Where(x => x.Length > 0).ToArray();
                    def.Types = types.Length > 0 ? types : new[] { "title name" };
                    def.RandomTitle = SectionInt(sections, "random title enchant");
                    if (def.RandomTitle <= 0) { Stat("random-no-table"); return; }
                }
                else if (family.StartsWith("`[enchant waste]`", StringComparison.Ordinal))
                {
                    long cardId = SectionInt(sections, "monster card id");
                    if (cardId <= 0) cardId = SectionInt(sections, "enchant index");
                    if (cardId <= 0) { Stat("no-card-id"); return; }
                    var card = ResolveCardCached(cardId).Spec;
                    if (card == null) { Stat("card-unresolved"); return; }
                    def.Card = cardId;
                    def.Types = card.Types;
                    def.Rarities = card.Rarities;
                    if (def.Types.Length == 0) { Stat("no-types"); return; }
                }
                else { Stat("other-family"); return; }
                results[i] = new ParsedBead { Id = beadId, Def = def };
                Stat(family.StartsWith("`[auto", StringComparison.Ordinal) ? "auto-enchant" : "enchant-waste");
            }
            catch (Exception ex)
            {
                Stat("parse-error:" + ex.GetType().Name);
            }
        });

        var beads = new Dictionary<long, Bead>();
        int duplicateCount = 0;
        foreach (var result in results)
        {
            if (result == null) continue;
            if (beads.ContainsKey(result.Id)) { duplicateCount++; continue; }
            beads[result.Id] = result.Def;
        }

        var weights = new Dictionary<string, int[]>();
        var randomTitleJobs = new Dictionary<string, int>();
        if (PvfResources.TryRead("etc/randomtitleenchant.etc", out string tableText))
        {
            foreach (Match block in Regex.Matches(tableText, @"(?s)\[index\]\s*(.*?)\s*\[/index\]"))
            {
                string[] tokens = Regex.Matches(block.Groups[1].Value, "`[^`]*`|\\S+").Select(m => m.Value).ToArray();
                if (tokens.Length == 0 || !int.TryParse(tokens[0], out int tableId)) continue;
                var weightList = new List<int>();
                string? tableJob = null;
                int at = 1;
                bool ok = true;
                while (at < tokens.Length)
                {
                    if (at + 2 >= tokens.Length || !int.TryParse(tokens[at], out int option) || !int.TryParse(tokens[at + 1], out int count) || !int.TryParse(tokens[at + 2], out int weight) || option <= 0 || count < 0)
                    { ok = false; break; }
                    at += 3;
                    for (int e = 0; e < count; e++)
                    {
                        if (at + 2 >= tokens.Length) { ok = false; break; }
                        if (tableJob == null && tokens[at].StartsWith("`[", StringComparison.Ordinal) && tokens[at].EndsWith("]`", StringComparison.Ordinal))
                            tableJob = tokens[at].Substring(2, tokens[at].Length - 4).Trim().ToLowerInvariant();
                        at += 3;
                    }
                    if (!ok) break;
                    while (weightList.Count < option) weightList.Add(0);
                    weightList[option - 1] = weight;
                }
                if (ok && weightList.Count > 0)
                {
                    weights[tableId.ToString()] = weightList.ToArray();
                    if (tableJob != null)
                    {
                        int jobIndex = Array.IndexOf(DefaultJobNames, tableJob);
                        if (jobIndex >= 0) randomTitleJobs[tableId.ToString()] = jobIndex;
                    }
                }
            }
        }

        // 随机称号宝珠必须有对应权重表，否则服务端无法抽取（旧版/无效表号）。
        var missingRandom = beads.Where(kv => kv.Value.RandomTitle > 0 && !weights.ContainsKey(kv.Value.RandomTitle.ToString())).Select(kv => kv.Key).ToArray();
        foreach (long beadId in missingRandom) beads.Remove(beadId);

        _lastBuildReport = $"beads={beads.Count} weights={weights.Count} dupSkipped={duplicateCount}";
        if (beads.Count == 0) return null;
        return new Catalog { Beads = beads, Weights = weights, RandomTitleJobs = randomTitleJobs };
    }

    private static EnchantCardSpec? ResolveCard(long cardId, Dictionary<long, List<string>> idPaths)
    {
        if (!idPaths.TryGetValue(cardId, out var candidates)) return null;
        foreach (string path in candidates.OrderByDescending(p => p.Contains("/cash/") ? 1 : 0).ThenBy(p => p.Length))
        {
            if (!PvfResources.TryRead(path, out string text)) continue;
            var sections = ParseSections(text);
            string family = Section(sections, "stackable type");
            if (family.IndexOf("`[material expert job]`", StringComparison.Ordinal) < 0) continue;
            var rawTokens = SectionTokens(sections, "string data");
            if (rawTokens.Count == 0) continue;
            var types = new List<string>();
            if (rawTokens.Count == 1)
            {
                string only = NormalizeType(rawTokens[0]);
                if (only.Contains("[")) types.Add(only);
            }
            else
            {
                for (int i = 1; i < rawTokens.Count; i++)
                {
                    string t = NormalizeType(rawTokens[i]);
                    if (t.Length > 0) types.Add(t);
                }
            }
            if (types.Count == 0) continue;
            int[]? rarities = null;
            var deniedTokens = SectionTokens(sections, "unable use rarity");
            if (deniedTokens.Count > 0)
            {
                var denied = new HashSet<int>();
                foreach (string tok in deniedTokens)
                {
                    string key = tok.Trim().Trim('`').Trim().ToLowerInvariant();
                    if (key == "normal") key = "common";
                    int index = Array.IndexOf(RarityNames, key);
                    if (index >= 0) denied.Add(index);
                }
                if (denied.Count > 0)
                {
                    var allowed = new List<int>();
                    for (int r = 0; r < RarityNames.Length; r++) if (!denied.Contains(r)) allowed.Add(r);
                    if (allowed.Count > 0) rarities = allowed.ToArray();
                }
            }
            return new EnchantCardSpec { Types = types.Distinct().ToArray(), Rarities = rarities };
        }
        return null;
    }

    private static long? ItemIdFromFileName(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        var m = Regex.Match(name, @"(?:^|_)(\d{5,10})$");
        return m.Success && long.TryParse(m.Groups[1].Value, out long id) && id > 0 ? id : null;
    }

    private static string NormalizeType(string token)
    {
        string t = token.Trim().Trim('`').Trim();
        if (t.StartsWith("[") && t.EndsWith("]")) t = t.Substring(1, t.Length - 2);
        return t.Trim().ToLowerInvariant();
    }

    private static Dictionary<string, string> ParseSections(string text)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? tag = null;
        var sb = new StringBuilder();
        void Flush()
        {
            if (tag == null) return;
            string value = sb.ToString();
            if (!result.ContainsKey(tag)) result[tag] = value;
            else result[tag] = result[tag] + "\n" + value;
            sb.Clear();
        }
        foreach (string raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length >= 2 && line[0] == '[' && line[^1] == ']')
            {
                Flush();
                tag = line[1] == '/' ? null : line.Substring(1, line.Length - 2);
                continue;
            }
            if (tag != null) sb.AppendLine(raw);
        }
        Flush();
        return result;
    }

    private static string Section(Dictionary<string, string> sections, string tag) =>
        sections.TryGetValue(tag, out var v) ? v : "";

    private static List<string> SectionTokens(Dictionary<string, string> sections, string tag)
    {
        string raw = Section(sections, tag);
        var tokens = new List<string>();
        foreach (Match m in Regex.Matches(raw, "`([^`]*)`")) tokens.Add(m.Groups[1].Value.Trim());
        return tokens;
    }

    private static long[] SectionInts(Dictionary<string, string> sections, string tag)
    {
        string raw = Section(sections, tag);
        var list = new List<long>();
        foreach (Match m in Regex.Matches(raw, @"-?\d+"))
            if (long.TryParse(m.Value, out long v)) list.Add(v);
        return list.ToArray();
    }

    private static int SectionInt(Dictionary<string, string> sections, string tag)
    {
        var ints = SectionInts(sections, tag);
        return ints.Length > 0 && ints[0] is > int.MinValue and <= int.MaxValue ? (int)ints[0] : 0;
    }
}
