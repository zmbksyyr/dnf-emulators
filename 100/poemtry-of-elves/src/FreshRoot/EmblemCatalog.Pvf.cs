using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace FreshRoot;

// 徽章目录直接从 Script.pvf 解析：stackable/emblem 脚本（品级/颜色掩码/堆叠上限）、
// 装备脚本（时装初始插槽）、etc/emblemcompound_chn.etc、etc/brightemblem_chn.etc、
// etc/avatardisjointinfo_chn.etc 与 boosters 池节点，经 PvfModuleCache 按指纹缓存。
public sealed partial class EmblemCatalog
{
    public const int CacheSchemaVersion = 1;

    public sealed record CachePayload(
        Dictionary<long, EmblemDef> Emblems,
        Dictionary<long, AvatarDef> Avatars,
        Dictionary<int, int> AvatarPoints,
        Dictionary<int, int> EmblemPoints,
        Tier[] Tiers,
        Dictionary<long, Node> Nodes,
        Recipe[] Compound,
        Dictionary<long, long> Upgrade,
        long UpgradeTicket,
        long DrillItem);

    private static readonly object PayloadGate = new();
    private static CachePayload? _payload;
    private static string _lastBuildReport = "";

    public static string BuildReport => string.IsNullOrEmpty(_lastBuildReport) ? "pvf unavailable" : _lastBuildReport;

    public static int Warmup()
    {
        var raw = EnsurePayload();
        return raw.Emblems.Count;
    }

    public static void ResetForTests()
    {
        lock (PayloadGate) _payload = null;
        _lastBuildReport = "";
        Instance = new Lazy<EmblemCatalog>(() => new EmblemCatalog());
    }

    private static CachePayload EnsurePayload()
    {
        lock (PayloadGate)
        {
            if (_payload != null) return _payload;
            CachePayload? cached = PvfModuleCache.LoadOrBuild<CachePayload>("emblem-catalog", CacheSchemaVersion, BuildFromPvf);
            _payload = cached ?? LoadLegacy();
            return _payload;
        }
    }

