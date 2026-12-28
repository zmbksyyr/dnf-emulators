namespace Citris60.Server;

/// <summary>
/// 扩展 AccountTrade 事务载荷以支持死亡之塔/迷妄之塔结算原子提交（对应 character_store.h / tower_reward.h）。
/// </summary>
public sealed partial class AccountTrade
{
    public TowerRewardCommit? TowerReward { get; set; }
}

/// <summary>
/// 深渊稀有/神器/史诗品质权重偏移计算规则（对应 hell_rarity.h）。
/// </summary>
public static class HellRarityRules
{
    /// <summary>
    /// 为稀有/神器/史诗各增加指定百分点，从其他品质中按比例抽取概率质量。
    /// </summary>
    public static uint[] HellRarityThresholds(ReadOnlySpan<uint> baseline, double percent)
    {
        var copy = new uint[6];
        for (int i = 0; i < 6 && i < baseline.Length; i++)
            copy[i] = baseline[i];

        if (percent == 0.0)
            return copy;

        Span<double> weights = stackalloc double[7];
        uint previous = 0;
        for (int i = 0; i < 6; i++)
        {
            uint upper = Math.Min(copy[i], 10000u);
            weights[i] = upper - previous;
            previous = upper;
        }
        weights[6] = 10000u - previous;

        if (!double.IsFinite(percent) || percent < 0.0)
            return copy;

        double other = 10000.0 - weights[2] - weights[3] - weights[4];
        double bonus = Math.Min(percent, 100.0) * 100.0;
        for (int i = 2; i <= 4; i++)
            weights[i] += bonus;

        double high = weights[2] + weights[3] + weights[4];
        double target = Math.Min(high, 10000.0);
        double cumulative = 0.0;
        var result = new uint[6];
        for (int i = 0; i < 6; i++)
        {
            double scale = i is >= 2 and <= 4
                ? (high > 0 ? target / high : 0.0)
                : (other > 0 ? (10000.0 - target) / other : 0.0);
            cumulative += weights[i] * scale;
            result[i] = (uint)Math.Min(10000.0, Math.Floor(cumulative + 0.5));
        }
        return result;
    }

    public static uint[] HellRarityThresholds(uint[] baseline, double percent) =>
        HellRarityThresholds(baseline.AsSpan(), percent);
}

/// <summary>
/// 封印门建筑深渊波次组候选配置（对应 hell_party.h: BuildingHellChoice）。
/// </summary>
public struct BuildingHellChoice
{
    public ushort Group;
    public uint Weight;
    public byte Wave;

    public BuildingHellChoice(ushort group = 0, uint weight = 0, byte wave = 0)
    {
        Group = group;
        Weight = weight;
        Wave = wave;
    }
}

/// <summary>
/// 深渊怪物击杀追踪与尾怪判定信息（对应 hell_party.h: HellMonsterReward）。
/// </summary>
public struct HellMonsterReward
{
    public ulong GroupKey;
    public ushort Experience;
    public byte Difficulty;
    public bool LastInGroup;

    public HellMonsterReward()
    {
        GroupKey = 0;
        Experience = 1;
        Difficulty = 0;
        LastInGroup = false;
    }
}

/// <summary>
/// 深渊派对专属装备掉落表（对应 hell_party.h / data/hell_drops.cpp: HellDropTable）。
/// </summary>
public sealed class HellDropTable
{
    private sealed class Band
    {
        public byte First { get; init; }
        public byte Last { get; init; }
        public uint[] Chance { get; } = new uint[4];
    }

    private List<Band> _bands = [];
    private Dictionary<byte, uint[]> _rarity = new();
    private Dictionary<byte, (byte Minus, byte Plus)> _ranges = new();

    public bool Load(string text)
    {
        var fields = DropRules.ReadDropSections(text);
        var count = DropRules.DropNumbers(fields, "[drop prob count]");
        var probabilities = DropRules.DropNumbers(fields, "[dungeon difficulty drop prob]");
        var thresholds = DropRules.DropNumbers(fields, "[basis of rarity dicision]");
        var levels = DropRules.DropNumbers(fields, "[item drop ref table]");

        static bool Integral(double n, uint max) => n >= 0 && n <= max && Math.Floor(n) == n;

        if (count.Count != 1 || !Integral(count[0], 255) || count[0] == 0 ||
            probabilities.Count != (int)count[0] * 6 || thresholds.Count == 0 ||
            !Integral(thresholds[0], 5) || thresholds[0] == 0 ||
            thresholds.Count != 1 + (int)thresholds[0] * 6 ||
            levels.Count == 0 || (levels.Count % 3) != 0)
        {
            return false;
        }

        var parsedBands = new List<Band>();
        for (int i = 0; i < probabilities.Count; i += 6)
        {
            if (!Integral(probabilities[i], 255) || !Integral(probabilities[i + 1], 255) ||
                probabilities[i] < 1 || probabilities[i] > probabilities[i + 1] ||
                (parsedBands.Count > 0 && probabilities[i] <= parsedBands[^1].Last))
            {
                return false;
            }
            var band = new Band
            {
                First = (byte)probabilities[i],
                Last = (byte)probabilities[i + 1],
            };
            for (int j = 0; j < 4; j++)
            {
                if (!Integral(probabilities[i + 2 + j], uint.MaxValue))
                    return false;
                band.Chance[j] = (uint)probabilities[i + 2 + j];
            }
            parsedBands.Add(band);
        }

        var parsedRarity = new Dictionary<byte, uint[]>();
        for (int i = 1; i < thresholds.Count; i += 6)
        {
            byte grade = (byte)((i - 1) / 6 + 1);
            var row = new uint[6];
            for (int j = 0; j < 6; j++)
            {
                if (!Integral(thresholds[i + j], uint.MaxValue) ||
                    (j > 0 && thresholds[i + j] < row[j - 1]))
                {
                    return false;
                }
                row[j] = (uint)thresholds[i + j];
            }
            parsedRarity[grade] = row;
        }

        var parsedRanges = new Dictionary<byte, (byte Minus, byte Plus)>();
        for (int i = 0; i < levels.Count; i += 3)
        {
            for (int j = 0; j < 3; j++)
            {
                if (!Integral(levels[i + j], 255))
                    return false;
            }
            byte level = (byte)levels[i];
            if (level == 0 || !parsedRanges.TryAdd(level, ((byte)levels[i + 1], (byte)levels[i + 2])))
                return false;
        }

        _bands = parsedBands;
        _rarity = parsedRarity;
        _ranges = parsedRanges;
        return true;
    }

