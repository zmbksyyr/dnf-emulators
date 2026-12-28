using System.Globalization;
using System.Text;

namespace Citris60.Server;

/// <summary>
/// 2026-12-22 s163 稀有装扮兑换券（2681594）「游戏内商城原生兑换」规则与目录：
///   ACT8 客户端没有 ACT12 的 [avatar gift] 装扮兑换券支付方式（DNF_rebuilt.exe 无该 token），
///   但 [avatar] 直售装扮在点券结算窗口原生带「请选择属性 / 请选择使用期限」下拉框。
///   因此把 ACT8 PVF 实有的 grade=3 稀有装扮上架到 etc/newcashshop.etc 的 [avatar] 段
///   （goods 470000..470191，64 件×3 期限，equ [avatar type select] 价格已清零）：
///     玩家在 商城 → 装扮 选中稀有装扮 → 选属性/期限 → 购买（CMD67，option=属性序号，period=期限序号）；
///     服务端 CashShopHandlers.purchaseCashSelection 对这些物品不走点券，改为校验并消耗 1 张 2681594 兑换券
///     （属性序号直接写 Durability，与 ACT12 CashShopHandlers 发装扮时同一口径）。
///   不依赖内辅 act8qol（无内辅权限的账号同样可用）。
///   商城上架物品（64 件）：
///     鬼剑士 4 套：稀有克隆装扮 / 冥域天空·深渊骑士（天1 头盔名）/ 苍穹之翼·暗黑至尊魅影 / 苍穹之翼·黄金至尊魅影；
///     格斗家 / 神枪手 / 魔法师 / 圣职者：稀有克隆装扮（8 部位）。
///   女神枪手（job5）ACT8 无物品；暗夜使者（job6）物品无中文名且非本版本职业，不上架。
/// </summary>
public static class QolRareVoucherRules
{
    public const uint VoucherId = 2681594;
    public const int PartsPerSet = 8;

    // 2026-12-22 s167c：商城卡片要显示「原名（兑换券×1）」但买进背包必须仍是原名。
    // 做法：64 件稀有装扮各借用一个 equipment.lst 里已存在、但不曾被商城售卖的空闲占位装扮 id 当「展示专用 id」
    // （s167c 实测：往 equipment.lst 追加的全新 id 会被客户端装扮列表过滤掉，复用原有 id 才能显示）。
    // PVF 侧：这 64 个占位 id 的 equ 被覆盖成对应稀有装扮的拷贝，[name] 指向 name_s<真实id>（原名+（兑换券×1）），
    // 克隆装扮的展示拷贝另去掉了 [clear avatar] 1（否则客户端装扮列表不显示）；etc/newcashshop.etc 的
    // goods 470000..470191 的 item 列已改指展示 id。购买结算时 ToRealShopItem 映射回真实 id 再发放（背包原名）。
    private static readonly Dictionary<uint, uint> s_displayToReal = new()
    {
        [39214] = 39174, [39215] = 39173, [39216] = 39085, [39217] = 42601, [39636] = 39599, [39637] = 39598,
        [39638] = 39524, [39639] = 42603, [39977] = 39951, [39978] = 39950, [39979] = 39869, [39980] = 42605,
        [40384] = 40338, [40385] = 40337, [40386] = 40265, [40387] = 42607, [40860] = 40820, [40861] = 40819,
        [40862] = 40734, [40863] = 42609, [41255] = 41218, [41256] = 41217, [41257] = 41133, [41258] = 42611,
        [41568] = 41541, [41569] = 41540, [41570] = 41468, [41571] = 42613, [42029] = 41992, [42030] = 41991,
        [42031] = 41909, [42032] = 42615, [43210] = 46601, [43639] = 46603, [43976] = 46605, [44387] = 46607,
        [44870] = 46609, [45263] = 46611, [45569] = 46613, [46045] = 46615, [47215] = 50601, [47634] = 50603,
        [47974] = 50605, [48385] = 50607, [48859] = 50609, [49253] = 50611, [49566] = 50613, [50032] = 50615,
        [51205] = 54601, [51595] = 54603, [51947] = 54605, [52382] = 54607, [52821] = 54609, [53215] = 54611,
        [53565] = 54613, [54009] = 54615, [55149] = 58601, [55529] = 58603, [55920] = 58605, [56330] = 58607,
        [56750] = 58609, [57143] = 58611, [57517] = 58613, [57942] = 58615,
    };

