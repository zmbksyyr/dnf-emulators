using System.Text;

namespace Citris60.Server;

/// <summary>
/// s244：58# 活动「105度的宝库」运行配置（WebGM 写入 dnf_event_vault，随活动快照读取）。
/// 击杀满足范围/怪物条件的怪物时，对每个已配置物品独立按 Probability% 额外掉落 1 件。
/// </summary>
public sealed class EventVaultConfig
{
    public const int EventId = 58;
    public const int MaxItems = 5;
    public const int MaxRegions = 3;

    public bool AllChannels { get; set; } = true;
    public bool AllDungeons { get; set; } = true;
    public List<byte> Channels { get; set; } = [];
    public List<string> Regions { get; set; } = [];
    public List<ushort> ItemIds { get; set; } = [];
    /// <summary>非深渊怪物类别：0 普通怪 / 1 精英怪 / 2 将领 / 3 领主；为空 = 全部（不含深渊）。</summary>
    public List<byte> MonsterKinds { get; set; } = [];
    /// <summary>深渊难度：0 普通级 / 1 冒险级 / 2 勇士级 / 3 王者级；为空 = 全部深渊。</summary>
    public List<byte> HellDifficulties { get; set; } = [];
    public int Probability { get; set; } = 100;

    public bool HasItems => ItemIds.Count > 0;

    public EventVaultConfig Clone() => new()
    {
        AllChannels = AllChannels,
        AllDungeons = AllDungeons,
        Channels = [.. Channels],
        Regions = [.. Regions],
        ItemIds = [.. ItemIds],
        MonsterKinds = [.. MonsterKinds],
        HellDifficulties = [.. HellDifficulties],
        Probability = Probability,
    };
}

/// <summary>
/// s244：58#「105度的宝库」规则 —— 频道 / 地区 / 怪物类别 / 深渊难度筛选 + 物品额外掉落。
/// </summary>
public static class EventVaultRules
{
    public const int EventId = EventVaultConfig.EventId;
    public const int MaxItems = EventVaultConfig.MaxItems;
    public const int MaxRegions = EventVaultConfig.MaxRegions;
    public const string DropSource = "event58-vault";

    public static readonly string[] MonsterNames = ["普通怪", "精英怪", "将领", "领主"];
    public static readonly string[] HellNames = ["普通级深渊", "冒险级深渊", "勇士级深渊", "王者级深渊"];

    /// <summary>WebGM 下拉/校验用地区名（世界地图地区 + 常用别名/频道地区名）。</summary>
    public static readonly string[] RegionOptions =
    [
        "格兰之森", "天空之城", "天帷巨兽", "万年雪山", "斯顿雪域", "诺斯玛尔",
        "暗黑城", "诺伊佩拉", "阿法利亚营地", "阿法利亚", "阿法莉雅",
        "赫顿玛尔", "月光酒馆", "GBL与暴戾搜捕团", "南部灰地", "南部溪谷",
        "海岸三番街", "鲁夫特悬空海港", "安特贝鲁峡谷", "堕落之殿", "异界地下城", "异次元裂缝", "根特",
    ];

    public static string NormalizeRegion(string? raw)
    {
        string s = (raw ?? string.Empty).Trim();
        if (s.Length == 0) return string.Empty;
        var sb = new StringBuilder(s.Length);
        foreach (char ch in s)
        {
            if (char.IsWhiteSpace(ch)) continue;
            sb.Append(char.ToLowerInvariant(ch));
        }
        return sb.ToString();
    }

    public static bool IsKnownRegion(string? raw)
    {
        string key = NormalizeRegion(raw);
        if (key.Length == 0) return false;
        foreach (string opt in RegionOptions)
            if (NormalizeRegion(opt) == key)
                return true;
        return false;
    }

    public static string CanonicalRegion(string? raw)
    {
        string key = NormalizeRegion(raw);
        foreach (string opt in RegionOptions)
            if (NormalizeRegion(opt) == key)
                return opt;
        return (raw ?? string.Empty).Trim();
    }

    /// <summary>配置地区名是否匹配世界地图地区/副本所在地区。</summary>
    public static bool RegionMatches(string configured, string actual)
    {
        string c = NormalizeRegion(configured);
        string a = NormalizeRegion(actual);
        if (c.Length == 0 || a.Length == 0) return false;
        if (c == a) return true;
        // 「斯顿雪域」(频道名) 与「万年雪山」(世界地图名) 等价
        if ((c == "斯顿雪域" && a == "万年雪山") || (c == "万年雪山" && a == "斯顿雪域")) return true;
        // 阿法利亚营地/阿法莉雅 覆盖暗黑城与诺伊佩拉两片区域
        if (c is "阿法利亚" or "阿法莉雅" or "阿法利亚营地")
            return a is "暗黑城" or "诺伊佩拉" or "阿法利亚" or "阿法莉雅" or "阿法利亚营地";
        // 赫顿玛尔 = 世界地图「月光酒馆」区域
        if ((c == "赫顿玛尔" && a == "月光酒馆") || (c == "月光酒馆" && a == "赫顿玛尔")) return true;
        // 根特/海岸三番街/鲁夫特悬空海港互为常用称呼
        if ((c is "根特" or "海岸三番街") && a == "鲁夫特悬空海港") return true;
        if (c == "鲁夫特悬空海港" && (a is "根特" or "海岸三番街")) return true;
        // 南部溪谷 = 世界地图「南部灰地」区域
        if ((c == "南部溪谷" && a == "南部灰地") || (c == "南部灰地" && a == "南部溪谷")) return true;
        // 异界地下城 = 世界地图「异次元裂缝」
        if ((c == "异界地下城" && a == "异次元裂缝") || (c == "异次元裂缝" && a == "异界地下城")) return true;
        return false;
    }