    public void Roll(
        DropRules rules,
        byte dungeonLevel,
        byte difficulty,
        byte grade,
        byte trials,
        Random rng,
        List<GeneratedDrop> output,
        double ratio = 1.0,
        double rarityBonusPercent = 0.0)
    {
        if (difficulty >= 4 || trials == 0 || !double.IsFinite(ratio) || ratio <= 0.0)
            return;
        if (!_rarity.TryGetValue(grade, out var baseRow) ||
            !_ranges.TryGetValue(dungeonLevel, out var range))
        {
            return;
        }

        Band? band = null;
        foreach (var b in _bands)
        {
            if (dungeonLevel >= b.First && dungeonLevel <= b.Last)
            {
                band = b;
                break;
            }
        }
        if (band is null || band.Chance[difficulty] == 0)
            return;

#if VANILLA
        uint[] qualityThresholds = HellRarityRules.HellRarityThresholds(baseRow, rarityBonusPercent);
#else
        // 2026-12-20 phase12 深渊燃魂：内辅设置了四档爆率时用覆盖阈值（万分比 6 段），否则走 PVF 原表。
        // s211：GM 活动 65「深渊燃魂」生效时优先级最高（所有副本深渊模式掉落，含 8+2 深渊赐福）。
        uint[] qualityThresholds = EventQualityRateRules.HellThresholds ?? HellRateOverride.Thresholds ?? HellRarityRules.HellRarityThresholds(baseRow, rarityBonusPercent);
#endif
        double scaledChance = Math.Floor(band.Chance[difficulty] * ratio + 0.5);

        for (uint trial = 0; trial < trials; trial++)
        {
            if (DungeonRandom.NextUInt32Inclusive(rng, 1, 1000) > scaledChance)
                continue;

            uint roll = DungeonRandom.NextUInt32Inclusive(rng, 1, 10000);
            int quality = 0;
            while (quality < baseRow.Length && roll > qualityThresholds[quality])
                quality++;
            if (quality == baseRow.Length)
                continue;

            var pool = new List<DropChoice>();
            ulong total = 0;
            foreach (var entry in rules.Items)
            {
                var item = entry.Value;
                if (item.Stackable || item.Weight == 0 || item.Rarity != (uint)quality ||
                    (int)item.Grade < (int)dungeonLevel - range.Minus ||
                    (ulong)item.Grade >= (ulong)dungeonLevel + range.Plus)
                {
                    continue;
                }
                pool.Add(new DropChoice(item.Id, item.Weight));
                total += item.Weight;
            }

            if (total != 0)
            {
                uint picked = DropRules.SelectDrop(pool, DungeonRandom.NextUInt64Inclusive(rng, 0, total - 1));
                rules.Add(picked, "hell-equipment", output);
            }
        }
    }

    /// <summary>
    /// s178：105度深渊召唤 10 图专属装备掉落。
    /// 命中率（等级带 × 选图难度 × 活动掉落率倍率）、A/B/C 档抽选次数、品质阈值与 <see cref="Roll"/> 完全一致
    /// （管家四档爆率覆盖 HellRateOverride.Thresholds 同样生效），区别只有两点：
    ///   1) 这 10 图基准等级是 1–17（原表 1–18 档命中率为 0），这里按装备表等级段套用其他深渊相同的等级档表：
    ///      格兰之森 8 图 → 30–49 档（23.5/47/70/85.5%）；洛兰、洛兰深处 → 50–99 档（33.5/67.5/87.5/95%）；
    ///   2) 命中并抽到品质后，不再按 dungeonLevel±range 过滤全量装备池，而是只从 xlsx 导出的专属装备表里按品质等概率取一件。
    /// 其余地图仍走 Roll，普通怪掉落不走本方法。
    /// </summary>
    public bool RollSummon(
        DropRules rules,
        ushort dungeonId,
        byte difficulty,
        byte grade,
        byte trials,
        Random rng,
        List<GeneratedDrop> output,
        double ratio = 1.0,
        double rarityBonusPercent = 0.0)
    {
        uint[]? pool = HellSummonDropsRules.EquipmentPoolFor(dungeonId);
        if (pool is null || pool.Length == 0 || difficulty >= 4 || trials == 0 || !double.IsFinite(ratio) || ratio <= 0.0)
            return false;
        if (!_rarity.TryGetValue(grade, out uint[]? baseRow))
            return false;

        // 格兰之森用 30–49 档、洛兰/洛兰深处用 50–99 档（与 Roll 相同的等级带命中率表）
        byte bandLevel = HellSummonDropsRules.IsLorienDungeon(dungeonId) ? (byte)50 : (byte)35;
        Band? band = null;
        foreach (var b in _bands)
        {
            if (bandLevel >= b.First && bandLevel <= b.Last)
            {
                band = b;
                break;
            }
        }
        if (band is null || band.Chance[difficulty] == 0)
            return false;

#if VANILLA
        uint[] qualityThresholds = HellRarityRules.HellRarityThresholds(baseRow, rarityBonusPercent);
#else
        // s211：GM 活动 65「深渊燃魂」生效时优先级最高（8+2 格兰之森 / 洛兰 / 洛兰深处 深渊赐福同样套用六品质爆率）。
        uint[] qualityThresholds = EventQualityRateRules.HellThresholds ?? HellRateOverride.Thresholds ?? HellRarityRules.HellRarityThresholds(baseRow, rarityBonusPercent);
#endif
        double scaledChance = Math.Floor(band.Chance[difficulty] * ratio + 0.5);

        for (uint trial = 0; trial < trials; trial++)
        {
            if (DungeonRandom.NextUInt32Inclusive(rng, 1, 1000) > scaledChance)
                continue;

            uint roll = DungeonRandom.NextUInt32Inclusive(rng, 1, 10000);
            int quality = 0;
            while (quality < baseRow.Length && roll > qualityThresholds[quality])
                quality++;
            if (quality == baseRow.Length)
                continue;

            uint count = 0;
            foreach (uint id in pool)
            {
                if (rules.Items.TryGetValue(id, out var item) && item.Rarity == (uint)quality)
                    count++;
            }
            if (count == 0)
                continue;

            uint pickIndex = DungeonRandom.NextUInt32Inclusive(rng, 0, count - 1);
            uint picked = 0;
            foreach (uint id in pool)
            {
                if (rules.Items.TryGetValue(id, out var item) && item.Rarity == (uint)quality)
                {
                    if (pickIndex == 0)
                    {
                        picked = id;
                        break;
                    }
                    pickIndex--;
                }
            }
            if (picked != 0)
                rules.Add(picked, "hell-equipment", output);
        }
        return true;
    }
}

/// <summary>
/// 随机深渊派对触发累计条增长/衰减配置（对应 hell_party.h / data/hell_party.cpp: HellPartyRules）。
/// </summary>
public sealed class HellPartyRules
{
    public uint Maximum { get; set; }
    public uint Minimum { get; set; }
    public uint Base { get; set; }
    public uint Rising { get; set; }
    public double Reduce { get; set; }
    public double Ancient { get; set; }
    public double[] Level { get; private set; } = new double[3];
    public double[] Difficulty { get; private set; } = new double[4];
    public double[] Members { get; private set; } = new double[4];

