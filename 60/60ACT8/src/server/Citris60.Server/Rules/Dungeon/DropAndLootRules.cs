using System.Globalization;
using System.Security.Cryptography;

namespace Citris60.Server;

/// <summary>
/// 闭区间均匀整数随机数与装备品级种子内部辅助工具（严格对齐 C++ std::uniform_int_distribution 与 item_quality.h）。
/// </summary>
internal static class DungeonRandom
{
    public static int NextInt32Inclusive(Random rng, int minInclusive, int maxInclusive) =>
        (int)rng.NextInt64(minInclusive, (long)maxInclusive + 1L);

    public static uint NextUInt32Inclusive(Random rng, uint minInclusive, uint maxInclusive) =>
        (uint)rng.NextInt64(minInclusive, (long)maxInclusive + 1L);

    public static ulong NextUInt64Inclusive(Random rng, ulong minInclusive, ulong maxInclusive)
    {
        if (minInclusive >= maxInclusive)
            return minInclusive;
        ulong range = maxInclusive - minInclusive;
        if (range < (ulong)long.MaxValue)
            return minInclusive + (ulong)rng.NextInt64(0L, (long)(range + 1UL));

        // 64 位全空间无偏拒绝采样
        Span<byte> buf = stackalloc byte[8];
        if (range == ulong.MaxValue)
        {
            rng.NextBytes(buf);
            return BinaryHelpers.RdU64(buf);
        }
        ulong limit = ulong.MaxValue - (ulong.MaxValue % (range + 1UL));
        while (true)
        {
            rng.NextBytes(buf);
            ulong sample = BinaryHelpers.RdU64(buf);
            if (sample < limit)
                return minInclusive + (sample % (range + 1UL));
        }
    }

    /// <summary>
    /// 对应 C++ item_quality.h: NewEquipmentQualitySeed()，生成 [0, INT32_MAX] 的 31 位品级种子。
    /// </summary>
    public static int NewEquipmentQualitySeed() =>
        (int)Random.Shared.NextInt64(0L, (long)int.MaxValue + 1L);
}

/// <summary>
/// 权重掉落候选项（对应 drop_rules.h: DropChoice）。
/// </summary>
public struct DropChoice
{
    public uint Item;
    public uint Weight;

    public DropChoice(uint item = 0, uint weight = 0)
    {
        Item = item;
        Weight = weight;
    }
}

/// <summary>
/// 怪物与建筑掉落概率表（对应 drop_rules.h: DropRateTable）。
/// </summary>
public sealed class DropRateTable
{
    public sealed class Band
    {
        public uint Min { get; set; }
        public uint Max { get; set; }
        public double[] Chance { get; set; } = new double[5];
    }

    public List<Band> Bands { get; } = [];
    public double[,] Rarity { get; } = new double[4, 6];
    public double[,] Party { get; } = new double[5, 4];
    public double[,] Difficulty { get; } = new double[5, 4];
    public double[,] Kind { get; } = new double[5, 4];
    public SortedDictionary<uint, (uint Minus, uint Plus)> LevelRange { get; } = new();
    public double Ratio { get; set; } = 1.0;

    public bool Load(string text, bool isObject)
    {
        Bands.Clear();
        LevelRange.Clear();

        var sections = DropRules.ReadDropSections(text);
        var bands = DropRules.DropNumbers(sections, "[drop prob]");
        var rarity = DropRules.DropNumbers(sections, "[basis of rarity dicision]");
        var party = DropRules.DropNumbers(sections, "[party member drop bonusrate]");
        var difficulty = DropRules.DropNumbers(sections, "[dungeon difficulty drop bonusrate]");
        var kind = DropRules.DropNumbers(sections, "[monster type drop bonusrate]");
        var ranges = DropRules.DropNumbers(sections, "[item drop ref table]");

        if (bands.Count == 0 || (bands.Count % 7) != 0 || rarity.Count != 24 ||
            (!isObject && party.Count != 20) || difficulty.Count != 20 || kind.Count != 20 || (ranges.Count % 3) != 0)
        {
            return false;
        }

        for (int i = 0; i < bands.Count; i += 7)
        {
            var band = new Band
            {
                Min = (uint)bands[i],
                Max = (uint)bands[i + 1],
            };
            for (int j = 0; j < 5; j++)
                band.Chance[j] = bands[i + j + 2];
            Bands.Add(band);
        }

        for (int i = 0; i < 24; i++)
            Rarity[i / 6, i % 6] = rarity[i];

        for (int i = 0; i < 20; i++)
        {
            Party[i / 4, i % 4] = isObject ? 1.0 : party[i];
            Difficulty[i / 4, i % 4] = difficulty[i];
            Kind[i / 4, i % 4] = kind[i];
        }

        for (int i = 0; i < ranges.Count; i += 3)
            LevelRange[(uint)ranges[i]] = ((uint)ranges[i + 1], (uint)ranges[i + 2]);

        return true;
    }

    public double Chance(uint category, uint dungeonLevel, uint kind, uint difficulty, uint party)
    {
        if (category >= 5 || kind >= 4 || difficulty >= 4 || party < 1 || party > 4)
            return 0.0;

        foreach (var band in Bands)
        {
            if (dungeonLevel >= band.Min && dungeonLevel <= band.Max)
            {
                return Math.Floor(band.Chance[category] * Ratio + 0.5) *
                       Kind[category, kind] *
                       Difficulty[category, difficulty] *
                       Party[category, party - 1];
            }
        }
        return 0.0;
    }
}

/// <summary>
/// 单件生成的掉落物（对应 drop_rules.h: GeneratedDrop）。
/// 注意 QualitySeed 默认值为 -1，0 为合法品级种子。
/// </summary>
public sealed class GeneratedDrop
{
    public uint ItemId { get; set; }
    public uint AddInfo { get; set; } = 1;
    public ushort Durability { get; set; }
    public byte Upgrade { get; set; }
    public ushort UpgradeValue { get; set; }
    public string Source { get; set; } = string.Empty;
    public bool Sealed { get; set; }
    public int QualitySeed { get; set; } = -1;

    public uint AdditionalInfo() => QualitySeed >= 0 ? (uint)QualitySeed : AddInfo;

    public GeneratedDrop Clone() => (GeneratedDrop)MemberwiseClone();
}

/// <summary>
/// 绑定在可破坏建筑/被动对象上的预生成掉落项（对应 drop_rules.h: BoundObjectDrop）。
/// </summary>
public sealed class BoundObjectDrop
{
    public byte Binding { get; set; }
    public ushort Uid { get; set; }
    public GeneratedDrop Item { get; set; } = new();

    public BoundObjectDrop Clone() => new()
    {
        Binding = Binding,
        Uid = Uid,
        Item = Item.Clone(),
    };
}

/// <summary>
/// 可破坏建筑触发刷出的隐藏怪物（对应 drop_rules.h: BuildingMonster）。
/// </summary>
public struct BuildingMonster
{
    public byte ObjectIndex;
    public ushort TemplateId;
    public byte Level;