    private static CachePayload LoadLegacy()
    {
        _lastBuildReport = "legacy-embedded";
        using var stream = typeof(EmblemCatalog).Assembly.GetManifestResourceStream("FreshRoot.emblem-catalog.json.gz")
            ?? throw new InvalidOperationException("FreshRoot.emblem-catalog.json.gz is missing");
        using var gz = new GZipStream(stream, CompressionMode.Decompress);
        return JsonSerializer.Deserialize<CachePayload>(gz, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? new CachePayload(new(), new(), new(), new(), Array.Empty<Tier>(), new(), Array.Empty<Recipe>(), new(), 0, 0);
    }

    private static readonly string[] EmblemJobs = { "swordman","fighter","gunner","mage","priest","at gunner","thief","at fighter","at mage",
        "demonic swordman","creator mage","at swordman","knight","demonic lancer","at priest","gun blader","archer" };

    private static int EmblemColorBit(string color) => color.Trim().ToUpperInvariant() switch
    {
        "A SOCKET" => 1, "B SOCKET" => 2, "C SOCKET" => 4, "D SOCKET" => 8, "S SOCKET" => 16, "M SOCKET" => 0xFFEF,
        _ => 0
    };

    private static ushort[] ParseSocketTokens(string raw)
    {
        var bits = new List<ushort>();
        foreach (Match m in Regex.Matches(raw, @"`\[([^\]]+)\]`"))
        {
            int bit = EmblemColorBit(m.Groups[1].Value);
            if (bit != 0) bits.Add((ushort)bit);
        }
        return bits.ToArray();
    }

    private sealed class EmblemParse
    {
        public long Id;
        public int Grade, Mask, StackLimit;
    }

    private sealed class AvatarParse
    {
        public long Id;
        public int Grade, WornSlot;
        public ushort[] Sockets = Array.Empty<ushort>();
    }

    private static CachePayload? BuildFromPvf()
    {
        if (!PvfResources.CareerAvailable) { _lastBuildReport = "pvf unavailable"; return null; }
        if (!PvfResources.CareerTryGetList("list/stackable.lst", out var stackList) || stackList.Count == 0)
        {
            _lastBuildReport = "list/stackable.lst missing";
            return null;
        }

        // 1) 徽章定义：扫描 stackable 中带 `[avatar emblem]` 的脚本
        var stackEntries = stackList.Where(kv => kv.Key > 0).OrderBy(kv => kv.Key).ToArray();
        var emblemResults = new EmblemParse?[stackEntries.Length];
        Parallel.For(0, stackEntries.Length, i =>
        {
            var entry = stackEntries[i];
            if (!PvfResources.CareerTryRead(entry.Value, out string text)) return;
            if (!text.Contains("`[avatar emblem]`", StringComparison.Ordinal)) return;
            var sections = ParseSections(text);
            if (Section(sections, "stackable type").Trim() is not { } family || !family.StartsWith("`[avatar emblem]`", StringComparison.Ordinal)) return;
            int grade = SectionInt(sections, "grade");
            int mask = 0;
            foreach (string token in SectionTokens(sections, "avatar emblem target type"))
                mask |= EmblemColorBit(token);
            if (mask == 0)
            {
                // ParseSections 合并同名段；目标类型每行可含多个 `[X socket]`。
                foreach (Match m in Regex.Matches(Section(sections, "avatar emblem target type"), @"`\[([^\]]+)\]`"))
                    mask |= EmblemColorBit(m.Groups[1].Value);
            }
            int stackLimit = SectionInt(sections, "stack limit");
            emblemResults[i] = new EmblemParse { Id = entry.Key, Grade = grade, Mask = mask, StackLimit = stackLimit };
        });
        var emblems = new Dictionary<long, EmblemDef>();
        foreach (var result in emblemResults)
            if (result != null) emblems[result.Id] = new EmblemDef(result.Grade, result.Mask, result.StackLimit);

        // 2) 时装初始插槽（装备列表中 avatar 相关 .equ）
        var avatars = new Dictionary<long, AvatarDef>();
        if (PvfResources.CareerTryGetList("list/equipment.lst", out var equipmentList))
        {
            var candidates = equipmentList
                .Where(kv => kv.Key > 0 && kv.Value.Contains("avatar", StringComparison.OrdinalIgnoreCase)
                    && kv.Value.EndsWith(".equ", StringComparison.OrdinalIgnoreCase))
                .OrderBy(kv => kv.Key).ToArray();
            var avatarResults = new AvatarParse?[candidates.Length];
            string[] avatarSlots = { "hat avatar","hair avatar","face avatar","coat avatar","pants avatar","shoes avatar","breast avatar","waist avatar","skin avatar","aurora avatar","weapon avatar","aura skin avatar" };
            Parallel.For(0, candidates.Length, i =>
            {
                var entry = candidates[i];
                if (!PvfResources.CareerTryRead(entry.Value, out string text)) return;
                var sections = ParseSections(text);
                string equipType = Section(sections, "equipment type");
                if (!equipType.Contains("avatar", StringComparison.OrdinalIgnoreCase)) return;
                int wornSlot = -1;
                var typeMatch = Regex.Match(equipType.Trim(), @"^`\[([^\]]+)\]`");
                if (typeMatch.Success)
                {
                    string[] avatarSlotsLocal = avatarSlots;
                    wornSlot = Array.IndexOf(avatarSlotsLocal, typeMatch.Groups[1].Value.ToLowerInvariant());
                }
                int grade = SectionInt(sections, "grade");
                ushort[] sockets = Array.Empty<ushort>();
                string select = Section(sections, "avatar type select");
                if (!string.IsNullOrWhiteSpace(select))
                {
                    var rows = new List<(int Period, int Count, ushort[] Bits, bool Valid)>();
                    foreach (Match row in Regex.Matches(select, @"\G\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)((?:\s+`\[[^\]]+\]`)*)"))
                    {
                        // 与 110 一致：第四种模型（永久带孔）才冻结为开孔布局；校验第 2/3/5/6 列标记为 0。
                        bool valid = row.Groups[2].Value == "0" && row.Groups[3].Value == "0"
                            && row.Groups[5].Value == "0" && row.Groups[6].Value == "0";
                        ushort[] bits = ParseSocketTokens(row.Groups[8].Value);
                        rows.Add((int.Parse(row.Groups[1].Value), int.Parse(row.Groups[7].Value), bits, valid));
                    }
                    // 110 LocalAvatarDrillCatalog 调用 Parse(..., model:4)：只取第 4 种模型。
                    if (rows.Count >= 4 && rows[3].Valid && rows[3].Bits.Length == rows[3].Count)
                        sockets = rows[3].Bits;
                    else if (rows.Count < 4 && (wornSlot is 9 or 10))
                    {
                        var bits = ParseSocketTokens(Section(sections, "emblem socket default"));
                        if (bits.Length > 0) sockets = bits;
                    }
                }
                else if (wornSlot is 9 or 10)
                {
                    var bits = ParseSocketTokens(Section(sections, "emblem socket default"));
                    if (bits.Length > 0) sockets = bits;
                }
                if (sockets.Length > 5) sockets = sockets.Take(5).ToArray();
                avatarResults[i] = new AvatarParse { Id = entry.Key, Grade = grade, WornSlot = wornSlot, Sockets = sockets };
            });
            foreach (var result in avatarResults)
                if (result != null) avatars[result.Id] = new AvatarDef(result.Grade, result.WornSlot, result.Sockets);
        }

        // 3) 合成 / 升级 / 分解配置
        var compound = new List<Recipe>();
        if (PvfResources.CareerTryRead("etc/emblemcompound_chn.etc", out string compoundText) && compoundText.Length > 0)
        {
            var sec = ParseSections(compoundText);
            var ints = SectionInts(sec, "emblem compound info");
            for (int at = 0; at < ints.Length;)
            {
                int grade = (int)ints[at++];
                if (at >= ints.Length) break;
                int count = (int)ints[at++];
                for (int i = 0; i < count - 1 && at < ints.Length; i++)
                    compound.Add(new Recipe(grade, i + 2, (uint)ints[at++]));
            }
        }
        var upgrade = new Dictionary<long, long>();
        if (PvfResources.CareerTryRead("etc/brightemblem_chn.etc", out string upgradeText) && upgradeText.Length > 0)
        {
            var sec = ParseSections(upgradeText);
            var ints = SectionInts(sec, "bright emblem info");
            for (int at = 0; at < ints.Length;)
            {
                int count = (int)ints[at++];
                if (at >= ints.Length) break;
                long dest = ints[at++];
                for (int i = 0; i < count && at < ints.Length; i++)
                    upgrade[ints[at++]] = dest;
            }
        }
        var avatarPoints = new Dictionary<int, int>();
        var emblemPoints = new Dictionary<int, int>();
        var tiers = new List<Tier>();
        if (PvfResources.CareerTryRead("etc/avatardisjointinfo_chn.etc", out string disText) && disText.Length > 0)
        {
            var sec = ParseSections(disText);
            var ap = SectionInts(sec, "avatar grade point");
            for (int i = 0; i + 1 < ap.Length; i += 2) avatarPoints[(int)ap[i]] = (int)ap[i + 1];
            var ep = SectionInts(sec, "emblem grade point");
            for (int i = 0; i + 1 < ep.Length; i += 2) emblemPoints[(int)ep[i]] = (int)ep[i + 1];
            string tierList = Section(sec, "result info file list");
            foreach (Match tm in Regex.Matches(tierList, "`([^`]+)`"))
            {
                string rel = "etc/" + tm.Groups[1].Value;
                if (!PvfResources.CareerTryRead(rel, out string tierText)) continue;
                var ts = ParseSections(tierText);
                var range = SectionInts(ts, "min max value");
                var boosters = SectionInts(ts, "result booster");
                if (range.Length < 2 || boosters.Length == 0) continue;
                tiers.Add(new Tier((int)range[0], (int)range[1], boosters.Select(x => (uint)x).ToArray()));
            }
            tiers = tiers.OrderBy(t => t.Min).ToList();
        }

        // 4) 解析从合成根与分解 booster 可达的 booster 节点图
        var rootIds = compound.Select(c => (long)c.Root).Concat(tiers.SelectMany(t => t.Boosters).Select(x => (long)x)).Distinct().ToArray();
        var scriptCache = new Dictionary<long, string?>();
        string? StackText(long id)
        {
            if (scriptCache.TryGetValue(id, out var text)) return text;
            text = null;
            if (id is > 0 and <= uint.MaxValue && stackList.TryGetValue((uint)id, out string? sp)
                && PvfResources.CareerTryRead(sp, out string body)) text = body;
            scriptCache[id] = text;
            return text;
        }
        bool IsRandomBooster(string text)
        {
            string type = Section(ParseSections(text), "stackable type").Trim();
            return type.StartsWith("`[booster]`", StringComparison.Ordinal) || type.StartsWith("`[booster random]`", StringComparison.Ordinal);
        }
        var nodes = new Dictionary<long, Node>();
        var nodeWork = new Queue<long>();
        foreach (long r in rootIds) nodeWork.Enqueue(r);
        while (nodeWork.Count > 0)
        {
            long id = nodeWork.Dequeue();
            if (nodes.ContainsKey(id)) continue;
            string? text = StackText(id);
            if (text == null || !IsRandomBooster(text))
            {
                nodes[id] = new Node(true, Array.Empty<Pool>());
                continue;
            }
            var pools = new List<Pool>();
            // [booster info] 内部还有嵌套的 [booster]/[stackable]/[charactor] 段，不能用扁平 ParseSections。
            var infoMatch = Regex.Match(text, @"(?ms)^\[booster info\]\s*(.*?)^\[/booster info\]");
            string info = infoMatch.Success ? infoMatch.Groups[1].Value : "";
            foreach (Match block in Regex.Matches(info, @"(?ms)^\[([^/\]\r\n]+)\]\s*(.*?)^\[/\1\]"))
            {
                string kind = block.Groups[1].Value.Trim();
                string body = block.Groups[2].Value;
                int jobs = 0xFFFF; int? grow = null; int min = 1, max = 255; int header = 1;
                if (kind.Equals("charactor", StringComparison.OrdinalIgnoreCase))
                {
                    var jm = Regex.Match(body, @"^\s*`\[([^\]]+)\]`\s*");
                    if (!jm.Success) continue;
                    string jobName = jm.Groups[1].Value.Trim();
                    if (jobName.Equals("all", StringComparison.OrdinalIgnoreCase)) jobs = 0xFFFF;
                    else
                    {
                        int ji = Array.FindIndex(EmblemJobs, x => x.Equals(jobName, StringComparison.OrdinalIgnoreCase));
                        if (ji < 0) continue;
                        jobs = 1 << ji;
                    }
                    body = body.Substring(jm.Length);
                    header = 3;
                }
                else if (kind.Equals("grow type", StringComparison.OrdinalIgnoreCase))
                {
                    var gm = Regex.Match(body, @"^\s*`\[([^\]]+)\]`\s*");
                    if (gm.Success) body = body.Substring(gm.Length);
                    header = 4;
                }
                var nums = Regex.Matches(body, @"-?\d+").Select(x => long.Parse(x.Value)).ToArray();
                if (nums.Length < header) continue;
                int draws;
                if (header == 3)
                {
                    min = (int)nums[0]; max = (int)nums[1]; draws = (int)nums[2];
                }
                else if (header == 4)
                {
                    min = (int)nums[0]; max = (int)nums[1]; grow = (int)nums[2]; draws = (int)nums[3];
                }
                else draws = (int)nums[0];
                var entries = new List<PoolEntry>();
                for (int i = header; i + 2 < nums.Length; i += 3)
                {
                    uint item = (uint)nums[i]; int weight = (int)nums[i + 1]; int cnt = (int)nums[i + 2];
                    entries.Add(new PoolEntry(item, weight, cnt));
                    nodeWork.Enqueue(item);
                }
                pools.Add(new Pool(draws, jobs, grow, min, max, entries.ToArray()));
            }
            nodes[id] = new Node(false, pools.ToArray());
        }

        _lastBuildReport = $"emblems={emblems.Count} avatars={avatars.Count} tiers={tiers.Count} nodes={nodes.Count}";
        if (emblems.Count == 0) return null;
        return new CachePayload(emblems, avatars, avatarPoints, emblemPoints, tiers.ToArray(), nodes, compound.ToArray(),
            upgrade, 490706394, 7421);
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