    public bool Load(string text)
    {
        var tokens = PvfScriptHelpers.ItemScriptTokens(text);
        var parsed = new HellPartyRules();
        uint seen = 0;
        bool basic = false;

        for (int i = 0; i < tokens.Count; i++)
        {
            string tag = tokens[i];
            if (tag == "[hellparty basic values]") { basic = true; continue; }
            if (tag == "[/hellparty basic values]") break;
            if (!basic) continue;

            int count = 1;
            bool isInteger = false;
            uint bit;
            switch (tag)
            {
                case "[max base value]": isInteger = true; bit = 1; break;
                case "[min base value]": isInteger = true; bit = 2; break;
                case "[base value]": isInteger = true; bit = 4; break;
                case "[base rising value]": isInteger = true; bit = 8; break;
                case "[sub base rates]": bit = 16; break;
                case "[level difference rates]": count = 3; bit = 32; break;
                case "[difficulty rates]": count = 4; bit = 64; break;
                case "[party rates]": count = 4; bit = 128; break;
                case "[ancient dungeon add rate]": bit = 256; break;
                default: continue;
            }

            for (int j = 0; j < count; j++)
            {
                if (++i >= tokens.Count ||
                    !DropRules.DropNumber(tokens[i], out double v) ||
                    !double.IsFinite(v) || v < 0 || v > uint.MaxValue)
                {
                    return false;
                }

                if (isInteger)
                {
                    if (Math.Floor(v) != v)
                        return false;
                    uint iv = (uint)v;
                    switch (bit)
                    {
                        case 1: parsed.Maximum = iv; break;
                        case 2: parsed.Minimum = iv; break;
                        case 4: parsed.Base = iv; break;
                        case 8: parsed.Rising = iv; break;
                    }
                }
                else
                {
                    double rate = v / 10000.0;
                    switch (bit)
                    {
                        case 16: parsed.Reduce = rate; break;
                        case 32: parsed.Level[j] = rate; break;
                        case 64: parsed.Difficulty[j] = rate; break;
                        case 128: parsed.Members[j] = rate; break;
                        case 256: parsed.Ancient = rate; break;
                    }
                }
            }
            seen |= bit;
        }

        if (seen != 511 || parsed.Maximum == 0 || parsed.Maximum > int.MaxValue ||
            parsed.Minimum > parsed.Base || parsed.Base > parsed.Maximum || parsed.Reduce > 1.0)
        {
            return false;
        }

        Maximum = parsed.Maximum;
        Minimum = parsed.Minimum;
        Base = parsed.Base;
        Rising = parsed.Rising;
        Reduce = parsed.Reduce;
        Ancient = parsed.Ancient;
        Level = parsed.Level;
        Difficulty = parsed.Difficulty;
        Members = parsed.Members;
        return true;
    }
}

/// <summary>
/// 队伍随机深渊派对能量累计与触发运行时状态（对应 hell_party.h / data/hell_party.cpp: HellPartyProgress）。
/// </summary>
public sealed class HellPartyProgress
{
    private readonly object _lock = new();
    private readonly HellPartyRules _rules = new();
    private double _value;

    public bool Initialize(PvfReader pvf)
    {
        lock (_lock)
        {
            if (_rules.Maximum != 0)
                return true;
            if (!_rules.Load(pvf.ReadText("etc/hellparty.etc")))
                return false;
            _value = _rules.Base;
            return true;
        }
    }

    public uint Percent()
    {
        lock (_lock)
        {
            return _rules.Maximum != 0 ? (uint)(_value * 100.0 / _rules.Maximum) : 0u;
        }
    }

    public bool Roll()
    {
        lock (_lock)
        {
            if (_rules.Maximum == 0)
                return false;
            uint roll = DungeonRandom.NextUInt32Inclusive(Random.Shared, 0, 99);
            bool selected = (uint)_value >= roll;
            DnfLog.Info("server", $"Citris random-hell roll value={_value:F6} roll={roll} selected={(selected ? 1 : 0)}");
            return selected;
        }
    }

    public void Reset()
    {
        lock (_lock)
        {
            _value = _rules.Base;
        }
    }

    public void Reduce()
    {
        lock (_lock)
        {
            if (_rules.Maximum == 0)
                return;
            double before = _value;
            _value = Math.Max((double)_rules.Minimum, _value * _rules.Reduce);
            DnfLog.Info("server", $"Citris random-hell reduce before={before:F6} after={_value:F6} rate={_rules.Reduce:F6}");
        }
    }

    public void Grow(byte members, byte difficulty, uint levelDifference, bool ancient)
    {
        lock (_lock)
        {
            if (_rules.Maximum == 0 || members < 2 || members > 4 || difficulty > 3)
                return;
            int band = levelDifference <= 10 ? 0 : levelDifference <= 19 ? 1 : 2;
            double gain = _rules.Rising * _rules.Level[band] *
                          (1.0 + _rules.Difficulty[difficulty] + _rules.Members[members - 1] + (ancient ? _rules.Ancient : 0.0));
            double before = _value;
            _value = Math.Min((double)_rules.Maximum, _value + gain);
            DnfLog.Info("server", $"Citris random-hell grow before={before:F6} after={_value:F6} gain={gain:F6} members={members} difficulty={difficulty} levelDifference={levelDifference} ancient={(ancient ? 1 : 0)}");
        }
    }
}

/// <summary>
/// 深渊派对难度抽选与封印房间深渊怪物波次注入（对应 hell_party.h / data/hell_party.cpp）。
/// </summary>
public static class HellPartyRoomBuilder
{
    private readonly record struct HellDifficultyRule(byte Drops, ushort Experience, uint Weight);

    private sealed class HellGroup
    {
        public byte Difficulty { get; set; }
        public List<(ushort TemplateId, byte IsApc)> Members { get; } = [];
    }