    public BuildingMonster(byte objectIndex = 0, ushort templateId = 0, byte level = 0)
    {
        ObjectIndex = objectIndex;
        TemplateId = templateId;
        Level = level;
    }
}

/// <summary>
/// 怪物、建筑、世界掉落与独立掉落核心引擎（对应 drop_rules.h: DropRules）。
/// </summary>
public sealed class DropRules
{
    public sealed class Item
    {
        public uint Id { get; set; }
        public uint Grade { get; set; }
        public uint Rarity { get; set; }
        public uint Weight { get; set; }
        public bool Stackable { get; set; }
        public bool Recipe { get; set; }
        public bool Artifact { get; set; }
        public ushort Durability { get; set; }
        public bool CharacterEquipment { get; set; }
        public bool Sealed { get; set; }
        public long AbsoluteExpiry { get; set; }
        /// <summary>s258：PVF [minimum level]（装备最低穿戴等级），供活动 43 随机 1~60 级装备池过滤。</summary>
        public uint MinLevel { get; set; }
    }

    public sealed class WorldRow
    {
        public uint Chance { get; set; }
        public ulong Total { get; set; }
        public List<DropChoice> Choices { get; } = [];
    }

    public double EventDropRatio { get; set; } = 1.0;
    public DropRateTable Monster { get; } = new();
    public DropRateTable Object { get; } = new();
    public SortedDictionary<uint, Item> Items { get; } = new();
    public Dictionary<uint, (uint Base, uint Spread)> Gold { get; } = new();
    public Dictionary<uint, WorldRow> World { get; } = new();

    [ThreadStatic]
    private static uint s_currentDropLevel;

    /// <summary>
    /// 按副本/怪物等级与金币基准表计算金币袋（1199）动态掉落金额（基准金币的 3x~5x，保底 >= 50）。
    /// </summary>
    public uint RollGoldBundleAmount(uint level, Random? rng = null)
    {
        var r = rng ?? System.Random.Shared;
        uint effectiveLevel = level != 0 ? level : (s_currentDropLevel != 0 ? s_currentDropLevel : 1u);
        uint baseGold = 0;
        if (Gold.TryGetValue(effectiveLevel, out var exactGold))
        {
            baseGold = exactGold.Base;
        }
        else if (Gold.Count > 0)
        {
            uint bestDiff = uint.MaxValue;
            foreach (var kv in Gold)
            {
                uint diff = kv.Key >= effectiveLevel ? kv.Key - effectiveLevel : effectiveLevel - kv.Key;
                if (diff < bestDiff)
                {
                    bestDiff = diff;
                    baseGold = kv.Value.Base;
                }
            }
        }

        if (baseGold == 0)
            baseGold = Math.Max(15u, effectiveLevel * 15u);

        ulong amount = (ulong)baseGold * DungeonRandom.NextUInt32Inclusive(r, 300, 500) / 100UL;
        return (uint)Math.Clamp(amount, 50UL, (ulong)int.MaxValue);
    }

    public static Dictionary<string, List<string>> ReadDropSections(string text)
    {
        var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        string section = string.Empty;
        foreach (string token in PvfScriptHelpers.ItemScriptTokens(text))
        {
            if (section == "[independent drop]" && (token == "[list]" || token == "[/list]"))
            {
                if (!result.TryGetValue(section, out var indepList))
                {
                    indepList = [];
                    result[section] = indepList;
                }
                indepList.Add($"`{token}`");
                continue;
            }
            if (token.Length > 0 && token[0] == '[')
            {
                section = token.Length > 1 && token[1] != '/' ? token : string.Empty;
            }
            else if (section.Length > 0)
            {
                if (!result.TryGetValue(section, out var list))
                {
                    list = [];
                    result[section] = list;
                }
                list.Add(token);
            }
        }
        return result;
    }

    public static bool DropNumber(string token, out double value)
    {
        value = 0.0;
        if (string.IsNullOrWhiteSpace(token))
            return false;
        return double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
               double.IsFinite(value);
    }

    public static List<double> DropNumbers(IReadOnlyDictionary<string, List<string>> sections, string tag)
    {
        if (!sections.TryGetValue(tag, out var tokens))
            return [];
        var result = new List<double>(tokens.Count);
        foreach (string token in tokens)
        {
            if (!DropNumber(token, out double value))
                return [];
            result.Add(value);
        }
        return result;
    }

    public static List<DropChoice> DropChoices(IReadOnlyList<double> values, int offset = 0)
    {
        var result = new List<DropChoice>();
        if (offset < 0 || offset > values.Count || ((values.Count - offset) % 2) != 0)
            return result;

        for (int i = offset; i + 1 < values.Count; i += 2)
        {
            if (values[i] >= 0 && values[i] <= uint.MaxValue &&
                values[i + 1] >= 0 && values[i + 1] <= uint.MaxValue)
            {
                result.Add(new DropChoice((uint)values[i], (uint)values[i + 1]));
            }
        }
        return result;
    }

    public static uint SelectDrop(IReadOnlyList<DropChoice> choices, ulong roll)
    {
        ulong cumulative = 0;
        for (int i = 0; i < choices.Count; i++)
        {
            cumulative += choices[i].Weight;
            if (roll < cumulative)
                return choices[i].Item;
        }
        return uint.MaxValue;
    }

    public static List<uint> SelectTowerDrops(IReadOnlyList<DropChoice> choices, bool apc, Random? random = null)
    {
        var rng = random ?? System.Random.Shared;
        var items = new List<uint>();
        if (apc)
        {
            for (int i = 0; i < choices.Count; i++)
            {
                var choice = choices[i];
                uint sampled = DungeonRandom.NextUInt32Inclusive(rng, 0, 9999);
                if (choice.Weight > sampled && choice.Item != 0 && choice.Item != uint.MaxValue)
                    items.Add(choice.Item);
            }
        }
        else
        {
            uint sampled = DungeonRandom.NextUInt32Inclusive(rng, 0, 9999);
            uint item = SelectDrop(choices, sampled);
            if (item != 0 && item != uint.MaxValue)
                items.Add(item);
        }
        return items;
    }

    public static uint SelectGeneratedDrop(IReadOnlyList<DropChoice> choices, ulong roll)
    {
        ulong cumulative = 0;
        for (int i = 0; i < choices.Count; i++)
        {
            if (choices[i].Weight == 0)
                continue;
            cumulative += choices[i].Weight;
            if (roll <= cumulative)
                return choices[i].Item;
        }
        return uint.MaxValue;
    }