    private static readonly object s_rareShopLock = new();
    private static HashSet<uint>? s_rareShopItems;

    public static bool IsDisplayShopItem(uint itemId) => s_displayToReal.ContainsKey(itemId);

    /// <summary>商城展示 id → 真实稀有装扮 id；非展示 id 原样返回。</summary>
    public static uint ToRealShopItem(uint itemId)
        => s_displayToReal.TryGetValue(itemId, out uint real) ? real : itemId;

    /// <summary>该物品是否为商城上架的稀有装扮（含展示 id 与真实 id）。</summary>
    public static bool IsRareShopItem(uint itemId)
    {
        if (IsDisplayShopItem(itemId)) return true;
        if (s_rareShopItems is null)
        {
            lock (s_rareShopLock)
            {
                if (s_rareShopItems is null)
                {
                    var set = new HashSet<uint>();
                    for (int job = 0; job <= 6; job++)
                        foreach (SetDef def in Sets(job))
                            foreach (uint it in def.Items)
                                set.Add(it);
                    s_rareShopItems = set;
                }
            }
        }
        return s_rareShopItems.Contains(itemId);
    }

    /// <summary>部位中文名（0..7 = 帽 / 发 / 脸 / 胸 / 上衣 / 下装 / 腰带 / 鞋）。</summary>
    public static readonly string[] PartLabels = ["帽子", "头发", "脸部", "胸部", "上衣", "下装", "腰带", "鞋"];

    public sealed class SetDef
    {
        public string Name = string.Empty;
        public uint[] Items = [];
    }

    public sealed class Entry
    {
        public int Index;
        public int SetIndex;
        public int PartIndex;
        public uint ItemId;
        public string SetName = string.Empty;
        public string Name = string.Empty;
        public List<string> Options = [];
    }

    public sealed class Catalog
    {
        public List<string> SetNames = [];
        public List<Entry> Entries = [];
    }

    /// <summary>按基础职业(job)给出可兑换的稀有装扮套装表（ACT8 PVF equipment.lst 实有 id）。</summary>
    public static SetDef[] Sets(int job) => job switch
    {
        0 =>
        [
            new SetDef { Name = "稀有克隆装扮", Items = [42601, 42603, 42605, 42607, 42609, 42611, 42613, 42615] },
            new SetDef { Name = "冥域天空·深渊骑士", Items = [39085, 39524, 39869, 40265, 40734, 41133, 41468, 41909] },
            new SetDef { Name = "苍穹之翼·暗黑至尊魅影", Items = [39173, 39598, 39950, 40337, 40819, 41217, 41540, 41991] },
            new SetDef { Name = "苍穹之翼·黄金至尊魅影", Items = [39174, 39599, 39951, 40338, 40820, 41218, 41541, 41992] },
        ],
        1 => [new SetDef { Name = "稀有克隆装扮", Items = [46601, 46603, 46605, 46607, 46609, 46611, 46613, 46615] }],
        2 => [new SetDef { Name = "稀有克隆装扮", Items = [50601, 50603, 50605, 50607, 50609, 50611, 50613, 50615] }],
        3 => [new SetDef { Name = "稀有克隆装扮", Items = [54601, 54603, 54605, 54607, 54609, 54611, 54613, 54615] }],
        4 => [new SetDef { Name = "稀有克隆装扮", Items = [58601, 58603, 58605, 58607, 58609, 58611, 58613, 58615] }],
        6 => [new SetDef { Name = "稀有克隆装扮", Items = [1810001, 1810003, 1810005, 1810007, 1810009, 1810011, 1810013, 1810015] }],
        _ => [],
    };