    private static bool ReadHellGroups(
        PvfReader pvf,
        bool ticket,
        out SortedDictionary<byte, HellDifficultyRule> rules,
        out Dictionary<ushort, HellGroup> groups)
    {
        rules = new SortedDictionary<byte, HellDifficultyRule>();
        groups = new Dictionary<ushort, HellGroup>();

        var tokens = PvfScriptHelpers.ItemScriptTokens(pvf.ReadText("etc/hellparty.etc"));
        int pos = 0;

        bool ReadNum(out uint val, uint maximum)
        {
            val = 0;
            if (pos >= tokens.Count)
                return false;
            if (!DropRules.DropNumber(tokens[pos++], out double v) ||
                v < 0 || v > maximum || Math.Floor(v) != v)
            {
                return false;
            }
            val = (uint)v;
            return true;
        }

        bool ReadGrade(out byte val)
        {
            val = 0;
            if (pos >= tokens.Count)
                return false;
            string t = tokens[pos++];
            if (t.Length != 3 || t[0] != '`' || t[2] != '`' || t[1] is < 'A' or > 'E')
                return false;
            val = (byte)(t[1] - 'A' + 1);
            return true;
        }

        uint groupId = 0;
        while (pos < tokens.Count)
        {
            string tag = tokens[pos++];
            if (tag == "[difficulty]")
            {
                if (!ReadNum(out uint count, 5) || count == 0)
                    return false;
                for (uint i = 0; i < count; i++)
                {
                    if (!ReadGrade(out byte d) ||
                        !ReadNum(out uint drops, byte.MaxValue) ||
                        !ReadNum(out uint exp, ushort.MaxValue) ||
                        !ReadNum(out uint randomWeight, 100) ||
                        !ReadNum(out uint paidWeight, 100) ||
                        exp == 0 ||
                        !rules.TryAdd(d, new HellDifficultyRule((byte)drops, (ushort)exp, ticket ? paidWeight : randomWeight)))
                    {
                        return false;
                    }
                }
            }
            else if (tag == "[group index]")
            {
                if (!ReadNum(out groupId, ushort.MaxValue) || groupId == 0)
                    return false;
            }
            else if (tag == "[group]")
            {
                var g = new HellGroup();
                if (groupId == 0 || !ReadGrade(out byte diff))
                    return false;
                g.Difficulty = diff;

                while (pos < tokens.Count && tokens[pos] != "[/group]")
                {
                    if (!ReadNum(out uint id, ushort.MaxValue) || id == 0 ||
                        !ReadNum(out uint apc, 1) ||
                        g.Members.Count >= 16)
                    {
                        return false;
                    }
                    g.Members.Add(((ushort)id, (byte)apc));
                }
                if (pos >= tokens.Count || g.Members.Count == 0 || !groups.TryAdd((ushort)groupId, g))
                    return false;
                pos++;
            }
        }

        return rules.Count > 0 && groups.Count > 0;
    }

    private static bool ChooseDifficulty(SortedDictionary<byte, HellDifficultyRule> rules, ref byte selectedDifficulty)
    {
        if (selectedDifficulty == 0)
        {
            uint total = 0;
            foreach (var r in rules)
                total += r.Value.Weight;
            if (total != 100)
                return false;

            uint roll = DungeonRandom.NextUInt32Inclusive(Random.Shared, 1, total);
            foreach (var r in rules)
            {
                if (roll <= r.Value.Weight)
                {
                    selectedDifficulty = r.Key;
                    break;
                }
                roll -= r.Value.Weight;
            }
        }
        return rules.ContainsKey(selectedDifficulty);
    }

    public static bool SelectHellDifficulty(PvfReader pvf, bool ticket, ref byte difficulty) =>
        ReadHellGroups(pvf, ticket, out var rules, out _) && ChooseDifficulty(rules, ref difficulty);

    public static bool PrepareHellRoom(
        PvfReader pvf,
        TutorialDungeonDefinition room,
        IReadOnlyList<BuildingHellChoice> choices,
        ref byte difficulty,
        bool ticket)
    {
        if (choices.Count == 0 || !ReadHellGroups(pvf, ticket, out var rules, out var groups))
            return false;

        byte selectedDifficulty = difficulty;
        if (!ChooseDifficulty(rules, ref selectedDifficulty) ||
            !rules.TryGetValue(selectedDifficulty, out var rule))
        {
            return false;
        }

        var waves = new SortedDictionary<byte, List<BuildingHellChoice>>();
        foreach (var choice in choices)
        {
            if (!groups.TryGetValue(choice.Group, out var group))
                return false;
            if (group.Difficulty == selectedDifficulty && choice.Weight != 0)
            {
                if (!waves.TryGetValue(choice.Wave, out var waveList))
                {
                    waveList = [];
                    waves[choice.Wave] = waveList;
                }
                waveList.Add(choice);
            }
        }

        if (waves.Count == 0)
            return false;

        var monsters = new List<DungeonMonsterDefinition>(room.Monsters);
        uint placement = (uint)monsters.Count;
        string aiCharacterList = pvf.ReadText("aicharacter/aicharacter.lst");
        string monsterList = pvf.ReadText("monster/monster.lst");

        foreach (var wave in waves)
        {
            ulong total = 0;
            foreach (var choice in wave.Value)
                total += choice.Weight;
            if (total == 0)
                return false;

            ulong roll = DungeonRandom.NextUInt64Inclusive(Random.Shared, 1, total);
            foreach (var choice in wave.Value)
            {
                if (roll > choice.Weight)
                {
                    roll -= choice.Weight;
                    continue;
                }

                var group = groups[choice.Group];
                foreach (var member in group.Members)
                {
                    if (monsters.Count >= byte.MaxValue)
                        return false;
                    string listText = member.IsApc != 0 ? aiCharacterList : monsterList;
                    if (!PvfScriptHelpers.FindListPath(listText, member.TemplateId, out _))
                        return false;

                    monsters.Add(new DungeonMonsterDefinition
                    {
                        TemplateId = member.TemplateId,
                        Level = room.BasisLevel,
                        RelativeLevel = false,
                        LevelParameter = room.BasisLevel,
                        Kind = member.IsApc != 0 ? (byte)5 : (byte)0,
                        SpecialObjectIndex = 0,
                        PlacementIndex = placement++,
                        HellWave = wave.Key,
                        HellGroup = choice.Group,
                        HellExperience = rule.Experience,
                        SpecificDropCount = rule.Drops,
                    });
                }

                DnfLog.Info("server", $"Citris hell group map={room.MapId} difficulty={selectedDifficulty} wave={wave.Key} group={choice.Group} members={group.Members.Count}");
                break;
            }
        }

        if (room.BasisLevel == 0)
            return false;

        room.Monsters = monsters;
        room.HellEnabled = true;
        room.HellDifficulty = selectedDifficulty;
        difficulty = selectedDifficulty;
        return true;
    }
}

/// <summary>
/// 地下城选图界面组队成员快照项（解耦会话连接结构，对应 hell_selection.h 中对 PartyEntryMember 的访问）。
/// </summary>
public sealed class HellSelectionPartyMember
{
    public bool Connected { get; set; }
    public ushort ActorId { get; set; }
    public long AccountId { get; set; }
    public ushort Slot { get; set; }
    public long CharacterId { get; set; }
    public string Name { get; set; } = string.Empty;
}

/// <summary>
/// s175：105度深渊召唤活动（GM 活动 10#）规则。
/// 8+2 共 10 张图：洛兰 1、洛兰深处 2（2 张）+ 格兰之森 3/4/5/6/7/8/9/1000（8 张）。
/// 活动开启（EventEffects.HellSummon）才允许这 10 张图进入深渊派对；每次进入每人扣 200,000 金币
/// （管家「免门票模式」只免 [item condition] 深渊邀请函，不豁免这笔金币）。活动关闭一律拒绝进入。
/// 其余 40 张原版深渊图完全不受本规则影响。
/// </summary>
public static class HellSummonRules
{
    /// <summary>每次进入这 10 张图深渊派对的单人金币费用。</summary>
    public const uint EntryGoldCost = 200000;

    /// <summary>8+2 十张深渊图 dungeon id：洛兰 1、洛兰深处 2、格兰之森 3..9 与 1000。</summary>
    public static bool IsSummonDungeon(ushort dungeonId) =>
        dungeonId is 1 or 2 or 3 or 4 or 5 or 6 or 7 or 8 or 9 or 1000;