    public bool Load(PvfReader pvf)
    {
        Items.Clear();
        Gold.Clear();
        World.Clear();

        if (!Monster.Load(pvf.ReadText("etc/itemdropinfo_monseter.etc"), false) ||
            !Object.Load(pvf.ReadText("etc/itemdropinfo_object.etc"), true))
        {
            return false;
        }

        var gold = DropNumbers(ReadDropSections(pvf.ReadText("etc/itemdropinfo_common.etc")), "[gold drop ref table]");
        for (int i = 0; i + 2 < gold.Count; i += 3)
            Gold[(uint)gold[i]] = ((uint)gold[i + 1], (uint)gold[i + 2]);

        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        ReadOnlySpan<string> directories = ["stackable", "equipment"];
        // s214：逐条解析 stackable/equipment 定义（约 2.1 万条，串行约 0.9s）改为并行解析、按原顺序合并（重复 id 仍首见优先）。
        var entries = new List<(bool Stackable, uint Id, string Path)>(23000);
        foreach (string directory in directories)
        {
            bool stackable = directory == "stackable";
            foreach (var entry in PvfScriptHelpers.ParseItemList(pvf.ReadText($"{directory}/{directory}.lst")))
                entries.Add((stackable, entry.Key, $"{directory}/{entry.Value}"));
        }

        var loaded = new Item?[entries.Count];
        Parallel.For(0, entries.Count, i =>
        {
            (bool stackable, uint id, string path) = entries[i];
            string text = pvf.ReadText(path);
            var sections = ReadDropSections(text);
            var definition = PvfScriptHelpers.ParseItemDefinition(text, stackable);
            if (!definition.Valid)
                return;

            // 过滤固定截止时间（[expiration date]）已过期的历史活动道具（如 7595 闪亮的灵魂、7600 等 2009 活动道具），
            // 避免地下城掉落后在拾取阶段被 NormalizeStackExpiry 判定已过期而无法入包。
            long absoluteExpiry = 0;
            if (ItemExpiryRules.ReadItemExpiry(text, out ItemExpiryRule expiry) && expiry.Absolute > 0)
            {
                if (expiry.Absolute <= now)
                    return;
                absoluteExpiry = expiry.Absolute;
            }

            uint ReadNumber(string tag, uint fallback)
            {
                var values = DropNumbers(sections, tag);
                return values.Count == 0 || values[0] < 0 || values[0] > uint.MaxValue
                    ? fallback
                    : (uint)values[0];
            }

            var item = new Item
            {
                Id = id,
                Stackable = stackable,
                CharacterEquipment = !stackable && definition.Space == 0 && definition.Begin == 9,
                Sealed = !stackable &&
                         sections.TryGetValue("[attach type]", out var attach) &&
                         attach.Count > 0 &&
                         attach[0] is "`[sealing]`" or "`[sealing trade]`",
                Grade = ReadNumber("[grade]", 0),
                Rarity = ReadNumber("[rarity]", 0),
                Weight = ReadNumber("[creation rate]", 0),
                MinLevel = ReadNumber("[minimum level]", 0),
                Durability = (ushort)Math.Min(ReadNumber("[durability]", 0), ushort.MaxValue),
                AbsoluteExpiry = absoluteExpiry,
            };

            if (sections.TryGetValue(stackable ? "[stackable type]" : "[equipment type]", out var typeTokens) &&
                typeTokens.Count > 0)
            {
                item.Recipe = typeTokens[0] == "`[recipe]`";
                item.Artifact = !stackable && definition.Space == 7 && definition.Begin == 140;
            }

            loaded[i] = item;
        });
        for (int i = 0; i < loaded.Length; i++)
        {
            if (loaded[i] is { } item)
                Items.TryAdd(item.Id, item);
        }

        var world = DropNumbers(ReadDropSections(pvf.ReadText("etc/worlddrop.etc")), "[world drop]");
        for (int i = 0; i + 1 < world.Count;)
        {
            uint level = (uint)world[i++];
            var row = new WorldRow
            {
                Chance = (uint)world[i++],
            };
            while (i < world.Count && world[i] != -1.0)
            {
                if (i + 1 == world.Count)
                    return false;
                uint itemId = (uint)world[i];
                uint weight = (uint)world[i + 1];
                i += 2;
                // 剔除已过期或未定义的无效世界掉落项，避免挤占掉落权重或产出不可拾取物品。
                if (!Items.ContainsKey(itemId))
                    continue;
                var choice = new DropChoice(itemId, weight);
                row.Choices.Add(choice);
                row.Total += choice.Weight;
            }
            if (i == world.Count)
                return false;
            i++;
            if (row.Total > uint.MaxValue)
                return false;
            row.Chance = (uint)row.Total;
            World[level] = row;
        }

        return Items.Count > 0 && Gold.Count > 0;
    }

    public bool Buildings(
        IReadOnlyDictionary<string, List<string>> map,
        IReadOnlyDictionary<string, List<string>> dungeon,
        uint level,
        uint difficulty,
        Random rng,
        List<BoundObjectDrop> output,
        List<BuildingMonster>? monsters = null,
        List<BuildingHellChoice>? hell = null)
    {
        var pools = new List<(int Level, List<DropChoice> Choices)>();
        var values = DropNumbers(dungeon, "[special passive object item]");
        for (int i = 0; i < values.Count;)
        {
            if (values.Count - i < 3)
                return false;
            double count = values[i + 2];
            if (count < 0 || count > (values.Count - i - 3) / 2.0)
                return false;
            int poolLevel = (int)values[i + 1];
            var poolChoices = new List<DropChoice>((int)count);
            i += 3;
            for (int j = 0; j < (int)count; j++, i += 2)
                poolChoices.Add(new DropChoice((uint)values[i], (uint)values[i + 1]));
            pools.Add((poolLevel, poolChoices));
        }

        if (!map.TryGetValue("[special passive object]", out var tokens))
            return true;

        uint binding = 0;
        uint objectIndex = 0;
        int pos = 0;

        bool ReadInt(out int val)
        {
            val = 0;
            if (pos >= tokens.Count ||
                !DropNumber(tokens[pos++], out double parsed) ||
                parsed < int.MinValue || parsed > int.MaxValue ||
                Math.Floor(parsed) != parsed)
            {
                return false;
            }
            val = (int)parsed;
            return true;
        }

        Span<int> args = stackalloc int[5];
        while (pos < tokens.Count)
        {
            for (int i = 0; i < 4; i++)
            {
                if (!ReadInt(out _))
                    return false;
            }
            if (!ReadInt(out int actions) || actions < 0)
                return false;

            bool hasItems = false;
            for (int action = 0; action < actions; action++)
            {
                if (pos >= tokens.Count)
                    return false;
                string type = tokens[pos++];
                if (type == "`[hellparty]`")
                {
                    while (pos < tokens.Count && tokens[pos] != "`[/hellparty]`")
                    {
                        if (!ReadInt(out int group) || !ReadInt(out int weight) || !ReadInt(out int wave) ||
                            group <= 0 || group > ushort.MaxValue || weight < 0 || wave < 1 || wave > 9)
                        {
                            return false;
                        }
                        hell?.Add(new BuildingHellChoice((ushort)group, (uint)weight, (byte)wave));
                    }
                    if (pos >= tokens.Count)
                        return false;
                    pos++;
                    continue;
                }

                for (int k = 0; k < 5; k++)
                {
                    if (!ReadInt(out args[k]))
                        return false;
                }

                if (type == "`[monster]`" && monsters is not null &&
                    args[3] > 0 && args[2] >= 0 && args[1] > 0 && args[1] <= 200)
                {
                    if (objectIndex > byte.MaxValue || args[0] <= 0 || args[0] > ushort.MaxValue)
                        return false;
                    if (DungeonRandom.NextUInt32Inclusive(rng, 0, 100) <= 100UL * (ulong)args[2] / (ulong)args[3])
                        monsters.Add(new BuildingMonster((byte)objectIndex, (ushort)args[0], (byte)args[1]));
                }

                if (type != "`[item]`")
                    continue;

                hasItems = true;
                if (binding > byte.MaxValue || args[0] < 0 || args[0] >= pools.Count)
                    return false;

                var pool = pools[args[0]];
                uint itemLevel = pool.Level == -1 ? level : (uint)pool.Level;
                s_currentDropLevel = itemLevel != 0 ? itemLevel : (level != 0 ? level : s_currentDropLevel);
                var drops = new List<GeneratedDrop>();
                for (int trial = 0; trial < args[2]; trial++)
                    Random(Object, itemLevel, itemLevel, 0, difficulty, 1, rng, drops, "object-common");
                for (int trial = 0; trial < args[1]; trial++)
                    Add(SelectDrop(pool.Choices, DungeonRandom.NextUInt32Inclusive(rng, 0, 10000)), "object-specific", drops, itemLevel, rng);
                Add(SelectDrop(DropChoices(DropNumbers(dungeon, "[dungeon object drop]")),
                    DungeonRandom.NextUInt32Inclusive(rng, 0, 10000)), "dungeon-object", drops, level, rng);

                foreach (var drop in drops)
                {
                    output.Add(new BoundObjectDrop
                    {
                        Binding = (byte)binding,
                        Uid = 0,
                        Item = drop,
                    });
                }
            }

            if (hasItems)
                binding++;
            objectIndex++;
        }
        return true;
    }