    /// <summary>
    /// 击杀怪物时尝试结算宝库额外掉落。
    /// 返回 true = 条件命中并执行了概率判定（即使本次没掉出物品）。
    /// </summary>
    public static bool TryRoll(
        EventVaultConfig? cfg,
        byte channelId,
        ushort dungeonId,
        byte dungeonDifficulty,
        byte monsterKind,
        bool isHell,
        PvfReader? pvf,
        Random rng,
        List<GeneratedDrop> output)
    {
        if (cfg is null || output is null || !cfg.HasItems || cfg.Probability <= 0)
            return false;

        // 频道：指定频道优先（与全频道互斥）；都未选 → 不生效
        if (cfg.Channels.Count > 0)
        {
            if (!cfg.Channels.Contains(channelId))
                return false;
        }
        else if (!cfg.AllChannels)
        {
            return false;
        }

        // 副本范围：指定地区优先（与全地下城互斥）；都未选 → 不生效
        if (cfg.Regions.Count > 0)
        {
            string actualRegion = ResolveDungeonRegion(pvf, dungeonId);
            bool hit = false;
            foreach (string r in cfg.Regions)
            {
                if (RegionMatches(r, actualRegion))
                {
                    hit = true;
                    break;
                }
            }
            if (!hit)
                return false;
        }
        else if (!cfg.AllDungeons)
        {
            return false;
        }

        // 深渊怪物走深渊难度筛选：深渊成员多为 APC（kind 5..8），不能被普通怪过滤拦掉。
        if (isHell)
        {
            byte tier = dungeonDifficulty > 3 ? (byte)3 : dungeonDifficulty;
            if (cfg.HellDifficulties.Count > 0 && !cfg.HellDifficulties.Contains(tier))
                return false;
        }
        else
        {
            // APC（kind 5..8）不计入普通怪物类别
            if (monsterKind >= 5)
                return false;
            byte role = monsterKind;
            if (role > 3)
                return false;
            if (cfg.MonsterKinds.Count > 0 && !cfg.MonsterKinds.Contains(role))
                return false;
        }

        // 每个配置物品独立按 Probability% 判定（100 = 必掉；0 已在上面拦截）
        int pct = Math.Clamp(cfg.Probability, 0, 100);
        bool any = false;
        foreach (ushort itemId in cfg.ItemIds)
        {
            if (itemId == 0)
                continue;
            bool hit = pct >= 100 || rng.Next(100) < pct;
            if (!hit)
                continue;
            output.Add(new GeneratedDrop
            {
                ItemId = itemId,
                AddInfo = 1,
                Durability = 0,
                Upgrade = 0,
                UpgradeValue = 0,
                Source = DropSource,
                Sealed = false,
                QualitySeed = -1,
            });
            any = true;
        }
        return any || pct > 0;
    }

    private static readonly object RegionLock = new();
    private static PvfReader? _regionPvf;
    private static Dictionary<ushort, string>? _dungeonRegions;

    /// <summary>读取 dungeonId 对应的地区名（优先 worldmap/*.wdm，其次 dungeon.lst 的 actN 目录）。</summary>
    public static string ResolveDungeonRegion(PvfReader? pvf, ushort dungeonId)
    {
        if (pvf is null || dungeonId == 0) return string.Empty;
        EnsureRegionMap(pvf);
        if (_dungeonRegions is not null && _dungeonRegions.TryGetValue(dungeonId, out string? name))
            return name;
        return string.Empty;
    }

    private static void EnsureRegionMap(PvfReader pvf)
    {
        lock (RegionLock)
        {
            if (ReferenceEquals(_regionPvf, pvf) && _dungeonRegions is not null)
                return;
            var map = new Dictionary<ushort, string>();
            try
            {
                string worldList = pvf.ReadText("worldmap/worldmap.lst");
                foreach (KeyValuePair<uint, string> kv in PvfScriptHelpers.ParseItemList(worldList))
                {
                    string rel = PvfScriptHelpers.LowerPath(kv.Value);
                    string path = rel.StartsWith("worldmap/", StringComparison.Ordinal) ? rel : "worldmap/" + rel;
                    string text = pvf.ReadText(path);
                    if (string.IsNullOrEmpty(text)) continue;
                    string region = ExtractScriptString(pvf, text, "[name]");
                    if (region.Length == 0) continue;
                    foreach (ushort id in ExtractDungeonIds(text))
                    {
                        if (id > 0 && !map.ContainsKey(id))
                            map[id] = region;
                    }
                }
            }
            catch { /* 解析失败时退回 actN 目录映射 */ }

            try
            {
                string dungeonList = pvf.ReadText("dungeon/dungeon.lst");
                foreach (KeyValuePair<uint, string> kv in PvfScriptHelpers.ParseItemList(dungeonList))
                {
                    if (kv.Key == 0 || kv.Key > ushort.MaxValue || map.ContainsKey((ushort)kv.Key))
                        continue;
                    string path = PvfScriptHelpers.LowerPath(kv.Value);
                    string fallback = ActRegionOf(path);
                    if (fallback.Length > 0)
                        map[(ushort)kv.Key] = fallback;
                }
            }
            catch { /* ignore */ }

            _regionPvf = pvf;
            _dungeonRegions = map;
        }
    }