    /// <summary>构造一条系统提示（NOTI 12，与深渊缺门票提示同格式，客户端显示在聊天/系统提示区）。</summary>
    public static bool BuildNotice(string message, out WireFrame notice)
    {
        notice = new WireFrame();
        if (!ClientText.EncodeClientText(message, 255, out byte[] text))
            return false;

        var buf = new ByteBuffer(8 + text.Length);
        buf.U8(0);
        buf.U16(0);
        buf.U8(0);
        buf.U32((uint)text.Length);
        buf.Append(text);
        notice = new WireFrame
        {
            Type = 0,
            ProtocolId = 12,
            Body = buf.Raw(),
        };
        return true;
    }
}

/// <summary>
/// 地下城选图界面（Notification 27）、深渊派对前置任务/门票校验与提示通知构建规则（对应 hell_selection.h）。
/// </summary>
public static class HellSelectionRules
{
    public delegate bool ClaimDifficultyNoticeDelegate(long accountId, long characterId, out bool show);
    public delegate bool TryGetCharacterDelegate(long accountId, ushort slot, out CharacterRecord character);
    public delegate bool TryReadAltarEntryCountsDelegate(long characterId, out uint daily, out uint weekly);

    /// <summary>
    /// A66 GameWorld::GetWorldMapIndex：根据城镇脚本与区域编号查找副本传送门对应的世界地图 ID。
    /// </summary>
    public static ushort SelectionWorldMap(string townScript, byte area)
    {
        var tokens = PvfScriptHelpers.ItemScriptTokens(townScript);
        for (int i = 0; i + 1 < tokens.Count; i++)
        {
            if (tokens[i] != "[area]")
                continue;
            if (!PvfScriptHelpers.CommerceNumber(tokens[++i], out uint index))
                return 0;
            for (i++; i < tokens.Count && tokens[i] != "[/area]"; i++)
            {
                if (index == area && tokens[i] == "`[dungeon gate]`" && i + 1 < tokens.Count)
                {
                    return PvfScriptHelpers.CommerceNumber(tokens[i + 1], out uint world) && world <= ushort.MaxValue
                        ? (ushort)world
                        : (ushort)0;
                }
            }
        }
        return 0;
    }

    public static bool ClaimSelectionDifficultyNotice(
        PvfReader? pvf,
        long account,
        CharacterRecord leader,
        ClaimDifficultyNoticeDelegate claimNotice,
        out bool show)
    {
        show = false;
        if (pvf is null)
            return true;

        if (!PvfScriptHelpers.FindListPath(pvf.ReadText("town/town.lst"), leader.Town, out string townPath))
            return true;
        ushort world = SelectionWorldMap(pvf.ReadText("town/" + PvfScriptHelpers.LowerPath(townPath)), leader.Area);
        if (world == 0 || !PvfScriptHelpers.FindListPath(pvf.ReadText("worldmap/worldmap.lst"), world, out string worldPath))
            return true;

        var fields = DungeonScriptParser.ReadQuestFields(pvf.ReadText("worldmap/" + PvfScriptHelpers.LowerPath(worldPath)));
        if (!DungeonScriptParser.QuestNumbers(fields, "[dungeon]", out var dungeons) ||
            dungeons.Count == 0 || (dungeons.Count % 2) != 0)
        {
            return true;
        }

        string dungeonList = pvf.ReadText("dungeon/dungeon.lst");
        for (int i = 0; i < dungeons.Count; i += 2)
        {
            if (dungeons[i] <= 0 || dungeons[i] > ushort.MaxValue ||
                !PvfScriptHelpers.FindListPath(dungeonList, (uint)dungeons[i], out string path))
            {
                return true;
            }
            var dungeonFields = DungeonScriptParser.ReadQuestFields(pvf.ReadText("dungeon/" + PvfScriptHelpers.LowerPath(path)));
            var dtype = DungeonScriptParser.QuestValues(dungeonFields, "[dungeon type]");
            if (dtype.Count == 1 && dtype[0] == "`tower of death`")
                return true;
        }

        if (!claimNotice(account, leader.CharacterId, out show))
            return false;

        if (show)
            DnfLog.Info("server", $"Citris dungeon difficulty sharing notice character={leader.CharacterId} world={world} persisted=1");

        return true;
    }

    public static byte[] BuildHellSelection(
        PvfReader? pvf,
        CharacterRecord leader,
        Func<long, IReadOnlyCollection<ushort>> getCompletedQuests,
        TryReadAltarEntryCountsDelegate readAltarCounts,
        TryGetCharacterDelegate? getCharacter = null,
        ushort? soloOnlineActorId = null,
        uint percent = 0,
        IReadOnlyList<HellSelectionPartyMember>? partyMembers = null,
        byte soloSlot = 0,
        bool difficultyNotice = false,
        bool extremeAltarMod = false) =>
        BuildHellSelection(
            pvf, leader, getCompletedQuests, readAltarCounts, out _,
            getCharacter, soloOnlineActorId, percent, partyMembers, soloSlot, difficultyNotice, extremeAltarMod);