    public void Random(
        DropRateTable table,
        uint level,
        uint dungeonLevel,
        uint kind,
        uint difficulty,
        uint party,
        Random rng,
        List<GeneratedDrop> output,
        string source)
    {
        if (level != 0)
            s_currentDropLevel = level;
        else if (dungeonLevel != 0)
            s_currentDropLevel = dungeonLevel;

        if (Gold.TryGetValue(level, out var goldRef) &&
            DungeonRandom.NextUInt32Inclusive(rng, 0, 10000) < table.Chance(0, dungeonLevel, kind, difficulty, party))
        {
            int spread = (int)goldRef.Spread;
            int percent = DungeonRandom.NextInt32Inclusive(rng, -spread, spread);
            long amount = (long)goldRef.Base + (long)goldRef.Base * percent / 100L;
            output.Add(new GeneratedDrop
            {
                ItemId = 0,
                AddInfo = (uint)Math.Max(1L, amount),
                Durability = 0,
                Upgrade = 0,
                UpgradeValue = 0,
                Source = source,
            });
        }

        if (!table.LevelRange.TryGetValue(level, out var range))
            return;

        for (uint category = 1; category < 5; category++)
        {
            double chance = table.Chance(category, dungeonLevel, kind, difficulty, party);
            if (chance <= 0 || DungeonRandom.NextUInt32Inclusive(rng, 0, 10000) > chance)
                continue;

            uint rarityRoll = DungeonRandom.NextUInt32Inclusive(rng, 0, 10000);
            uint rarity = 0;
            // s211：活动 64「副本夺宝」生效时，普通（非深渊）副本掉落按 GM 设置的六品质爆率（累计阈值，万分比）出品质。
            uint[]? qualityOverride = EventQualityRateRules.NormalThresholds;
            if (qualityOverride is { Length: 6 })
            {
                while (rarity < 6 && rarityRoll > qualityOverride[rarity])
                    rarity++;
            }
            else
            {
                while (rarity < 6 && rarityRoll > table.Rarity[category - 1, rarity])
                    rarity++;
            }
            if (rarity == 6)
                continue;

            var choices = new List<DropChoice>();
            ulong total = 0;
            foreach (var pair in Items)
            {
                var item = pair.Value;
                if (item.Weight == 0 || item.Rarity != rarity ||
                    (long)item.Grade < (long)level - range.Minus ||
                    (ulong)item.Grade >= (ulong)level + range.Plus)
                {
                    continue;
                }

                bool matches = (category == 1 && item.Stackable) ||
                               (category == 2 && !item.Stackable) ||
                               (category == 3 && item.Recipe) ||
                               (category == 4 && item.Artifact);
                if (!matches)
                    continue;

                total += item.Weight;
                choices.Add(new DropChoice(item.Id, item.Weight));
            }

            if (total != 0)
            {
                uint chosen = SelectGeneratedDrop(choices, DungeonRandom.NextUInt64Inclusive(rng, 0, total));
                Add(chosen, source, output, level, rng);
            }
        }
    }

    public void WorldDrop(uint level, Random rng, List<GeneratedDrop> output)
    {
        if (level != 0)
            s_currentDropLevel = level;
        if (!World.TryGetValue(level, out var row) || row.Total == 0)
            return;
        if (DungeonRandom.NextUInt32Inclusive(rng, 0, 100000) > row.Chance)
            return;
        Add(SelectDrop(row.Choices, DungeonRandom.NextUInt64Inclusive(rng, 0, row.Total)), "world", output, level, rng);
    }

    public void Add(uint id, string source, List<GeneratedDrop> output) =>
        Add(id, source, output, s_currentDropLevel, null);