    private static readonly object s_lock = new();
    private static PvfReader? s_pvf;
    private static Catalog?[]? s_catalogs;
    private static Dictionary<string, string>? s_names;      // 装备/物品名（string.lst 表 3 equipment / 表 4 etc）
    private static Dictionary<string, string>? s_skillStr;   // 技能名（string.lst 表 12 skill.chn.str）

    private static readonly string[] SkillListPaths =
    [
        "swordmanskill.lst", "fighterskill.lst", "gunnerskill.lst",
        "mageskill.lst", "priestskill.lst", "atgunnerskill.lst", "thiefskill.lst",
    ];

    /// <summary>取某基础职业的兑换目录（按 PVF 实例缓存；名称取 equipment/equipment.chn.str，属性取 equ 的 [avatar select ability]）。</summary>
    public static Catalog? Get(PvfReader? pvf, int job)
    {
        if (pvf is null || job < 0 || job > 6) return null;
        lock (s_lock)
        {
            if (!ReferenceEquals(s_pvf, pvf) || s_catalogs is null)
            {
                s_pvf = pvf;
                s_catalogs = new Catalog?[7];
                s_names = null;
                s_skillStr = null;
            }
            s_catalogs[job] ??= Build(pvf, job);
            return s_catalogs[job];
        }
    }