    public static byte[] BuildHellSelection(
        PvfReader? pvf,
        CharacterRecord leader,
        Func<long, IReadOnlyCollection<ushort>> getCompletedQuests,
        TryReadAltarEntryCountsDelegate readAltarCounts,
        out bool regionHasHell,
        TryGetCharacterDelegate? getCharacter = null,
        ushort? soloOnlineActorId = null,
        uint percent = 0,
        IReadOnlyList<HellSelectionPartyMember>? partyMembers = null,
        byte soloSlot = 0,
        bool difficultyNotice = false,
        bool extremeAltarMod = false)
    {
        bool enabled = false;
        List<int> required = [];
        List<ushort> altars = [];
        ushort world = 0;

        if (pvf is not null &&
            PvfScriptHelpers.FindListPath(pvf.ReadText("town/town.lst"), leader.Town, out string townPath))
        {
            world = SelectionWorldMap(pvf.ReadText("town/" + PvfScriptHelpers.LowerPath(townPath)), leader.Area);
            if (world != 0 && PvfScriptHelpers.FindListPath(pvf.ReadText("worldmap/worldmap.lst"), world, out string worldPath))
            {
                var fields = DungeonScriptParser.ReadQuestFields(pvf.ReadText("worldmap/" + PvfScriptHelpers.LowerPath(worldPath)));
                enabled = DungeonScriptParser.QuestNumbers(fields, "[hell dungeon]", out var flag) &&
                          flag.Count == 1 && flag[0] == 1 &&
                          DungeonScriptParser.QuestNumbers(fields, "[hell quest]", out required);
                foreach (int quest in required)
                {
                    if (quest <= 0 || quest > ushort.MaxValue)
                        enabled = false;
                }

                if (DungeonScriptParser.QuestNumbers(fields, "[dungeon]", out var dungeons) && (dungeons.Count % 2) == 0)
                {
                    string dungeonList = pvf.ReadText("dungeon/dungeon.lst");
                    for (int i = 0; i < dungeons.Count; i += 2)
                    {
                        if (dungeons[i] > 0 && dungeons[i] <= ushort.MaxValue &&
                            PvfScriptHelpers.FindListPath(dungeonList, (uint)dungeons[i], out string path) &&
                            DungeonScriptParser.QuestNumbers(
                                DungeonScriptParser.ReadQuestFields(pvf.ReadText("dungeon/" + PvfScriptHelpers.LowerPath(path))),
                                "[blood dungeon]",
                                out var blood) &&
                            blood.Count == 1 && blood[0] == 1)
                        {
                            altars.Add((ushort)dungeons[i]);
                        }
                    }
                }

#if !VANILLA
                // s284：WebGM MOD 开关「极限祭坛」。ACT8 原版 Towers.wdm 把 11006 注释掉，
                // 打开开关时按协议 27 的 blood 列表动态注入；关闭时剔除 11006，只保留死亡之塔 / 迷妄之塔。
                if (world == ModSwitches.ExtremeAltarWorldMap)
                {
                    if (extremeAltarMod)
                    {
                        if (!altars.Contains(ModSwitches.ExtremeAltarDungeonId) &&
                            PvfScriptHelpers.FindListPath(pvf.ReadText("dungeon/dungeon.lst"), ModSwitches.ExtremeAltarDungeonId, out string altarPath) &&
                            DungeonScriptParser.QuestNumbers(
                                DungeonScriptParser.ReadQuestFields(pvf.ReadText("dungeon/" + PvfScriptHelpers.LowerPath(altarPath))),
                                "[blood dungeon]",
                                out var altarBlood) &&
                            altarBlood.Count == 1 && altarBlood[0] == 1)
                        {
                            altars.Add(ModSwitches.ExtremeAltarDungeonId);
                        }
                    }
                    else
                    {
                        altars.RemoveAll(static id => id == ModSwitches.ExtremeAltarDungeonId);
                    }
                }
#endif
            }
        }

        regionHasHell = enabled;
        var missing = new List<ushort>();

        void CheckMember(long characterId, ushort slot)
        {
            var completed = getCompletedQuests(characterId);
            foreach (int quest in required)
            {
                if (!completed.Contains((ushort)quest))
                {
                    missing.Add(slot);
                    break;
                }
            }
        }

        if (enabled)
        {
            if (partyMembers is not null)
            {
                for (ushort slot = 0; slot < partyMembers.Count; slot++)
                {
                    if (partyMembers[slot].Connected)
                        CheckMember(partyMembers[slot].CharacterId, slot);
                }
            }
            else
            {
                CheckMember(leader.CharacterId, soloSlot);
            }
        }

        var output = new ByteBuffer(64);
        output.U32(percent);
        output.U8(enabled && missing.Count == 0 ? (byte)1 : (byte)0);
        output.U8(0);

        var bloodBuf = new ByteBuffer();
        byte memberCount = 0;
        AltarAdmissionRules? admission = null;
        bool bloodValid = pvf is not null &&
                          altars.Count is > 0 and <= 255 &&
                          AltarRules.ReadAltarAdmissionRules(pvf.ReadText("etc/serverparameter.etc"), out admission);
        admission ??= new AltarAdmissionRules();

        bool AppendBlood(CharacterRecord member, ushort actor)
        {
            if (!readAltarCounts(member.CharacterId, out uint daily, out uint weekly) ||
                !admission.Fee(member.Level, daily, out uint fee))
            {
                return false;
            }
            bloodBuf.U16(actor);
            bloodBuf.U8((byte)altars.Count);
            foreach (ushort dungeon in altars)
            {
                bloodBuf.U16(dungeon);
                bloodBuf.U32(fee);
                bloodBuf.U32(daily);
                bloodBuf.U32(weekly);
            }
            memberCount++;
            return true;
        }

        if (bloodValid)
        {
            if (partyMembers is not null)
            {
                if (getCharacter is null)
                {
                    bloodValid = false;
                }
                else
                {
                    foreach (var member in partyMembers)
                    {
                        if (!member.Connected)
                            continue;
                        if (!getCharacter(member.AccountId, member.Slot, out var current) ||
                            current.CharacterId != member.CharacterId ||
                            !AppendBlood(current, member.ActorId))
                        {
                            bloodValid = false;
                            break;
                        }
                    }
                }
            }
            else
            {
                bloodValid = soloOnlineActorId.HasValue && AppendBlood(leader, soloOnlineActorId.Value);
            }
        }

        output.U8(bloodValid ? memberCount : (byte)0);
        if (bloodValid)
            output.Append(bloodBuf.Raw());
        output.U32(bloodValid ? admission.Jackpot : 0u);
        output.U8(difficultyNotice ? (byte)1 : (byte)0);

        DnfLog.Info("server", $"Citris hell selection character={leader.CharacterId} town={leader.Town} area={leader.Area} enabled={(enabled ? 1 : 0)} missing={missing.Count} world={world} altars={altars.Count} extreme_altar_mod={(extremeAltarMod ? 1 : 0)}");
        return output.Raw();
    }

    public static bool BuildHellLevelGapMessage(byte minimum, byte maximum, out byte[] body)
    {
        body = [];
        if (maximum <= minimum || maximum - minimum <= 8)
            return false;

        string message = $"队伍最高{maximum}级、最低{minimum}级，等级差{maximum - minimum}级，超过8级，无法开启深渊派对。";
        if (!ClientText.EncodeClientText(message, 255, out byte[] text))
            return false;

        var buf = new ByteBuffer(8 + text.Length);
        buf.U8(0);
        buf.U16(0);
        buf.U8(0);
        buf.U32((uint)text.Length);
        buf.Append(text);
        body = buf.Raw();
        return true;
    }

    public static bool BuildHellLevelGapMessage(byte minimum, byte maximum, out WireFrame notice)
    {
        if (!BuildHellLevelGapMessage(minimum, maximum, out byte[] body))
        {
            notice = new WireFrame();
            return false;
        }
        notice = new WireFrame
        {
            Type = 0,
            ProtocolId = 12,
            Body = body,
        };
        return true;
    }