    public void Add(uint id, string source, List<GeneratedDrop> output, uint level, Random? rng = null)
    {
        if (id == uint.MaxValue || !Items.TryGetValue(id, out var item))
            return;
        if (item.AbsoluteExpiry > 0 && item.AbsoluteExpiry <= DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            return;

        uint addInfo = id == 1199 ? RollGoldBundleAmount(level, rng) : 1u;
        var drop = new GeneratedDrop
        {
            ItemId = id,
            AddInfo = addInfo,
            Durability = item.Durability,
            Upgrade = 0,
            UpgradeValue = 0,
            Source = source,
            Sealed = item.Sealed,
            QualitySeed = item.Stackable ? -1 : DungeonRandom.NewEquipmentQualitySeed(),
        };
        output.Add(drop);
    }

    public bool Independent(
        IReadOnlyDictionary<string, List<string>> sections,
        uint difficulty,
        uint party,
        Random rng,
        List<GeneratedDrop> output)
    {
        if (!sections.TryGetValue("[independent drop]", out var tokens))
            return true;
        if (difficulty > 3 || party < 1 || party > 4)
            return false;

        Span<uint> row = stackalloc uint[11];
        for (int pos = 0; pos < tokens.Count;)
        {
            if (tokens.Count - pos < row.Length)
                return false;
            for (int f = 0; f < row.Length; f++)
            {
                if (!DropNumber(tokens[pos++], out double val) || val < 0 || val > uint.MaxValue)
                    return false;
                row[f] = (uint)val;
            }

            var choices = new List<DropChoice>();
            ulong total = 0;
            if (row[10] != 0)
            {
                if (pos >= tokens.Count || tokens[pos++] != "`[list]`")
                    return false;
                while (pos < tokens.Count && tokens[pos] != "`[/list]`" && tokens[pos] != "`[list]`")
                {
                    if (tokens.Count - pos < 2)
                        return false;
                    if (!DropNumber(tokens[pos++], out double id) ||
                        !DropNumber(tokens[pos++], out double weight) ||
                        id < 0 || id > uint.MaxValue || weight < 0 || weight > uint.MaxValue)
                    {
                        return false;
                    }
                    var choice = new DropChoice((uint)id, (uint)weight);
                    choices.Add(choice);
                    total += choice.Weight;
                }
                if (pos >= tokens.Count)
                    return false;
                pos++;
                if (total == 0)
                    return false;
            }

            int partyIdx = 4 + (int)party;
            if (row[0] == 0 && total == 0)
            {
                if (row[partyIdx] != 0)
                {
                    output.Add(new GeneratedDrop
                    {
                        ItemId = 0,
                        AddInfo = row[partyIdx],
                        Durability = 0,
                        Upgrade = 0,
                        UpgradeValue = 0,
                        Source = "independent-gold",
                    });
                }
                continue;
            }

            uint successes = 0;
            uint probThreshold = row[1 + (int)difficulty];
            for (uint trial = 0; trial < row[partyIdx] && successes < row[9]; trial++)
            {
                if (DungeonRandom.NextUInt32Inclusive(rng, 0, 999_999) < probThreshold)
                    successes++;
            }

            for (uint i = 0; i < successes; i++)
            {
                uint id = total != 0
                    ? SelectDrop(choices, DungeonRandom.NextUInt64Inclusive(rng, 0, total - 1))
                    : row[0];
                Add(id, "monster-independent", output);
            }
        }
        return true;
    }
}

/// <summary>
/// 组队拾取掉落分配请求（对应 party_loot.h: PartyLootRequest）。
/// </summary>
public sealed class PartyLootRequest
{
    public long[] Characters { get; set; } = new long[4];
    public bool[] WeaponPreference { get; set; } = new bool[4];
    public CharacterItem Item { get; set; } = new();
    public ItemDefinition Definition { get; set; }
    public bool Roll { get; set; }
    public byte PreviousOrdinal { get; set; }
}

/// <summary>
/// 组队拾取掉落分配结果与点数记录（对应 party_loot.h: PartyLootResult）。
/// </summary>
public sealed class PartyLootResult
{
    public byte[] Dice { get; set; } = new byte[4];
    public byte Winner { get; set; } = byte.MaxValue;
    public byte NextOrdinal { get; set; }
    public uint Slot { get; set; }
    public List<CharacterItem> StoredRows { get; } = [];
}

/// <summary>
/// 组队掉落轮流顺位与本职武器偏好掷骰算法（对应 party_loot.h 及 data/party_reward_store.cpp）。
/// </summary>
public static class PartyLootRules
{
    public static bool IsQuickConsumableSlotRule(ItemDefinition rule) =>
        rule.Stackable && rule.Space == 0 && rule.Begin == 41;

    /// <summary>
    /// 在已知各席位背包可容纳性（eligible）的前提下，执行顺位推进与加权掷骰选出获胜席位。
    /// </summary>
    public static StoreItemResult RollPartyWinner(
        PartyLootRequest request,
        ReadOnlySpan<bool> eligible,
        out PartyLootResult pending,
        Random? random = null)
    {
        pending = new PartyLootResult();
        if (!request.Definition.Valid || request.Characters.Length < 4 || request.WeaponPreference.Length < 4 || eligible.Length < 4)
            return StoreItemResult.Invalid;

        int count = 0;
        for (int i = 0; i < 4; i++)
        {
            if (request.Characters[i] != 0 && eligible[i])
                count++;
        }
        if (count == 0)
            return StoreItemResult.Full;

        byte next = (byte)((request.PreviousOrdinal + 1) % count);
        var rng = random ?? Random.Shared;
        byte ordinal = 0;
        byte best = 0;

        for (byte i = 0; i < 4; i++)
        {
            if (request.Characters[i] == 0 || !eligible[i])
                continue;
            if (!request.Roll)
            {
                pending.Winner = i;
                break;
            }
            uint minimum = 1u + (ordinal == next ? 40u : 0u) + (request.WeaponPreference[i] ? 30u : 0u);
            byte dice = (byte)DungeonRandom.NextUInt32Inclusive(rng, minimum, 99u);
            if (dice == best)
                dice--;
            pending.Dice[i] = dice;
            if (dice > best)
            {
                best = dice;
                pending.Winner = i;
            }
            ordinal++;
        }

        pending.NextOrdinal = next;
        return pending.Winner >= 4 ? StoreItemResult.Invalid : StoreItemResult.Ok;
    }
}

/// <summary>
/// 单张通关结算翻牌奖励（对应 clear_reward.h: ClearCard）。
/// </summary>
public sealed class ClearCard
{
    public uint Gold { get; set; }
    public GeneratedDrop Item { get; set; } = new();

    public ClearCard Clone() => new()
    {
        Gold = Gold,
        Item = Item.Clone(),
    };
}

/// <summary>
/// 组队通关翻牌并发互斥认领器（对应 clear_reward.h: ClearCardAllocation）。
/// </summary>
public sealed class ClearCardAllocation
{
    private readonly long[] _members = new long[4];
    private readonly byte[][] _owners =
    [
        [0xFF, 0xFF, 0xFF, 0xFF],
        [0xFF, 0xFF, 0xFF, 0xFF],
    ];
    private readonly object _lock = new();

    public ClearCardAllocation(ReadOnlySpan<long> members)
    {
        int n = Math.Min(4, members.Length);
        for (int i = 0; i < n; i++)
            _members[i] = members[i];
    }