    private static Dictionary<string, string> LoadChnTable(PvfReader pvf, string rel, int tableId, Dictionary<uint, string> stringList)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            if (!stringList.TryGetValue((uint)tableId, out string? srel) || string.IsNullOrEmpty(srel)) return map;
            string norm = srel.Replace('\\', '/').TrimStart('/');
            if (!norm.Contains('/')) norm = rel + "/" + norm;
            byte[] raw = pvf.Read(norm);
            if (raw.Length == 0) return map;
            string whole = Encoding.GetEncoding(936).GetString(raw);
            foreach (string line in whole.Split('\n'))
            {
                string s = line.TrimEnd('\r', ' ', '\t');
                int gt = s.IndexOf('>');
                if (gt > 0) map[s[..gt].Trim()] = s[(gt + 1)..].Trim();
            }
        }
        catch { }
        return map;
    }

    private static void EnsureNames(PvfReader pvf)
    {
        if (s_names is not null && s_skillStr is not null) return;
        Dictionary<uint, string> stringList;
        try { stringList = PvfScriptHelpers.ParseItemList(pvf.ReadText("string.lst")); }
        catch { stringList = []; }
        s_names = LoadChnTable(pvf, "equipment", 3, stringList);
        foreach (var kv in LoadChnTable(pvf, "etc", 4, stringList)) s_names.TryAdd(kv.Key, kv.Value);
        s_skillStr = LoadChnTable(pvf, "skill", 12, stringList);
    }

    private static string TokenKey(string token)
    {
        if (token.Length > 4 && token[0] == '<' && token[^1] == '>')
        {
            int sep = token.IndexOf("::", StringComparison.Ordinal);
            if (sep > 1) return token[(sep + 2)..^1];
        }
        return string.Empty;
    }

    private static string ResolveName(PvfReader pvf, string equText, string fallback)
    {
        EnsureNames(pvf);
        List<string> tokens = PvfScriptHelpers.ItemScriptTokens(equText);
        string token = string.Empty;
        for (int i = 0; i + 1 < tokens.Count; i++)
        {
            if (tokens[i] == "[name]") { token = tokens[i + 1]; break; }
        }
        if (token.Length >= 2 && token[0] == '`' && token[^1] == '`')
        {
            string lit = token[1..^1].Trim();
            if (lit.Length > 0) return lit;
        }
        string key = TokenKey(token);
        if (key.Length > 0 && s_names is not null && s_names.TryGetValue(key, out string? value) && value.Length > 0)
            return value;
        return fallback;
    }

    /// <summary>按装备相对路径（equipment/&lt;relPath&gt;）解析中文名；s181 时装分解列表用。</summary>
    public static string ResolveItemName(PvfReader pvf, string relPath, string fallback)
    {
        lock (s_lock)
        {
            EnsureNames(pvf);
            string text = pvf.ReadText("equipment/" + relPath);
            return ResolveName(pvf, text, fallback);
        }
    }

    /// <summary>建该基础职业的「技能序号 → 技能中文名」表（skill/&lt;job&gt;skill.lst 首列序号 + .skl [name] &lt;12::key&gt; → skill.chn.str）。</summary>
    private static Dictionary<int, string> LoadSkillMap(PvfReader pvf, int job)
    {
        var map = new Dictionary<int, string>();
        EnsureNames(pvf);
        if (s_skillStr is null || job < 0 || job >= SkillListPaths.Length) return map;
        try
        {
            string lst = pvf.ReadText("skill/" + SkillListPaths[job]);
            foreach (string raw in lst.Split('\n'))
            {
                string line = raw.TrimEnd('\r');
                string trimmed = line.Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith("//", StringComparison.Ordinal)) continue;
                string[] parts = line.Split('\t');
                if (parts.Length < 2 || !int.TryParse(parts[0].Trim(), out int idx)) continue;
                string rel = parts[1].Trim().Trim('`').Replace('\\', '/').ToLowerInvariant();
                if (rel.Length == 0) continue;
                string text = pvf.ReadText("skill/" + rel);
                if (text.Length == 0) continue;
                List<string> tokens = PvfScriptHelpers.ItemScriptTokens(text);
                for (int i = 0; i + 1 < tokens.Count; i++)
                {
                    if (tokens[i] != "[name]") continue;
                    string key = TokenKey(tokens[i + 1]);
                    if (key.Length > 0 && s_skillStr.TryGetValue(key, out string? nm) && nm.Length > 0)
                        map[idx] = nm;
                    break;
                }
            }
        }
        catch { }
        return map;
    }

    private static Catalog Build(PvfReader pvf, int job)
    {
        var cat = new Catalog();
        SetDef[] sets = Sets(job);
        if (sets.Length == 0) return cat;

        Dictionary<uint, string> equipList;
        try { equipList = PvfScriptHelpers.ParseItemList(pvf.ReadText("equipment/equipment.lst")); }
        catch { equipList = []; }

        Dictionary<int, string>? skillMap = null;
        int index = 0;
        for (int s = 0; s < sets.Length; s++)
        {
            SetDef def = sets[s];
            cat.SetNames.Add(def.Name);
            for (int p = 0; p < PartsPerSet && p < def.Items.Length; p++)
            {
                uint id = def.Items[p];
                string name = string.Empty;
                var options = new List<string>();
                try
                {
                    if (equipList.TryGetValue(id, out string? path))
                    {
                        string text = pvf.ReadText("equipment/" + path);
                        if (text.Length > 0)
                        {
                            name = ResolveName(pvf, text, string.Empty);
                            options = AvatarOptionGateRules.ReadAbilityLabels(text);
                        }
                    }
                }
                catch { }
                if (name.Length == 0)
                    name = def.Name + "·" + (p < PartLabels.Length ? PartLabels[p] : ("部位" + p));
                // 上衣的 [avatar select ability] 是 [SKILL_LEVEL] 列表（原样读出来是「技能39」），换成真实技能名（如「武器节制 +1」）
                for (int k = 0; k < options.Count; k++)
                {
                    string o = options[k];
                    if (o.Length > 2 && o.StartsWith("技能", StringComparison.Ordinal) &&
                        int.TryParse(o[2..], out int skillIdx))
                    {
                        skillMap ??= LoadSkillMap(pvf, job);
                        if (skillMap.TryGetValue(skillIdx, out string? sn) && sn.Length > 0)
                            options[k] = sn + " +1";
                    }
                }
                cat.Entries.Add(new Entry
                {
                    Index = index++,
                    SetIndex = s,
                    PartIndex = p,
                    ItemId = id,
                    SetName = def.Name,
                    Name = name,
                    Options = options,
                });
            }
        }
        return cat;
    }
}