    public static List<ushort> MissingHellTickets(
        IReadOnlyList<EntryItemCost> costs,
        long soloCharacter,
        ushort soloSlot,
        IReadOnlyList<HellSelectionPartyMember>? partyMembers,
        Func<long, IReadOnlyList<CharacterItem>> listItems,
        Func<long, bool>? isGmAccount = null,
        long? nowUnixSeconds = null)
    {
        long now = nowUnixSeconds ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var missing = new List<ushort>();

        void Check(long characterId, ushort slot)
        {
            var items = listItems(characterId);
            var consumed = new SortedDictionary<uint, ulong>();
            var required = new SortedDictionary<uint, ulong>();
            var owned = new Dictionary<uint, ulong>();

            foreach (var item in items)
            {
                if (item.Space == 0 && item.SlotIndex >= 3 && (item.ExpiresAt == 0 || item.ExpiresAt > now))
                    owned[item.ItemKey] = owned.GetValueOrDefault(item.ItemKey) + item.ItemCount;
            }

            foreach (var cost in costs)
            {
                uint chosenItem = cost.Item;
                uint chosenCount = cost.Count;
                bool chosenConsume = cost.Consume;
                if (cost.PreferredItem != 0 && owned.GetValueOrDefault(cost.PreferredItem) >= cost.PreferredCount)
                {
                    chosenItem = cost.PreferredItem;
                    chosenCount = cost.PreferredCount;
                    chosenConsume = cost.PreferredConsume;
                }

                if (chosenConsume)
                    consumed[chosenItem] = consumed.GetValueOrDefault(chosenItem) + chosenCount;
                else
                    required[chosenItem] = Math.Max(required.GetValueOrDefault(chosenItem), chosenCount);
            }
            foreach (var kv in consumed)
                required[kv.Key] = Math.Max(required.GetValueOrDefault(kv.Key), kv.Value);

            foreach (var kv in required)
            {
                if (owned.GetValueOrDefault(kv.Key) < kv.Value)
                {
                    missing.Add(slot);
                    break;
                }
            }
        }

        if (partyMembers is not null)
        {
            for (ushort slot = 0; slot < partyMembers.Count; slot++)
            {
                var member = partyMembers[slot];
                if (member.Connected && (isGmAccount is null || !isGmAccount(member.AccountId)))
                    Check(member.CharacterId, slot);
            }
        }
        else
        {
            Check(soloCharacter, soloSlot);
        }

        return missing;
    }

    public static bool BuildHellEntryMessages(
        PvfReader? pvf,
        IReadOnlyList<EntryItemCost> costs,
        CharacterRecord solo,
        IReadOnlyList<ushort> missing,
        IReadOnlyList<HellSelectionPartyMember>? partyMembers,
        Func<long, IReadOnlyList<CharacterItem>> listItems,
        out List<WireFrame> messages,
        long? nowUnixSeconds = null)
    {
        messages = [];
        if (pvf is null)
            return false;

        if (!ClientText.EncodeClientText("玩家[", 32, out byte[] prefix) ||
            !ClientText.EncodeClientText("]缺少[", 32, out byte[] middle) ||
            !ClientText.EncodeClientText("个，无法进入深渊派对。", 64, out byte[] suffix))
        {
            return false;
        }

        long now = nowUnixSeconds ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        string stackableList = pvf.ReadText("stackable/stackable.lst");

        foreach (ushort slot in missing)
        {
            long id = solo.CharacterId;
            string name = solo.Name;
            if (partyMembers is not null)
            {
                if (slot >= partyMembers.Count || !partyMembers[slot].Connected)
                {
                    messages.Clear();
                    return false;
                }
                id = partyMembers[slot].CharacterId;
                name = partyMembers[slot].Name;
            }

            if (!ClientText.EncodeClientText(name, 64, out byte[] nameBytes))
            {
                messages.Clear();
                return false;
            }

            var consumed = new SortedDictionary<uint, ulong>();
            var required = new SortedDictionary<uint, ulong>();
            var owned = new Dictionary<uint, ulong>();

            foreach (var item in listItems(id))
            {
                if (item.Space == 0 && item.SlotIndex >= 3 && (item.ExpiresAt == 0 || item.ExpiresAt > now))
                    owned[item.ItemKey] = owned.GetValueOrDefault(item.ItemKey) + item.ItemCount;
            }

            foreach (var cost in costs)
            {
                uint chosenItem = cost.Item;
                uint chosenCount = cost.Count;
                bool chosenConsume = cost.Consume;
                if (cost.PreferredItem != 0 && owned.GetValueOrDefault(cost.PreferredItem) >= cost.PreferredCount)
                {
                    chosenItem = cost.PreferredItem;
                    chosenCount = cost.PreferredCount;
                    chosenConsume = cost.PreferredConsume;
                }

                if (chosenConsume)
                    consumed[chosenItem] = consumed.GetValueOrDefault(chosenItem) + chosenCount;
                else
                    required[chosenItem] = Math.Max(required.GetValueOrDefault(chosenItem), chosenCount);
            }
            foreach (var kv in consumed)
                required[kv.Key] = Math.Max(required.GetValueOrDefault(kv.Key), kv.Value);

            foreach (var kv in required)
            {
                ulong have = owned.GetValueOrDefault(kv.Key);
                if (have >= kv.Value)
                    continue;

                byte[] itemNameBytes = [];
                bool nameResolved = false;
                if (PvfScriptHelpers.FindListPath(stackableList, kv.Key, out string path))
                {
                    var names = DungeonScriptParser.QuestValues(
                        DungeonScriptParser.ReadQuestFields(pvf.ReadText("stackable/" + PvfScriptHelpers.LowerPath(path))),
                        "[name]");
                    if (names.Count == 1 && PvfScriptHelpers.PvfClientTextBytes(pvf, names[0], out itemNameBytes))
                    {
                        nameResolved = true;
                        DnfLog.Info("server", $"Citris hell ticket name item={kv.Key} token={names[0]} bytes={itemNameBytes.Length}");
                    }
                }

                if (!nameResolved)
                {
                    DnfLog.Warn("server", $"Citris hell ticket name fallback item={kv.Key}");
                    string fallbackName = $"item {kv.Key}";
                    if (!ClientText.EncodeClientText(fallbackName, 64, out itemNameBytes) || itemNameBytes.Length == 0)
                        itemNameBytes = System.Text.Encoding.ASCII.GetBytes(fallbackName);
                }

                byte[] countAscii = System.Text.Encoding.ASCII.GetBytes((kv.Value - have).ToString());
                int totalLen = prefix.Length + nameBytes.Length + middle.Length + itemNameBytes.Length + 1 + countAscii.Length + suffix.Length;
                if (totalLen >= 256)
                {
                    DnfLog.Warn("server", $"Citris hell ticket message too long item={kv.Key} len={totalLen}");
                    continue;
                }

                var textBytes = new ByteBuffer(totalLen);
                textBytes.Append(prefix);
                textBytes.Append(nameBytes);
                textBytes.Append(middle);
                textBytes.Append(itemNameBytes);
                textBytes.U8((byte)']');
                textBytes.Append(countAscii);
                textBytes.Append(suffix);

                byte[] rawText = textBytes.Raw();
                var body = new ByteBuffer(8 + rawText.Length);
                body.U8(0);
                body.U16(0);
                body.U8(0);
                body.U32((uint)rawText.Length);
                body.Append(rawText);

                messages.Add(new WireFrame
                {
                    Type = 0,
                    ProtocolId = 12,
                    Body = body.Raw(),
                });
            }
        }

        return messages.Count > 0;
    }
}