    public int Claim(long character, byte type, int requested, Func<bool> commit)
    {
        lock (_lock)
        {
            if (character <= 0 || type > 1 || requested < -1 || requested > 3 ||
                (requested == -1 && type != 0))
            {
                return -1;
            }

            int memberSlot = -1;
            int matchCount = 0;
            for (int i = 0; i < 4; i++)
            {
                if (_members[i] == character)
                {
                    if (memberSlot < 0) memberSlot = i;
                    matchCount++;
                }
            }
            if (memberSlot < 0 || matchCount != 1)
                return -1;

            byte slot = (byte)memberSlot;
            byte[] owners = _owners[type];
            for (int i = 0; i < 4; i++)
            {
                if (owners[i] == slot)
                    return i;
            }

            if (requested == -1)
            {
                int available = Array.IndexOf(owners, (byte)0xFF);
                if (available < 0)
                    return -1;
                requested = available;
            }

            if (owners[requested] != 0xFF || !commit())
                return -1;

            owners[requested] = slot;
            return requested;
        }
    }
}

/// <summary>
/// 角色单局通关经验明细与翻牌状态（对应 clear_reward.h: ClearCards）。
/// </summary>
public sealed class ClearCards
{
    public ClearCardAllocation? Allocation { get; set; }
    public bool Ready { get; set; }
    public bool ScoreScrolled { get; set; }
    public bool SelectionStarted { get; set; }
    public bool SelectionClosed { get; set; }
    public ulong SelectionDeadline { get; set; }
    public ulong ReturnDeadline { get; set; }
    public uint Cost { get; set; }
    public ClearCard Free { get; set; } = new();
    public ClearCard Paid { get; set; } = new();
    public ClearCard Premium { get; set; } = new();
    public bool DoublePaidReward { get; set; }
    public bool HasPremium { get; set; }
    public int FreeSelection = -1;
    public int PaidSelection = -1;
    public ClearExperienceReward Experience = new();
    public uint PartyExperience { get; set; }
    public uint AvatarExperience { get; set; }
    public byte EventType { get; set; }
    public uint EventExperience { get; set; }
    public uint PartyEventExperience { get; set; }
    public uint EventFallbackExperience { get; set; }
    public uint PremiumExperience { get; set; }
    public uint SupplementalExperience { get; set; }
    public uint PcRoomExperience { get; set; }
    public uint MentorExperience { get; set; }
    public uint PetExperience { get; set; }

    public void StartSelection(ulong now)
    {
        if (SelectionStarted || SelectionClosed)
            return;
        SelectionStarted = true;
        SelectionDeadline = now + 4000UL;
    }

    public bool SelectionExpired(ulong now) =>
        SelectionStarted && !SelectionClosed && now >= SelectionDeadline;

    public void FinishSelection(ulong now)
    {
        if (!SelectionStarted || SelectionClosed)
            return;
        SelectionClosed = true;
        ReturnDeadline = (now < SelectionDeadline ? now : SelectionDeadline) + 60000UL;
    }

    public bool ReturnExpired(ulong now) =>
        SelectionClosed && ReturnDeadline != 0 && now >= ReturnDeadline;
}

/// <summary>
/// 通关结算包（50B / 54B 经验头部 + 翻牌槽）与翻牌生成规则（对应 clear_reward.h）。
/// </summary>
public static class ClearRewardRules
{
    public static void AppendClearCard(ByteBuffer output, ClearCard card)
    {
        output.U8(card.Item.ItemId != 0 ? (byte)2 : (byte)1);
        output.U32(0);
        output.U32(card.Gold);
        if (card.Item.ItemId != 0)
        {
            output.U32(card.Item.ItemId);
            output.U32(card.Item.AdditionalInfo());
        }
    }

    /// <summary>
    /// 构建 Citris Notification 35 通关奖励结算包。
    /// 前半段经验结算结构在常规模式下为 50 字节；当客户端当前激活组队经验活动（52/53/54/75，即 partyEventField=true）时扩展为 54 字节。
    /// </summary>
    public static byte[] BuildClearReward(
        ClearCards cards,
        IReadOnlyList<ClearCards?> members,
        uint hellPercent = 0,
        bool partyEventField = false)
    {
        var output = new ByteBuffer(128);
        output.U8(0);
        output.U32(cards.Experience.Base);
        output.U32(cards.Experience.Rank);
        output.U32(cards.PartyExperience);
        output.U32(cards.AvatarExperience);
        // Citris Notification 35 在激活事件 52/53/54/75 时额外读取 1 个 DWORD（50B -> 54B 头部）。
        output.U8(!partyEventField && cards.PartyEventExperience != 0 && cards.EventType == 0 ? (byte)1 : cards.EventType);
        output.U32(cards.EventExperience + (partyEventField ? 0u : cards.PartyEventExperience));
        output.U32(cards.EventFallbackExperience);
        output.U32(cards.PremiumExperience);
        // 60ACT8 客户端 noti35 handler(0x431a14) 在 eventKind 之后只读 7 个 DWORD：
        // 0x431aa7/0x431ab3/0x431ac5/0x431ad1 (4 个) + 0x431b02/0x431b0e/0x431b1a (3 个)，
        // 第 8 个 DWORD 仅在事件 0x34/0x35（52/53）激活时读（0x431b4b，即 partyEventField）。
        // 旧实现在这里多写了 SupplementalExperience（ACT12 才有的字段），使 itemCount 与三组牌槽
        // 整体后移 4 字节：客户端把 free 牌组读成空、把卡槽 count 当成 goldCardCost，
        // 随后按垃圾 count 越界读条目 ⇒ 翻牌界面奖励为空。故 60ACT8 必须只写 7 个。
        output.U32(cards.PcRoomExperience);
        output.U32(cards.Experience.Channel);
        output.U32(cards.MentorExperience);
        output.U32(cards.PetExperience);
        if (partyEventField)
            output.U32(cards.PartyEventExperience);

        output.U8(0);
        for (int i = 0; i < 4; i++)
        {
            var member = i < members.Count ? members[i] : null;
            if (member is not null)
                AppendClearCard(output, member.Free);
            else
                output.U8(0);
        }

        output.U32(cards.Cost);
        for (int i = 0; i < 4; i++)
            output.U8(0);

        for (int i = 0; i < 4; i++)
        {
            var member = i < members.Count ? members[i] : null;
            if (member is not null && member.HasPremium)
                AppendClearCard(output, member.Premium);
            else
                output.U8(0);
        }

        output.U32(hellPercent);
        return output.Raw();
    }

    public static byte[] BuildClearReward(ClearCards cards, bool partyEventField = false) =>
        BuildClearReward(cards, [cards, null, null, null], 0, partyEventField);

    public static byte[] BuildCardSelection(IReadOnlyList<ClearCards?> members)
    {
        Span<byte> freeOwners = [0xFF, 0xFF, 0xFF, 0xFF];
        Span<byte> paidOwners = [0xFF, 0xFF, 0xFF, 0xFF];

        int count = Math.Min(4, members.Count);
        for (byte slot = 0; slot < count; slot++)
        {
            var member = members[slot];
            if (member is null)
                continue;
            int free = member.FreeSelection;
            int paid = member.PaidSelection;
            if (free < -1 || free > 3 || paid < -1 || paid > 3)
                return [];
            if (free >= 0)
            {
                if (freeOwners[free] != 0xFF)
                    return [];
                freeOwners[free] = slot;
            }
            if (paid >= 0)
            {
                if (paidOwners[paid] != 0xFF)
                    return [];
                paidOwners[paid] = slot;
            }
        }

        var output = new ByteBuffer(64);
        output.U8(1);
        for (int i = 0; i < 4; i++)
        {
            output.U8(freeOwners[i]);
            output.U8(paidOwners[i]);
            if (paidOwners[i] != 0xFF)
                AppendClearCard(output, members[paidOwners[i]]!.Paid);
            else
                output.U8(0);
        }
        return output.Raw();
    }

