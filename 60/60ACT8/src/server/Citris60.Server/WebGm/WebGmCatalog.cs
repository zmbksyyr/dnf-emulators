using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Citris60.Server;

/// <summary>网页 GM 运行上下文（路径/端口/物品目录）。</summary>
internal sealed class WebGmContext
{
    public string DataDir { get; init; } = string.Empty;
    public string DbPath { get; init; } = string.Empty;
    public string PvfPath { get; init; } = string.Empty;
    public string ClientDir { get; init; } = string.Empty;
    public int GmControlPort { get; init; }
    public int CorePort { get; init; }
    public int WebPort { get; init; }
    public string WebRoot { get; init; } = string.Empty;
    public string CatalogCachePath { get; init; } = string.Empty;
    public ServerConfig Config { get; init; } = new();
    public List<WebGmItem> Catalog { get; set; } = [];
    public Dictionary<uint, WebGmItem> CatalogById { get; set; } = [];
}

/// <summary>物品目录条目（来自 PVF 的 stackable.lst / equipment.lst，带中文名与发放所需元数据）。</summary>
internal sealed class WebGmItem
{
    public uint Id { get; set; }
    public string Name { get; set; } = string.Empty;
    /// <summary>一级分类：装备 / 装扮 / 道具（装扮=equipment.lst 里的 avatar 脚本，单独成类，不再混在装备里）</summary>
    public string Kind { get; set; } = string.Empty;
    /// <summary>二级分类：装备=武器/防具/首饰/称号/宠物/宠物装备；装扮=部位（上衣/下装/帽子…）；道具=消耗品/材料/卡片/袖珍罐/魔盒/设计图/任务物品/礼包/箱子/徽章/其他</summary>
    public string Class { get; set; } = string.Empty;
    /// <summary>部位（仅防具）：上衣 / 下装 / 鞋 / 护肩 / 腰带；其余为空</summary>
    public string Slot { get; set; } = string.Empty;
    /// <summary>PVF 物品类型标签（去掉反引号，如 [weapon] / [material]）</summary>
    public string Type { get; set; } = string.Empty;
    public bool Stackable { get; set; }
    public uint StackLimit { get; set; } = 1;
    public int Space { get; set; }
    public uint Durability { get; set; }
    /// <summary>PVF [rarity] 原始值：0 普通 / 1 高级 / 2 稀有 / 3 神器 / 4 史诗 / 5 勇者；-1 脚本未写（客户端按默认白名显示）</summary>
    public int Rarity { get; set; } = -1;
    /// <summary>PVF [grade] 数值（未标注 -1）；装扮用来区分品级：1 普通装扮 / 2 高级装扮 / 3 稀有装扮 / 0 活动初始</summary>
    public int Grade { get; set; } = -1;
    /// <summary>三级细分（仅适用时非空）：武器=武器种类（太刀/巨剑…）；防具=甲种（布甲/皮甲/轻甲/重甲/板甲）；首饰=部位（戒指/项链/手镯）；宠物装备=颜色（红色/蓝色/绿色）</summary>
    public string Group { get; set; } = string.Empty;
    /// <summary>PVF [minimum level] 穿戴等级（0 = 脚本未标注，按无等级限制显示）</summary>
    public int MinLevel { get; set; }
    /// <summary>PVF [usable job] 适用职业代码：all / swordman / fighter / gunner / mage / priest / at gunner / thief（空 = 未标注，按全职业处理）</summary>
    public List<string> Jobs { get; set; } = [];
    /// <summary>PVF [set name] 原始 token（去反引号）；空 = 非套装</summary>
    public string SetKey { get; set; } = string.Empty;
    /// <summary>解析后的套装中文名（空白规整）；空 = 非套装</summary>
    public string SetName { get; set; } = string.Empty;
    /// <summary>PVF [set item] 成员 ID（含自身；供套装图鉴与整套发放使用）</summary>
    public List<uint> SetItems { get; set; } = [];
    public string Path { get; set; } = string.Empty;
}