/// <summary>
/// 死亡之塔/迷妄之塔通关排行记录（对应 tower_reward.h / data/tower_reward_store.cpp: TowerRecord）。
/// </summary>
public sealed class TowerRecord
{
    public long CharacterId { get; set; }
    public string Name { get; set; } = string.Empty;
    public byte[]? EncodedName { get; set; }
    public byte Job { get; set; }
    public byte Grow { get; set; }
    public ushort Floor { get; set; }
    public uint Milliseconds { get; set; }
    public uint Rank { get; set; }

    public TowerRecord Clone()
    {
        var copy = (TowerRecord)MemberwiseClone();
        if (EncodedName is not null)
            copy.EncodedName = (byte[])EncodedName.Clone();
        return copy;
    }
}

/// <summary>
/// 高塔奖励持久化提交单（对应 tower_reward.h / data/tower_reward_store.cpp: TowerRewardCommit）。
/// </summary>
public sealed class TowerRewardCommit
{
    public long Run { get; set; }
    public ushort Dungeon { get; set; }
    public TowerRecord Record { get; set; } = new();
    public uint Experience { get; set; }
    public IReadOnlyList<uint>? Thresholds { get; set; }
}

/// <summary>
/// 会话内高塔结算阶段状态机数据（对应 tower_reward.h: TowerRewardState）。
/// </summary>
public sealed class TowerRewardState
{
    public byte Phase { get; set; }
    public byte PreviousLevel { get; set; }
    public ulong Deadline { get; set; }
    public long Run { get; set; }
    public uint Experience { get; set; }
    public List<GeneratedDrop> Cards { get; set; } = [];
    public List<CharacterItem> Delivered { get; set; } = [];
}

/// <summary>
/// 高塔单层结算概率、金币/经验权重及翻牌张数规则（对应 tower_reward.h: TowerRewardRules）。
/// </summary>
public sealed class TowerRewardRules
{
    public double GoldProbability { get; set; }
    public double ItemProbability { get; set; }
    public double GoldWeight { get; set; }
    public double ExpWeight { get; set; }
    public byte Cards { get; set; }
}

/// <summary>
/// 高塔记录比较、奖励规则解析与翻牌抽取逻辑（对应 tower_reward.h 及 data/tower_rewards.cpp）。
/// </summary>
public static class TowerRewardHelper
{
    public static bool BetterTowerRecord(TowerRecord a, TowerRecord b) =>
        a.Floor > b.Floor || (a.Floor == b.Floor && a.Milliseconds < b.Milliseconds);

    public static bool ReadTowerRewardRules(
        string script,
        string dungeon,
        ushort floor,
        uint recordBonus,
        out TowerRewardRules result)
    {
        result = new TowerRewardRules();
        var fields = DropRules.ReadDropSections(script);
        var probabilities = DropRules.DropNumbers(fields, "[reward item prob]");
        var gold = DropRules.DropNumbers(fields, "[reward gold weight]");
        var experience = DropRules.DropNumbers(fields, "[reward exp weight]");
        var cards = DropRules.DropNumbers(fields, "[reward card num]");
        var maximum = DropRules.DropNumbers(DropRules.ReadDropSections(dungeon), "[tower max clear item num]");

        if (floor == 0 || floor > experience.Count || floor > cards.Count ||
            probabilities.Count != 3 || gold.Count != 1 || maximum.Count != 1 || recordBonus > 3)
        {
            return false;
        }

        foreach (double v in probabilities)
        {
            if (!double.IsFinite(v) || v < 0 || v > 1000)
                return false;
        }

        if (!double.IsFinite(gold[0]) || gold[0] < 0 ||
            !double.IsFinite(experience[floor - 1]) || experience[floor - 1] < 0 ||
            cards[floor - 1] < 0 || cards[floor - 1] > 255 || Math.Floor(cards[floor - 1]) != cards[floor - 1] ||
            maximum[0] < 0 || maximum[0] > 255 || Math.Floor(maximum[0]) != maximum[0])
        {
            return false;
        }

        ushort scale = Math.Min(floor, (ushort)10);
        result.GoldProbability = probabilities[0] * scale;
        result.ItemProbability = (probabilities[0] + probabilities[1]) * scale;
        result.GoldWeight = (float)gold[0];
        result.ExpWeight = (float)experience[floor - 1];
        result.Cards = (byte)Math.Min(10.0, Math.Min(maximum[0], cards[floor - 1] + recordBonus));
        return true;
    }

    /// <summary>
    /// 抽取死亡之塔/极限祭坛通用结算翻牌（对应 data/tower_rewards.cpp: GameServices::RollTowerCards）。
    /// </summary>
    public static bool RollTowerCards(
        DropRules dropRules,
        string clearRewardScript,
        double rank1Bonus,
        Func<uint, bool> isEquipmentAllowed,
        byte level,
        TowerRewardRules rules,
        Random rng,
        out List<GeneratedDrop> cards)
    {
        cards = [];
        if (level == 0 || rules.Cards > 10)
            return false;

        var clear = DropRules.ReadDropSections(clearRewardScript);
        var difficulty = DropRules.DropNumbers(clear, "[dungeon difficulty gold drop bonusrate]");
        var party = DropRules.DropNumbers(clear, "[party member drop bonusrate]");
        if (difficulty.Count != 4 || party.Count != 4 ||
            !dropRules.Gold.TryGetValue(level, out var gold) || gold.Spread > 100)
        {
            return false;
        }

        double multiplier = difficulty[0] * party[0] * (1.0 + rank1Bonus);
        ulong unit = 175UL * gold.Base / 1000UL;
        double baseGold = Math.Floor(Math.Floor((double)(unit * 7UL / 2UL) * multiplier) / 2.0 * multiplier);
        if (!double.IsFinite(baseGold) || baseGold < 0 || baseGold > int.MaxValue)
            return false;

        for (uint i = 0; i < rules.Cards; i++)
        {
            var card = new GeneratedDrop
            {
                ItemId = uint.MaxValue,
                AddInfo = 0,
            };
            uint roll = DungeonRandom.NextUInt32Inclusive(rng, 0, 999);
            if (roll < rules.GoldProbability)
            {
                int spread = (int)gold.Spread;
                double amount = Math.Floor(
                    Math.Floor(baseGold * (100 + DungeonRandom.NextInt32Inclusive(rng, -spread, spread)) / 100.0) *
                    rules.GoldWeight);
                if (!double.IsFinite(amount) || amount < 0 || amount > int.MaxValue)
                {
                    cards.Clear();
                    return false;
                }
                card.ItemId = 0;
                card.AddInfo = (uint)amount;
            }
            else if (roll < rules.ItemProbability)
            {
                if (!ClearRewardRules.RollClearEquipment(dropRules, clear, level, 0, 1.0, "`default`", rng, out var equipment))
                {
                    cards.Clear();
                    return false;
                }
                if (equipment.ItemId != 0)
                {
                    if (PvfScriptHelpers.IsTowerTemporaryItem(equipment.ItemId) || !isEquipmentAllowed(equipment.ItemId))
                    {
                        cards.Clear();
                        return false;
                    }
                    card = equipment;
                }
            }
            cards.Add(card);
        }

        return true;
    }
}