    public static byte[] BuildCardSelection(ClearCards cards) =>
        BuildCardSelection([cards, null, null, null]);

    public static bool RollClearEquipment(
        DropRules rules,
        IReadOnlyDictionary<string, List<string>> sections,
        uint level,
        uint difficulty,
        double rate,
        string probabilityGroup,
        Random rng,
        out GeneratedDrop result)
    {
        result = new GeneratedDrop();
        var types = DropRules.DropNumbers(sections, "[drop item type prob]");
        var rarity = DropRules.DropNumbers(sections, "[basis of rarity dicision]");
        var difficultyAdd = DropRules.DropNumbers(sections, "[dungeon difficulty drop bonusrate]");
        var ranges = DropRules.DropNumbers(sections, "[item drop ref table]");

        if (level == 0 || difficulty >= difficultyAdd.Count || types.Count != 4 || rarity.Count != 6 ||
            !double.IsFinite(rate) || rate < 0 || (ranges.Count % 3) != 0)
        {
            return false;
        }

        uint minus = 0;
        uint plus = 0;
        bool found = false;
        for (int i = 0; i + 2 < ranges.Count; i += 3)
        {
            if (ranges[i] == level && ranges[i + 1] >= 0 && ranges[i + 2] >= 0 &&
                ranges[i + 1] <= uint.MaxValue && ranges[i + 2] <= uint.MaxValue)
            {
                minus = (uint)ranges[i + 1];
                plus = (uint)ranges[i + 2];
                found = true;
            }
        }
        if (!found)
            return false;

        if (!sections.TryGetValue("[drop prob]", out var tokens))
            return false;

        double probability = -1.0;
        string group = string.Empty;
        for (int i = 0; i < tokens.Count;)
        {
            if (tokens[i].Length > 0 && tokens[i][0] == '`')
            {
                group = tokens[i++];
                continue;
            }
            if (tokens.Count - i < 3)
                return false;
            if (!DropRules.DropNumber(tokens[i++], out double low) ||
                !DropRules.DropNumber(tokens[i++], out double high) ||
                !DropRules.DropNumber(tokens[i++], out double rowRate))
            {
                return false;
            }
            if (group == probabilityGroup && level >= low && level <= high)
                probability = rowRate;
        }
        if (probability < 0)
            return false;

        double chance = Math.Floor(Math.Floor(probability * rules.EventDropRatio + 0.5) * rate) + difficultyAdd[(int)difficulty];
        if (DungeonRandom.NextUInt32Inclusive(rng, 0, 10000) < chance)
        {
            uint categoryRoll = DungeonRandom.NextUInt32Inclusive(rng, 0, 10000);
            double cumulative = 0.0;
            uint category = 1;
            for (uint i = 0; i < 4; i++)
            {
                cumulative += types[(int)i];
                if (categoryRoll < cumulative)
                {
                    category = i + 1;
                    break;
                }
            }

            uint rarityRoll = DungeonRandom.NextUInt32Inclusive(rng, 0, 10000);
            uint selectedRarity = 0;
            // s211：活动 64「副本夺宝」生效时，通关翻牌的装备品质按 GM 设置的六品质爆率（累计阈值，万分比）判定。
            uint[]? qualityOverride1276 = EventQualityRateRules.NormalThresholds;
            if (qualityOverride1276 is { Length: 6 })
            {
                while (selectedRarity < 6 && rarityRoll > qualityOverride1276[selectedRarity])
                    selectedRarity++;
            }
            else
            {
                while (selectedRarity < 6 && rarityRoll > rarity[(int)selectedRarity])
                    selectedRarity++;
            }

            var choices = new List<DropChoice>();
            ulong total = 0;
            foreach (var pair in rules.Items)
            {
                var item = pair.Value;
                if (!item.CharacterEquipment || item.Weight == 0 || item.Rarity != selectedRarity ||
                    (long)item.Grade < (long)level - minus ||
                    (ulong)item.Grade >= (ulong)level + plus)
                {
                    continue;
                }
                if (!((category == 1 && item.Stackable) ||
                      (category == 2 && !item.Stackable) ||
                      (category == 3 && item.Recipe) ||
                      (category == 4 && item.Artifact)))
                {
                    continue;
                }
                choices.Add(new DropChoice(item.Id, item.Weight));
                total += item.Weight;
            }

            if (total != 0)
            {
                var chosen = new List<GeneratedDrop>(1);
                rules.Add(DropRules.SelectGeneratedDrop(choices, DungeonRandom.NextUInt64Inclusive(rng, 0, total)), "clear-card", chosen);
                if (chosen.Count > 0)
                    result = chosen[0];
            }
        }
        return true;
    }