internal static class WebGmCatalog
{
    // v9：分类体系重构——一级拆为 装备 / 装扮 / 道具；新增二级 Class 与防具 Slot，Group 只保留真正的三级细分
    //     （v8 及更早把 7,628 件装扮混在「装备」里，且 Group 同时装材质/武器种类/首饰/称号/时装，全部作废重建）。
    private const int CacheVersion = 9;

    /// <summary>
    /// ACT8 实测不可用、GM 一律不上架的道具 ID（脚本还在 PVF 里，但 ACT8 客户端用不了）：
    ///   202 三星★炽星魔盒（[random ss upgradable legacy] / [RANDOMBOX_SAMSUNG]）：ACT8 客户端对它右键「使用」/ 魔锤开盒
    ///       只弹「正在开启魔盒」动画，服务端日志收不到任何 221/223 开盒请求 → 卡死，奖励也发不出来；
    ///   203 三星★魔锤（[material]）：只配 202 用，202 已下架就不再单独出现。
    /// </summary>
    private static readonly HashSet<uint> ExcludedItemIds = [202, 203];

    /// <summary>测试礼包等内部占位道具（ACT8 里从不出现在任何正常渠道）。</summary>
    private static readonly HashSet<uint> TestPackageIds = [422, 423, 424];

    private sealed class CacheEnvelope
    {
        public int Version { get; set; }
        public string PvfPath { get; set; } = string.Empty;
        public long PvfLength { get; set; }
        public long PvfMtimeTicks { get; set; }
        public List<WebGmItem> Items { get; set; } = [];
    }

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    public static List<WebGmItem> LoadOrBuild(WebGmContext ctx, bool rebuild, Action<string> log)
    {
        if (!rebuild && TryLoadCache(ctx, out List<WebGmItem> cached, log))
            return cached;
        return Build(ctx, log);
    }