    /// <summary>s247：解析 &lt;N::key&gt; 形式的 .chn.str 本地化文本，按 GBK(936) 读取原始字节（不依赖客户端 StringPack）。</summary>
    private static string DecodeChnToken(PvfReader pvf, string token)
    {
        if (token.Length <= 4 || token[0] != '<' || token[^1] != '>')
            return string.Empty;
        int sep = token.IndexOf("::", StringComparison.Ordinal);
        if (sep < 0)
            return string.Empty;
        uint id = 0;
        for (int i = 1; i < sep; i++)
        {
            char c = token[i];
            if (c is < '0' or > '9' || id > 6553)
                return string.Empty;
            id = id * 10 + (uint)(c - '0');
        }
        if (!PvfScriptHelpers.FindListPath(pvf.ReadText("string.lst"), id, out string path))
            return string.Empty;
        if (!path.Contains(".chn.", StringComparison.OrdinalIgnoreCase))
            return string.Empty;
        string key = token.Substring(sep + 2, token.Length - sep - 3);
        byte[] raw = pvf.Read(path);
        if (raw.Length == 0)
            return string.Empty;
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        string text;
        try { text = Encoding.GetEncoding(936).GetString(raw); }
        catch { return string.Empty; }
        string prefix = key + ">";
        foreach (string rawLine in text.Split('\n'))
        {
            string line = rawLine.TrimEnd('\r');
            if (line.StartsWith(prefix, StringComparison.Ordinal))
                return line[prefix.Length..].Trim();
        }
        return string.Empty;
    }

    private static string ExtractScriptString(PvfReader pvf, string text, string tag)
    {
        string key = tag.ToLowerInvariant();
        foreach (string rawLine in text.Split('\n'))
        {
            int cmt = rawLine.IndexOf("//", StringComparison.Ordinal);
            string line = (cmt >= 0 ? rawLine[..cmt] : rawLine).Trim();
            if (!line.StartsWith(key, StringComparison.OrdinalIgnoreCase)) continue;
            string rest = line[key.Length..].Trim();
            if (rest.EndsWith("`", StringComparison.Ordinal))
                rest = rest[..^1].Trim();
            if (rest.Length == 0) continue;
            // s247：运行环境未找到客户端 StringPack 时，PvfClientTextString 会按 PVF 原编码误转码 .chn.str（GBK）导致地区名乱码，
            // 如「格兰之森」变成「목읊裂…」→ 地区永远匹配不上、活动 58 无掉落。优先直接按 GBK 解 .chn.str。
            string chn = DecodeChnToken(pvf, rest);
            if (chn.Length > 0)
                return chn.Trim();
            if (PvfScriptHelpers.PvfClientTextString(pvf, rest, out string resolved) && resolved.Length > 0)
                return resolved.Trim();
            return rest.Trim('`', ' ');
        }
        return string.Empty;
    }

    private static IEnumerable<ushort> ExtractDungeonIds(string text)
    {
        int idx = text.IndexOf("[dungeon]", StringComparison.OrdinalIgnoreCase);
        if (idx < 0) yield break;
        int end = text.IndexOf("[/dungeon]", idx + 9, StringComparison.OrdinalIgnoreCase);
        string block = end > idx ? text[(idx + 9)..end] : text[(idx + 9)..];
        foreach (string rawLine in block.Split('\n'))
        {
            int cmt = rawLine.IndexOf("//", StringComparison.Ordinal);
            string line = (cmt >= 0 ? rawLine[..cmt] : rawLine).Trim();
            if (line.Length == 0) continue;
            int p = 0;
            while (p < line.Length && char.IsDigit(line[p])) p++;
            if (p == 0 || !int.TryParse(line[..p], out int id) || id <= 0 || id > ushort.MaxValue)
                continue;
            yield return (ushort)id;
        }
    }

    private static string ActRegionOf(string path)
    {
        // path 形如 act1/lorien.dgn / act4/darkelf.dgn
        int slash = path.IndexOf('/');
        string dir = slash > 0 ? path[..slash] : string.Empty;
        return dir switch
        {
            "act1" => "格兰之森",
            "act2" => "天空之城",
            "act3" => "天帷巨兽",
            "act4" => "阿法利亚营地",
            "act5" => "万年雪山",
            "act6" => "诺斯玛尔",
            "act7" => "鲁夫特悬空海港",
            _ => string.Empty,
        };
    }
}