    public static bool GenerateClearCards(
        DropRules rules,
        string script,
        uint level,
        uint difficulty,
        uint clearedRooms,
        uint totalRooms,
        ReadOnlySpan<uint> kills,
        float rankBonus,
        Random rng,
        out ClearCards cards,
        uint members = 1,
        bool premium = false)
    {
        cards = new ClearCards();
        if (members < 1 || members > 4 || level == 0 || difficulty > 3 || totalRooms == 0 ||
            clearedRooms > totalRooms || kills.Length < 4 ||
            !float.IsFinite(rankBonus) || rankBonus < 0.0f)
        {
            return false;
        }

        var sections = DropRules.ReadDropSections(script);
        var kinds = DropRules.DropNumbers(sections, "[drop kind prob]");
        var types = DropRules.DropNumbers(sections, "[drop item type prob]");
        var difficultyAdd = DropRules.DropNumbers(sections, "[dungeon difficulty drop bonusrate]");
        var rarity = DropRules.DropNumbers(sections, "[basis of rarity dicision]");
        var goldDifficulty = DropRules.DropNumbers(sections, "[dungeon difficulty gold drop bonusrate]");
        var party = DropRules.DropNumbers(sections, "[party member drop bonusrate]");
        var ranges = DropRules.DropNumbers(sections, "[item drop ref table]");
        var cost = DropRules.DropNumbers(sections, "[gold card cost table]");
        var roomRates = DropRules.DropNumbers(sections, "[reward item rate per map max count]");
        var paidRate = DropRules.DropNumbers(sections, "[gold card create rate]");

        if (kinds.Count != 2 || kinds[0] != 10000 || kinds[1] != 0 || types.Count != 4 ||
            difficultyAdd.Count != 4 || rarity.Count != 6 || goldDifficulty.Count != 4 ||
            party.Count != 4 || (ranges.Count % 3) != 0 || (cost.Count % 2) != 0 ||
            (roomRates.Count % 2) != 0 || paidRate.Count != 1)
        {
            return false;
        }

        if (!rules.Gold.TryGetValue(level, out var gold))
            return false;

        bool foundCost = false;
        bool foundRange = false;
        for (int i = 0; i + 1 < cost.Count; i += 2)
        {
            if (cost[i] == level && cost[i + 1] >= 0 && cost[i + 1] <= int.MaxValue)
            {
                cards.Cost = (uint)cost[i + 1];
                foundCost = true;
            }
        }
        for (int i = 0; i + 2 < ranges.Count; i += 3)
        {
            if (ranges[i] == level && ranges[i + 1] >= 0 && ranges[i + 2] >= 0)
                foundRange = true;
        }
        if (!foundCost || !foundRange)
            return false;

        double roomRate = (double)clearedRooms / totalRooms;
        for (int i = 0; i + 1 < roomRates.Count; i += 2)
        {
            if (roomRates[i] == totalRooms && roomRates[i + 1] != 0)
                roomRate *= roomRates[i + 1] / 10000.0;
        }

        double multiplier = goldDifficulty[(int)difficulty] * party[(int)members - 1] * (1.0 + rankBonus);
        ulong weightedKills = (ulong)kills[0] + kills[2] + 2UL * kills[1] + 4UL * kills[3];
        ulong unit = 175UL * gold.Base / 1000UL;
        double intermediate = Math.Floor((double)(unit * weightedKills / 2UL) * multiplier);
        double baseGold = Math.Floor(intermediate / 2.0 / members * multiplier);
        int spread = (int)gold.Spread;
        double amount = Math.Floor(baseGold * (100 + DungeonRandom.NextInt32Inclusive(rng, -spread, spread)) / 100.0);
        if (!double.IsFinite(amount) || amount < 0 || amount > int.MaxValue)
            return false;

        double paidGoldMaximum = Math.Floor(baseGold * (100.0 + spread) / 100.0);
        if (!double.IsFinite(paidGoldMaximum) || paidGoldMaximum < 0 || paidGoldMaximum > int.MaxValue)
            return false;

        cards.Free.Gold = (uint)amount;
        cards.Paid.Gold = DungeonRandom.NextUInt32Inclusive(rng, 0, (uint)paidGoldMaximum);

        if (!RollClearEquipment(rules, sections, level, difficulty, roomRate, premium ? "`pcroom default`" : "`default`", rng, out var freeItem) ||
            !RollClearEquipment(rules, sections, level, difficulty, paidRate[0], premium ? "`pcroom event`" : "`event`", rng, out var paidItem))
        {
            return false;
        }
        cards.Free.Item = freeItem;
        cards.Paid.Item = paidItem;

        if (premium)
        {
            if (!RollClearEquipment(rules, sections, level, difficulty, roomRate, "`pcroom bonus`", rng, out var premiumItem))
                return false;
            cards.Premium.Item = premiumItem;
        }

        cards.HasPremium = premium;
        cards.Ready = true;
        return true;
    }

    public static bool GenerateClearCards(
        DropRules rules,
        string script,
        uint level,
        uint difficulty,
        uint clearedRooms,
        uint totalRooms,
        uint[] kills,
        float rankBonus,
        Random rng,
        out ClearCards cards,
        uint members = 1,
        bool premium = false) =>
        GenerateClearCards(rules, script, level, difficulty, clearedRooms, totalRooms, kills.AsSpan(), rankBonus, rng, out cards, members, premium);
}

/// <summary>
/// 特殊道具奖励（复活币、金库扩容券、VIP/契约直发）处理规则（对应 special_reward_grant.h）。
/// 复用全局 SpecialRewardResult 枚举，避免与物品模块同名静态类发生符号冲突。
/// </summary>
public static class DungeonSpecialRewardGrant
{
    public static ushort CargoRewardCapacity(uint item)
    {
        if (item == 50) return 24;
        if (item is >= 57 and <= 62) return (ushort)(40 + (item - 57) * 16);
        if (item == 68) return 72;
        if (item == 110) return 40;
        if (item == 415) return 56;
        return 0;
    }

    public static SpecialRewardResult AppendSpecialReward(
        IReadOnlyDictionary<ushort, PremiumDefinition> premiumCatalog,
        uint item,
        uint count,
        uint days,
        AccountTrade trade)
    {
        if (count == 0 || count > int.MaxValue)
            return SpecialRewardResult.Invalid;

        if (item == 1)
        {
            if (days != 0 || count > (uint)int.MaxValue - trade.RevivalCredit)
                return SpecialRewardResult.Invalid;
            trade.RevivalCredit += count;
            return SpecialRewardResult.Applied;
        }

        ushort capacity = CargoRewardCapacity(item);
        if (capacity != 0)
        {
            if (days != 0)
                return SpecialRewardResult.Invalid;
            // 礼包承诺该金库档位；重复获得低档位奖励绝不降级已有大容量金库。
            trade.CargoTargetCapacity = Math.Max(trade.CargoTargetCapacity, capacity);
            return SpecialRewardResult.Applied;
        }

        if (PremiumRules.ResolvePremiumPurchase(item, 1, premiumCatalog, out _))
        {
            if (days != 0 || !PremiumRules.ResolvePremiumPurchase(item, count, premiumCatalog, out PremiumPurchase premium))
                return SpecialRewardResult.Invalid;
            trade.RewardPremiums.Add(premium);
            return SpecialRewardResult.Applied;
        }

        return SpecialRewardResult.Item;
    }

    public static SpecialRewardResult AppendSpecialReward(
        uint item,
        uint count,
        uint days,
        AccountTrade trade,
        Func<uint, uint, bool>? isPremiumItem = null,
        Func<uint, uint, bool>? applyPremiumPurchase = null)
    {
        if (count == 0 || count > int.MaxValue)
            return SpecialRewardResult.Invalid;

        if (item == 1)
        {
            if (days != 0 || count > (uint)int.MaxValue - trade.RevivalCredit)
                return SpecialRewardResult.Invalid;
            trade.RevivalCredit += count;
            return SpecialRewardResult.Applied;
        }

        ushort capacity = CargoRewardCapacity(item);
        if (capacity != 0)
        {
            if (days != 0)
                return SpecialRewardResult.Invalid;
            trade.CargoTargetCapacity = Math.Max(trade.CargoTargetCapacity, capacity);
            return SpecialRewardResult.Applied;
        }

        if (isPremiumItem is not null && isPremiumItem(item, 1))
        {
            if (days != 0 || applyPremiumPurchase is null || !applyPremiumPurchase(item, count))
                return SpecialRewardResult.Invalid;
            return SpecialRewardResult.Applied;
        }

        return SpecialRewardResult.Item;
    }
}