    private static bool TryLoadCache(WebGmContext ctx, out List<WebGmItem> items, Action<string> log)
    {
        items = [];
        try
        {
            if (!File.Exists(ctx.PvfPath) || !File.Exists(ctx.CatalogCachePath)) return false;
            var fi = new FileInfo(ctx.PvfPath);
            var env = JsonSerializer.Deserialize<CacheEnvelope>(File.ReadAllBytes(ctx.CatalogCachePath), JsonOpts);
            if (env is null || env.Version != CacheVersion || env.Items.Count == 0) return false;
            if (env.PvfLength != fi.Length || env.PvfMtimeTicks != fi.LastWriteTimeUtc.Ticks) return false;
            items = env.Items;
            log($"[webgm] 物品目录缓存命中: {items.Count} 件");
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static List<WebGmItem> Build(WebGmContext ctx, Action<string> log)
    {
        if (!File.Exists(ctx.PvfPath))
            throw new FileNotFoundException($"PVF 不存在: {ctx.PvfPath}");
        var sw = Stopwatch.StartNew();
        log("[webgm] 正在解析 PVF 并构建物品目录（首次较慢，之后走缓存）...");
        var reader = new PvfReader(ctx.PvfPath) { StringPack = new ClientStringPack(ctx.ClientDir) };
        if (!reader.Ok) throw new InvalidOperationException("PVF 解析失败: " + reader.Error);

        var stackable = PvfScriptHelpers.ParseItemList(reader.ReadText("stackable/stackable.lst"));
        var equipment = PvfScriptHelpers.ParseItemList(reader.ReadText("equipment/equipment.lst"));
        // 性能：本地化名称引用（<4::key>）用到的 string.lst 只解析一次，避免 3 万件物品逐条重复解析（首版实测卡在 2 分钟以上）
        Dictionary<uint, string> stringList;
        try { stringList = PvfScriptHelpers.ParseItemList(reader.ReadText("string.lst")); }
        catch { stringList = new Dictionary<uint, string>(); }
        var items = new List<WebGmItem>(stackable.Count + equipment.Count);
        // 语料：用全部 .chn.str 表的真实中文统计高频汉字，用于判断某份脚本是“中文翻译脚本”还是“未翻译韩文脚本”
        var commonHanzi = BuildCommonHanzi(reader, stringList, log);
        int excluded = 0;
        foreach (var kv in equipment)
        {
            WebGmItem it = BuildOne(reader, stringList, commonHanzi, kv.Key, kv.Value, true);
            if (IsUnusableInAct8(it)) { excluded++; continue; }
            items.Add(it);
        }
        foreach (var kv in stackable)
        {
            WebGmItem it = BuildOne(reader, stringList, commonHanzi, kv.Key, kv.Value, false);
            if (IsUnusableInAct8(it)) { excluded++; continue; }
            items.Add(it);
        }
        items.Sort((a, b) => a.Id.CompareTo(b.Id));

        try
        {
            string? dir = Path.GetDirectoryName(ctx.CatalogCachePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var fi = new FileInfo(ctx.PvfPath);
            var env = new CacheEnvelope
            {
                Version = CacheVersion,
                PvfPath = ctx.PvfPath,
                PvfLength = fi.Length,
                PvfMtimeTicks = fi.LastWriteTimeUtc.Ticks,
                Items = items,
            };
            File.WriteAllBytes(ctx.CatalogCachePath, JsonSerializer.SerializeToUtf8Bytes(env, JsonOpts));
        }
        catch (Exception ex)
        {
            log("[webgm] 写入目录缓存失败（不影响使用）: " + ex.Message);
        }
        log($"[webgm] 物品目录构建完成: {items.Count} 件（装备 {equipment.Count} / 道具 {stackable.Count}；已剔除 ACT8 无法显示/使用的残留 {excluded} 件），用时 {sw.ElapsedMilliseconds} ms");
        return items;
    }

    /// <summary>
    /// 判定一件 PVF 物品在 ACT8 里是否「不存在 / 不可用」，是则不进 GM 目录：
    ///   ① 黑名单 ID（三星★炽星魔盒 202 / 三星★魔锤 203、测试礼包 422~424）；
    ///   ② 名称是未汉化的内部代号（name_84 / ahair_43638 / package_thiefspecial1 这类纯 ASCII 标识符）——
    ///      ACT8 中文客户端拿到手里只会显示 name_84 这样的占位名，属于本地化里不存在的残留内容；
    ///   ③ 名称是韩文（脚本整份未翻译，如「크리쳐 유지 권한서 / 1등급 무색 큐브 조각」）——ACT8 汉化版没有这件道具；
    ///   ④ 脚本缺失（名字退化成文件名，且没解析出类型）。
    /// 保留少量本来就是英文品牌名的（DNF BHC / G.S.D 等含空格或点号，不会被 ② 误伤）。
    /// </summary>
    private static bool IsUnusableInAct8(WebGmItem item)
    {
        if (ExcludedItemIds.Contains(item.Id) || TestPackageIds.Contains(item.Id))
            return true;
        string name = item.Name ?? string.Empty;
        if (name.Length == 0)
            return true;
        if (string.IsNullOrEmpty(item.Type))
            return true; // 脚本读不到 / 解析不出 [stackable type]/[equipment type]：发进游戏也只是一件空壳
        foreach (char c in name)
        {
            if (c >= '\uAC00' && c <= '\uD7A3') return true; // 韩文未翻译
        }
        bool allIdentChars = true;
        foreach (char c in name)
        {
            bool ident = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_';
            if (!ident) { allIdentChars = false; break; }
        }
        return allIdentChars && !IsAllowedAsciiName(name);
    }

    /// <summary>纯 ASCII 名里确实属于 ACT8 正常道具名的白名单（英文字母品牌/人物名被误判时的兜底，目前为空）。</summary>
    private static bool IsAllowedAsciiName(string name) => name switch
    {
        _ => false,
    };

    private static readonly Encoding StrictCp936 = Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    private static readonly Encoding StrictCp949 = Encoding.GetEncoding(949, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    private static readonly Encoding LossyCp936 = Encoding.GetEncoding(936, new EncoderReplacementFallback("?"), DecoderFallback.ReplacementFallback);

    static WebGmCatalog()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    private static WebGmItem BuildOne(PvfReader reader, Dictionary<uint, string> stringList, HashSet<char> commonHanzi, uint id, string relPath, bool equipment)
    {
        string prefix = equipment ? "equipment/" : "stackable/";
        // 物品脚本里的中文原文是 GBK/CP936 字节；少数未翻译脚本（如 1~5 级有色立方体、2010 圣诞称号、宠物蛋）整份是 CP949 韩文。
        // 旧版统一按 CP936 解码：中文脚本正常，但本地化名称表在 ResolveNameToken 里被误按“CP949→CP936 转码”处理，
        // 导致 3 万件里约 2.9 万件名称乱码（如「瑙戈?裂彊」）。现改为：整份脚本按中文/韩文特征判语言，名称表按 CP936 严格解码。
        string text = string.Empty;
        try
        {
            byte[] rawBytes = reader.Read(prefix + relPath);
            if (rawBytes.Length > 0) text = DecodeScriptText(rawBytes, commonHanzi);
        }
        catch { }
        if (text.Length == 0) text = reader.ReadText(prefix + relPath);
        var item = new WebGmItem
        {
            Id = id,
            Kind = equipment ? "装备" : "道具",
            Path = prefix + relPath,
        };
        if (string.IsNullOrEmpty(text))
        {
            item.Name = Path.GetFileNameWithoutExtension(relPath);
            return item;
        }

        var tokens = PvfScriptHelpers.ItemScriptTokens(text);
        string nameToken = string.Empty;
        string typeToken = string.Empty;
        string groupToken = string.Empty;
        string setNameToken = string.Empty;
        string wantedType = equipment ? "[equipment type]" : "[stackable type]";
        int rarity = -1, grade = -1, minLevel = 0;
        for (int i = 0; i + 1 < tokens.Count; i++)
        {
            if (tokens[i] == "[name]" && nameToken.Length == 0)
                nameToken = tokens[i + 1];
            else if (tokens[i] == wantedType && typeToken.Length == 0)
                typeToken = tokens[i + 1];
            else if (tokens[i] == "[item group name]" && groupToken.Length == 0)
                groupToken = tokens[i + 1].Trim('`');
            else if (tokens[i] == "[set name]" && setNameToken.Length == 0)
                setNameToken = tokens[i + 1];
            else if (tokens[i] == "[rarity]" && rarity < 0 &&
                     int.TryParse(tokens[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int rv))
                rarity = rv;
            else if (tokens[i] == "[grade]" && grade < 0 &&
                     int.TryParse(tokens[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int gv))
                grade = gv;
            else if (tokens[i] == "[minimum level]" && minLevel == 0 &&
                     int.TryParse(tokens[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int lv))
                minLevel = lv;
        }

        // [usable job] … [/usable job] 块内为若干职业 token（`[all]` / `[swordman]` / `[gunner]` / `[at gunner]` …）
        var jobs = new List<string>(2);
        for (int i = 0; i < tokens.Count; i++)
        {
            if (tokens[i] != "[usable job]") continue;
            for (int j = i + 1; j < tokens.Count && tokens[j] != "[/usable job]"; j++)
            {
                string code = tokens[j].Trim().Trim('`').Trim('[', ']').Trim().ToLowerInvariant();
                if (code.Length > 0 && !jobs.Contains(code)) jobs.Add(code);
            }
            break;
        }
        if (equipment && jobs.Count == 0) jobs.Add("all");

        // [set item] … [/set item] 块：套装成员物品 ID 列表（脚本里每个成员都会列出整套 ID）
        var setItems = new List<uint>();
        for (int i = 0; i < tokens.Count; i++)
        {
            if (tokens[i] != "[set item]") continue;
            for (int j = i + 1; j < tokens.Count && tokens[j] != "[/set item]"; j++)
            {
                if (uint.TryParse(tokens[j], NumberStyles.Integer, CultureInfo.InvariantCulture, out uint sid) && sid > 0 && !setItems.Contains(sid))
                    setItems.Add(sid);
            }
            break;
        }

        string name = nameToken.Length > 0 ? ResolveNameToken(reader, stringList, nameToken) : string.Empty;
        item.Name = name.Length > 0 ? name : Path.GetFileNameWithoutExtension(relPath);
        item.Type = typeToken.Trim('`');
        var (kindName, className, slotName, groupName) = Classify(equipment, item.Type, groupToken, item.Name);
        item.Kind = kindName;
        item.Class = className;
        item.Slot = slotName;
        item.Group = groupName;
        item.Rarity = rarity;
        item.Grade = grade;
        item.MinLevel = minLevel;
        item.Jobs = jobs;
        if (equipment && setNameToken.Length > 0)
        {
            string rawSet = ResolveNameToken(reader, stringList, setNameToken);
            if (rawSet.Length == 0) rawSet = setNameToken.Trim('`');
            item.SetKey = setNameToken.Trim('`');
            item.SetName = NormalizeSpaces(rawSet);
            if (setItems.Count == 0) setItems.Add(id);
            else if (!setItems.Contains(id)) setItems.Add(id);
            item.SetItems = setItems;
        }

        var def = PvfScriptHelpers.ParseItemDefinition(text, stackable: !equipment);
        item.Stackable = !equipment && def.Valid;
        item.StackLimit = item.Stackable ? Math.Max(1u, def.StackLimit) : 1u;
        item.Space = def.Valid ? def.Space : 0;
        var commerce = PvfScriptHelpers.ReadItemCommerce(text);
        item.Durability = commerce.Valid ? commerce.Durability : 0u;
        return item;
    }

    /// <summary>防具材质：[item group name] 首词 cl=布甲 / lt=轻甲 / la=皮甲 / ha=重甲 / mt=板甲。</summary>
    private static readonly Dictionary<string, string> ArmorMaterials = new(StringComparer.OrdinalIgnoreCase)
    {
        ["cl"] = "布甲", ["lt"] = "轻甲", ["la"] = "皮甲", ["ha"] = "重甲", ["mt"] = "板甲",
    };

    /// <summary>武器细分：[item group name] → 武器种类。</summary>
    private static readonly Dictionary<string, string> WeaponGroups = new(StringComparer.OrdinalIgnoreCase)
    {
        ["katana"] = "太刀", ["ssword"] = "短剑", ["lswd"] = "巨剑", ["club"] = "钝器", ["beamswd"] = "光剑",
        ["twinswd"] = "双剑", ["dagger"] = "匕首", ["gauntlet"] = "臂铠", ["bglove"] = "拳套", ["knuckle"] = "手套",
        ["claw"] = "爪", ["tonfa"] = "东方棍", ["revolver"] = "左轮枪", ["automatic"] = "自动手枪", ["musket"] = "步枪",
        ["hcannon"] = "手炮", ["bowgun"] = "手弩", ["cross"] = "十字架", ["rosary"] = "念珠", ["totem"] = "图腾",
        ["scythe"] = "镰刀", ["axe"] = "战斧", ["staff"] = "法杖", ["wand"] = "手杖", ["rod"] = "魔杖",
        ["pole"] = "长棍", ["spear"] = "长矛", ["broom"] = "扫把",
    };

    /// <summary>防具部位：[equipment type] → 部位（同时作为防具的 Slot 列）。</summary>
    private static readonly Dictionary<string, string> ArmorSlots = new(StringComparer.OrdinalIgnoreCase)
    {
        ["coat"] = "上衣", ["pants"] = "下装", ["shoes"] = "鞋", ["shoulder"] = "护肩", ["waist"] = "腰带",
    };

    /// <summary>时装修饰部位：[equipment type] `[xxx avatar]` → 部位（装扮的二级分类直接用部位）。</summary>
    private static readonly Dictionary<string, string> AvatarParts = new(StringComparer.OrdinalIgnoreCase)
    {
        ["coat avatar"] = "上衣", ["pants avatar"] = "下装", ["hat avatar"] = "帽子", ["hair avatar"] = "头发",
        ["face avatar"] = "脸部", ["breast avatar"] = "胸部", ["waist avatar"] = "腰部", ["shoes avatar"] = "鞋", ["skin avatar"] = "皮肤",
    };

    /// <summary>首饰部位：[equipment type] → 三级细分。</summary>
    private static readonly Dictionary<string, string> AccessoryParts = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ring"] = "戒指", ["amulet"] = "项链", ["wrist"] = "手镯",
    };

    /// <summary>宠物装备颜色：[equipment type] → 三级细分。</summary>
    private static readonly Dictionary<string, string> ArtifactColors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["artifact red"] = "红色", ["artifact blue"] = "蓝色", ["artifact green"] = "绿色",
    };

    /// <summary>需要按名称识别的道具关键词（PVF 的 [stackable type] 过粗：etc / legacy / booster / expert town potion 里混着罐子、礼盒、契约、胜点等）。</summary>
    private static bool ContainsAny(string text, params string[] keys)
    {
        foreach (string k in keys)
            if (text.Contains(k, StringComparison.Ordinal)) return true;
        return false;
    }

    /// <summary>
    /// 三层分类（全部由脚本字段推导，只读 PVF）：
    ///   一级 Kind：装备（equipment.lst 非 avatar）/ 装扮（avatar 部位脚本）/ 道具（stackable.lst）
    ///   二级 Class：装备→武器/防具/首饰/称号/宠物/宠物装备；装扮→部位；道具→消耗品/材料/卡片/袖珍罐/魔盒/设计图/任务物品/礼包/箱子/徽章/其他
    ///   部位 Slot：仅防具（上衣/下装/鞋/护肩/腰带）
    ///   三级 Group：武器=武器种类、防具=甲种、首饰=部位、宠物装备=颜色
    /// </summary>
    private static (string Kind, string Class, string Slot, string Group) Classify(bool equipment, string typeRaw, string itemGroup, string name)
    {
        string t = typeRaw.Trim('[', ']', '`').Trim().ToLowerInvariant();
        if (equipment)
        {
            if (t.EndsWith(" avatar", StringComparison.Ordinal))
                return ("装扮", AvatarParts.TryGetValue(t, out string? part) ? part : "其他部位", string.Empty, string.Empty);
            if (ArmorSlots.TryGetValue(t, out string? slot))
            {
                string g = itemGroup.Trim().ToLowerInvariant();
                int sp = g.IndexOf(' ');
                string mat = sp > 0 ? g[..sp] : g;
                return ("装备", "防具", slot, ArmorMaterials.TryGetValue(mat, out string? material) ? material : "其他");
            }
            if (t == "weapon")
                return ("装备", "武器", string.Empty, WeaponGroups.TryGetValue(itemGroup.Trim(), out string? weapon) ? weapon : "其他");
            if (AccessoryParts.TryGetValue(t, out string? acc))
                return ("装备", "首饰", string.Empty, acc);
            if (t == "title name") return ("装备", "称号", string.Empty, string.Empty);
            if (t == "creature") return ("装备", "宠物", string.Empty, string.Empty);
            if (ArtifactColors.TryGetValue(t, out string? color)) return ("装备", "宠物装备", string.Empty, color);
            return ("装备", "其他", string.Empty, string.Empty);
        }

        string n = name ?? string.Empty;
        if (t == "recipe") return ("道具", "设计图", string.Empty, string.Empty);
        if (t is "quest" or "quest receive") return ("道具", "任务物品", string.Empty, string.Empty);
        if (t == "avatar emblem") return ("道具", "徽章", string.Empty, string.Empty);
        if (n.Contains("卡片", StringComparison.Ordinal)) return ("道具", "卡片", string.Empty, string.Empty);
        // 袖珍罐 / 魔盒（可随机开启）：PVF 里散落在 etc / legend / booster 等类型，按类型 + 名称识别（“袖珍罐碎片”归材料）
        if (t is "upgradable legacy" or "random upgradable legacy" or "random goblin upgradable legacy" or "random ss upgradable legacy")
            return ("道具", "袖珍罐/魔盒", string.Empty, string.Empty);
        if (!n.Contains("碎片", StringComparison.Ordinal) && ContainsAny(n, "袖珍罐", "袖珍灌", "魔盒"))
            return ("道具", "袖珍罐/魔盒", string.Empty, string.Empty);
        // 礼包 / 箱子：商城包裹、礼盒、宝箱、福盒、礼物盒；契约 / 点券 / 胜点 / 许可证属于功能型，放「其他」
        if (ContainsAny(n, "点券", "购物券", "胜点", "契约", "许可证"))
            return ("道具", "其他", string.Empty, string.Empty);
        if (t == "cera package" || ContainsAny(n, "礼包", "礼盒", "福包", "包裹", "宝箱", "礼物盒", "福盒", "幸运箱", "礼品", "礼盒"))
            return ("道具", "礼包/箱子", string.Empty, string.Empty);
        if (t is "material" or "material expert job") return ("道具", "材料", string.Empty, string.Empty);
        if (t is "waste" or "unlimited waste" or "expert town potion" or "booster" or "booster random" or "throw" or "disguise" or "global effect" or "feed" or "set")
            return ("道具", "消耗品", string.Empty, string.Empty);
        return ("道具", "其他", string.Empty, string.Empty);
    }

    /// <summary>压缩连续空白（套装名原表常见双空格，如「贤者的智慧  套装」→「贤者的智慧 套装」）。</summary>
    private static string NormalizeSpaces(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return string.Empty;
        return string.Join(" ", s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>
    /// 脚本整体解码：先判断整份脚本是否未翻译的 CP949 韩文脚本，是则按 CP949 读取；否则按 CP936（GBK 中文）严格解码。
    /// 说明：GBK 中文字节按 CP949 解码几乎总是“合法”且大量落到韩文音节区（如「复活币」→「릿삶귑」），
    /// 不能只看“CP949 能否解码”；这里用 .chn.str 语料统计的高频汉字命中率区分：
    /// 真中文文本命中率高（约 0.9+），韩文字节按 CP936 解出的伪汉字命中率低（约 0.3~0.4）。
    /// </summary>
    private static string DecodeScriptText(byte[] raw, HashSet<char> commonHanzi)
    {
        if (LooksLikeKoreanScript(raw, commonHanzi))
        {
            try { return StrictCp949.GetString(raw); } catch { }
        }
        try { return StrictCp936.GetString(raw); } catch { }
        try { return StrictCp949.GetString(raw); } catch { }
        return LossyCp936.GetString(raw);
    }

    private static bool LooksLikeKoreanScript(byte[] raw, HashSet<char> commonHanzi)
    {
        string s9;
        try { s9 = StrictCp949.GetString(raw); } catch { return false; }
        int hangul = 0, cjk949 = 0;
        foreach (char c in StripComments(s9))
        {
            if (c >= '\uAC00' && c <= '\uD7A3') hangul++;
            else if (c >= '\u4E00' && c <= '\u9FFF') cjk949++;
        }
        if (hangul < 4 || cjk949 > hangul / 5) return false;

        string s6;
        bool ok936 = true;
        try { s6 = StrictCp936.GetString(raw); } catch { s6 = string.Empty; ok936 = false; }
        if (!ok936) return true;
        int hanzi = 0, hit = 0;
        foreach (char c in StripComments(s6))
        {
            if (c < '\u4E00' || c > '\u9FFF') continue;
            hanzi++;
            if (commonHanzi.Contains(c)) hit++;
        }
        if (hanzi < 4) return true;
        return (double)hit / hanzi < 0.5;
    }

    /// <summary>去掉 // 行注释与 /* */ 块注释（反引号字符串内的 // 不算注释）；原版脚本注释常是未翻译的韩文，不能计入判定。</summary>
    private static string StripComments(string s)
    {
        var sb = new StringBuilder(s.Length);
        bool inTick = false;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '`') { inTick = !inTick; sb.Append(c); continue; }
            if (!inTick && c == '/' && i + 1 < s.Length && s[i + 1] == '/')
            {
                while (i < s.Length && s[i] != '\n') i++;
                sb.Append('\n');
                continue;
            }
            if (!inTick && c == '/' && i + 1 < s.Length && s[i + 1] == '*')
            {
                int e = s.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = e < 0 ? s.Length : e + 1;
                continue;
            }
            sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>从全部 .chn.str 中文表统计高频汉字（前 1500 个），作为脚本语言判定的语料。</summary>
    private static HashSet<char> BuildCommonHanzi(PvfReader reader, Dictionary<uint, string> stringList, Action<string> log)
    {
        var freq = new Dictionary<char, int>();
        foreach (var kv in stringList)
        {
            try
            {
                byte[] raw = reader.Read(kv.Value);
                if (raw.Length == 0) continue;
                string s = LossyCp936.GetString(raw);
                foreach (char c in s)
                {
                    if (c < '\u4E00' || c > '\u9FFF') continue;
                    freq.TryGetValue(c, out int n);
                    freq[c] = n + 1;
                }
            }
            catch { }
        }
        var top = new HashSet<char>(freq.OrderByDescending(kv => kv.Value).Take(1500).Select(kv => kv.Key));
        log($"[webgm] 中文语料字频: 不同汉字 {freq.Count}，取高频 {top.Count} 个用于脚本语言判定");
        return top;
    }

    /// <summary>本地化表值（.chn.str 行内 > 之后的原始字节）解码：中文表是 CP936 字节，严格 CP936 优先，失败再退 CP949 / 替换解码。</summary>
    private static string DecodeTableValue(ReadOnlySpan<byte> slice)
    {
        if (slice.IsEmpty) return string.Empty;
        try { return StrictCp936.GetString(slice).Trim(); } catch { }
        try { return StrictCp949.GetString(slice).Trim(); } catch { }
        return LossyCp936.GetString(slice).Trim();
    }

    /// <summary>解析 [name] 值：支持本地化引用 &lt;4::key&gt;（走 string.lst + 客户端词条包）与普通 `文本`。</summary>
    private static string ResolveNameToken(PvfReader reader, Dictionary<uint, string> stringList, string token)
    {
        if (token.Length >= 2 && token[0] == '`' && token[^1] == '`')
            token = token[1..^1];
        if (token.Length > 4 && token[0] == '<' && token[^1] == '>')
        {
            int sep = token.IndexOf("::", StringComparison.Ordinal);
            if (sep <= 1) return string.Empty;
            if (!uint.TryParse(token[1..sep], out uint id)) return string.Empty;
            string key = token[(sep + 2)..^1];
            if (!stringList.TryGetValue(id, out string? path)) return string.Empty;
            if (reader.StringPack is { Enabled: true } sp && sp.TryLookup(path, key, out string localized) && localized.Length > 0)
                return localized;
            // 词条包不可用/未收录时退回 PVF 原文字节（按文件解析一次并缓存，不能逐件扫描大文件）
            if (LookupRawNameTable(reader, path).TryGetValue(key, out string rawName))
                return rawName;
            return string.Empty;
        }
        // 普通 `文本`：BuildOne 已按 CP936 解码原文，直接返回
        return token;
    }

    private static readonly Dictionary<string, Dictionary<string, string>> RawNameTables = new(StringComparer.OrdinalIgnoreCase);

    private static Dictionary<string, string> LookupRawNameTable(PvfReader reader, string path)
    {
        if (RawNameTables.TryGetValue(path, out var cached)) return cached;
        var table = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            byte[] raw = reader.Read(path);
            int begin = 0;
            while (begin < raw.Length)
            {
                int end = begin;
                while (end < raw.Length && raw[end] != (byte)'\r' && raw[end] != (byte)'\n') end++;
                if (end > begin)
                {
                    int gt = -1;
                    for (int i = begin; i < end; i++) { if (raw[i] == (byte)'>') { gt = i; break; } }
                    if (gt > begin && gt + 1 <= end)
                    {
                        string k = System.Text.Encoding.ASCII.GetString(raw, begin, gt - begin);
                        ReadOnlySpan<byte> slice = raw.AsSpan(gt + 1, end - gt - 1);
                        // .chn.str 的值为 CP936（GBK）中文原文；旧版误走 ClientStringPack.TranscodePvfOriginal（假设 CP949 韩文再转 936），
                        // 大量 GBK 中文被 CP949“成功”解码后丢失字节变成 ???/乱码汉字 => 这里按 CP936 严格解码。
                        string v = DecodeTableValue(slice);
                        if (k.Length > 0 && v.Length > 0) table[k] = v;
                    }
                }
                begin = end + 1;
            }
        }
        catch { /* 读取失败返回空表 */ }
        RawNameTables[path] = table;
        return table;
    }
}
