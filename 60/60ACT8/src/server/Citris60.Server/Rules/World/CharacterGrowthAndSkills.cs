using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Citris60.Server;

/// <summary>
/// 角色成长属性表、SP 点数表、技能学习校验与转职/觉醒技能合并规则
/// （对应 C++ character_growth.h / skill_points.h / skill_learning.h / progression_skills.h 及 data/character_data.cpp 技能属性解析）。
/// </summary>
public static class CharacterGrowthAndSkillRules
{
    public static readonly string[] GrowthColumns =
    [
        "max_hp", "max_mp", "strength", "vitality", "intelligence", "spirit",
        "fire_resistance", "water_resistance", "dark_resistance", "light_resistance",
        "inventory_limit", "hp_regen", "mp_regen", "move_speed", "attack_speed",
        "cast_speed", "hit_recovery", "jump_power", "weight",
    ];

    public static readonly string[] SkillListPaths =
    [
        "swordmanskill.lst", "fighterskill.lst", "gunnerskill.lst",
        "mageskill.lst", "priestskill.lst", "atgunnerskill.lst", "thiefskill.lst",
    ];

    private static readonly string[] GrowthStatNames =
    [
        "HP MAX", "MP MAX", "physical attack", "physical defense",
        "magical attack", "magical defense", "fire resistance", "water resistance",
        "dark resistance", "light resistance", "inventory limit", "HP regen speed",
        "MP regen speed", "move speed", "attack speed", "cast speed", "hit recovery",
        "jump power", "weight",
    ];

    /// <summary>
    /// 解析角色 PVF 脚本中指定转职（growType 0..4）的 19 项成长属性（乘 10 四舍五入，对应 character_growth.h）。
    /// </summary>
    public static bool ParseCharacterGrowth(string source, byte growType, out List<int> result)
    {
        result = [];
        if (growType > 4 || string.IsNullOrEmpty(source))
            return false;

        string text = LearningText(source);
        string tag = $"[growtype {growType + 1}]";
        int begin = text.IndexOf(tag, StringComparison.Ordinal);
        if (begin < 0)
            return false;

        int afterTag = begin + tag.Length;
        int end = text.Length;
        ReadOnlySpan<string> terminators = ["[growtype ", "[awakening 1]", "[awakening 2]"];
        foreach (string next in terminators)
        {
            int pos = text.IndexOf(next, afterTag, StringComparison.Ordinal);
            if (pos >= 0 && pos < end)
                end = pos;
        }

        string section = text.Substring(afterTag, end - afterTag);
        var parsed = new List<int>(GrowthStatNames.Length);
        bool hp = false;
        bool mp = false;

        for (int i = 0; i < GrowthStatNames.Length; i++)
        {
            string pattern = @"\[" + Regex.Escape(GrowthStatNames[i]) + @"\]\s*([-+]?[0-9]+(?:\.[0-9]+)?)";
            Match match = Regex.Match(section, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            int value = 0;
            if (match.Success)
            {
                if (!double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double raw))
                    return false;
                double scaled = Math.Round(raw * 10.0, MidpointRounding.AwayFromZero);
                if (!double.IsFinite(scaled) || scaled < int.MinValue || scaled > int.MaxValue)
                    return false;
                value = (int)scaled;
                if (i == 0) hp = true;
                if (i == 1) mp = true;
            }
            parsed.Add(value);
        }

        if (!hp || !mp)
            return false;

        result = parsed;
        return true;
    }

    /// <summary>
    /// 解析 [sp table] 等级 SP 增量表（对应 skill_points.h ParseSkillPointTable）。
    /// </summary>
    public static bool ParseSkillPointTable(string text, out List<uint> table)
    {
        table = [];
        if (string.IsNullOrEmpty(text))
            return false;

        var parsed = new List<uint> { 0 };
        bool inside = false;
        bool ended = false;

        foreach (string rawLine in EnumerateLines(text))
        {
            string line = StripLineComment(rawLine).Trim(' ', '\t', '\r');
            if (line.Length == 0)
                continue;

            if (line == "[sp table]")
            {
                if (inside || ended) return false;
                inside = true;
                continue;
            }

            if (line == "[/sp table]")
            {
                if (!inside) return false;
                inside = false;
                ended = true;
                continue;
            }

            if (!inside)
                return false;

            var fields = SplitAsciiWhitespace(line);
            if (fields.Count != 2 ||
                !TryParseUnsigned64(fields[0], out ulong level) ||
                !TryParseUnsigned64(fields[1], out ulong points) ||
                level != (ulong)parsed.Count ||
                level >= byte.MaxValue ||
                points > ushort.MaxValue)
            {
                return false;
            }

            parsed.Add((uint)points);
        }

        if (!ended || parsed.Count < 3 || parsed[1] != 0)
            return false;

        table = parsed;
        return true;
    }

    /// <summary>
    /// 按当前总经验值与每级阈值线性分段计算累计获取 SP（对应 skill_points.h SkillPointsAtExperience）。
    /// </summary>
    public static bool SkillPointsAtExperience(
        uint exp,
        IReadOnlyList<uint> thresholds,
        IReadOnlyList<uint> perLevel,
        out uint result)
    {
        result = 0;
        if (thresholds is null || perLevel is null || thresholds.Count == 0 || perLevel.Count < 3)
            return false;

        ulong total = 0;
        uint lower = 0;
        for (int i = 0; i < thresholds.Count && i < ExperienceAndFatigueRules.CharacterLevelLimit - 1; i++)
        {
            uint upper = thresholds[i];
            if (upper <= lower)
                return false;
            if (i + 2 >= perLevel.Count)
                break;

            uint progress = exp >= upper ? upper - lower : exp - lower;
            total += (ulong)progress * perLevel[i + 2] / (upper - lower);
            if (exp < upper)
                break;
            lower = upper;
        }

        if (total > uint.MaxValue)
            return false;

        result = (uint)total;
        return true;
    }

    /// <summary>
    /// 逐行剥离 // 注释并以 \n 连接（对应 skill_learning.h LearningText）。
    /// </summary>
    public static string LearningText(string source)
    {
        if (string.IsNullOrEmpty(source))
            return string.Empty;

        var sb = new StringBuilder(source.Length);
        foreach (string rawLine in EnumerateLines(source))
        {
            sb.Append(StripLineComment(rawLine));
            sb.Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>
    /// 提取 [name] 标签后直到下一个 '[' 之前的连续有符号整数列表（对应 skill_learning.h LearningNumbers）。
    /// </summary>
    public static List<int> LearningNumbers(string text, string name)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(name))
            return [];

        string tag = $"[{name}]";
        int begin = text.IndexOf(tag, StringComparison.Ordinal);
        if (begin < 0)
            return [];

        int start = begin + tag.Length;
        int nextBracket = text.IndexOf('[', start);
        ReadOnlySpan<char> slice = nextBracket < 0
            ? text.AsSpan(start)
            : text.AsSpan(start, nextBracket - start);

        return ReadStreamInts(slice);
    }

    /// <summary>
    /// 为新学习技能分配快捷栏（0..5）或技能面板槽位（6..203）（对应 skill_learning.h AllocateSkillSlot）。
    /// </summary>
    public static bool AllocateSkillSlot(string text, CharacterRecord character, byte tree, out byte slot)
    {
        slot = 0;
        if (character is null)
            return false;

        List<int> groups = LearningNumbers(text, "skill class");
        if (tree >= 2 || groups.Count != 1 || groups[0] < 0 || groups[0] > 4)
            return false;

        Span<bool> occupied = stackalloc bool[222];
        foreach (CharacterSkill skill in character.Skills)
        {
            if (skill.Tree == tree && skill.Slot < 222)
                occupied[skill.Slot] = true;
        }

        if (Regex.IsMatch(text, @"\[type\]\s*`\[active\]`", RegexOptions.CultureInvariant))
        {
            for (int i = 0; i < 6; i++)
            {
                if (!occupied[i])
                {
                    slot = (byte)i;
                    return true;
                }
            }
        }

        int begin = 6 + groups[0] * 42;
        int end = groups[0] == 4 ? 204 : begin + 42;
        for (int i = begin; i < end; i++)
        {
            if (!occupied[i])
            {
                slot = (byte)i;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 计算角色当前转职/觉醒段位下的技能最高可学等级（对应 skill_learning.h SkillLearningMaximum）。
    /// </summary>
    public static bool SkillLearningMaximum(string text, CharacterRecord character, out byte maximum)
    {
        maximum = 0;
        if (character is null || character.GrowType > 4 || character.AwakeningType > 2)
            return false;

        List<int> baseLevels = LearningNumbers(text, "growtype maximum level");
        if (baseLevels.Count != 5 ||
            baseLevels[character.GrowType] < 0 ||
            baseLevels[character.GrowType] > byte.MaxValue)
        {
            return false;
        }

        int value = baseLevels[character.GrowType];
        if (character.AwakeningType != 0 && text.Contains("[second growtype maximum level]", StringComparison.Ordinal))
        {
            List<int> awakened = LearningNumbers(text, "second growtype maximum level");
            if (awakened.Count != 10)
                return false;
            int limit = awakened[character.GrowType * 2 + character.AwakeningType - 1];
            if (limit < 0 || limit > byte.MaxValue)
                return false;
            value = Math.Max(value, limit);
        }

        maximum = (byte)value;
        return true;
    }

    /// <summary>
    /// 准备 GM 指令直接设置技能等级（自动封顶至转职最大等级并分配槽位，对应 skill_learning.h PrepareGmSkill）。
    /// </summary>
    public static bool PrepareGmSkill(
        string source,
        CharacterRecord character,
        byte tree,
        byte id,
        byte level,
        out CharacterSkill result)
    {
        result = default;
        if (character is null || tree >= 2 || character.GrowType > 4 || id >= 200 || string.IsNullOrEmpty(source))
            return false;

        string text = LearningText(source);
        if (!SkillLearningMaximum(text, character, out byte maximum))
            return false;

        result = new CharacterSkill(tree, 0, id, Math.Min(level, maximum));
        foreach (CharacterSkill skill in character.Skills)
        {
            if (skill.Tree == tree && skill.SkillId == id)
            {
                result.Slot = skill.Slot;
                return true;
            }
        }

        return result.Level == 0 || AllocateSkillSlot(text, character, tree, out result.Slot);
    }

    /// <summary>
    /// 校验并准备一次正常技能升级（返回 0 成功，0x12 等级/前置不足，0x15 数据异常，0x16 SP 不足，对应 skill_learning.h PrepareSkillLearning）。
    /// </summary>
    public static byte PrepareSkillLearning(
        string source,
        CharacterRecord character,
        byte tree,
        byte id,
        out CharacterSkill result,
        out ushort cost,
        ushort allowance = 0)
        => PrepareSkillLearning(source, character, tree, id, out result, out cost, allowance, out _);

    /// <summary>
    /// 校验并准备一次正常技能升级（含输出本次升级所需角色等级 requiredLevel，对应 skill_learning.h PrepareSkillLearning）。
    /// </summary>
    public static byte PrepareSkillLearning(
        string source,
        CharacterRecord character,
        byte tree,
        byte id,
        out CharacterSkill result,
        out ushort cost,
        ushort allowance,
        out ushort requiredLevel)
    {
        result = default;
        cost = 0;
        requiredLevel = 0;

        if (character is null || tree >= 2 || character.GrowType > 4 || id >= 200 || string.IsNullOrEmpty(source))
            return 0x15;

        string text = LearningText(source);
        List<int> required = LearningNumbers(text, "required level");
        List<int> interval = LearningNumbers(text, "required level range");
        List<int> costs = LearningNumbers(text, "purchase cost");
        List<int> groups = LearningNumbers(text, "skill class");

        int baseRequiredLevel = required.Count == 0 ? 1 : required[0];
        if (!SkillLearningMaximum(text, character, out byte maximum) ||
            required.Count > 1 ||
            costs.Count == 0 ||
            groups.Count != 1 ||
            groups[0] < 0 || groups[0] > 4 ||
            baseRequiredLevel < 0 ||
            (interval.Count > 0 && interval[0] < 0))
        {
            return 0x15;
        }

        result = new CharacterSkill(tree, 0, id, 0);
        foreach (CharacterSkill skill in character.Skills)
        {
            if (skill.Tree != tree) continue;
            if (skill.SkillId == id) result = skill;
        }

        uint previous = result.Level;
        int range = interval.Count == 0 ? 0 : interval[0];
        long needed = baseRequiredLevel + (long)range * previous;
        if (needed > ushort.MaxValue)
            return 0x15;

        requiredLevel = (ushort)needed;
        if (maximum <= previous || previous == byte.MaxValue || (int)character.Level + allowance < needed)
            return 0x12;

        List<int> prerequisites = LearningNumbers(text, "pre required skill");
        if ((prerequisites.Count % 2) != 0)
            return 0x15;

        for (int i = 0; i < prerequisites.Count; i += 2)
        {
            bool satisfied = false;
            foreach (CharacterSkill skill in character.Skills)
            {
                if (skill.Tree == tree && skill.SkillId == prerequisites[i] && skill.Level >= prerequisites[i + 1])
                {
                    satisfied = true;
                    break;
                }
            }
            if (!satisfied)
                return 0x12;
        }

        long points = costs[Math.Min((int)previous, costs.Count - 1)];
        List<int> fitness = LearningNumbers(text, "growtype fitness");
        if (fitness.Count > 0)
        {
            if (fitness.Count != 5 || fitness[character.GrowType] < 0 || fitness[character.GrowType] > 100)
                return 0x15;
            points = points * (100 - fitness[character.GrowType]) / 100;
        }

        if (points < 0 || points > ushort.MaxValue)
            return 0x15;

        cost = (ushort)points;
        if (character.SkillPoints.Length <= tree || character.SkillPoints[tree] < cost)
            return 0x16;

        if (previous == 0 && !AllocateSkillSlot(text, character, tree, out result.Slot))
            return 0x15;

        result.Level = (byte)(previous + 1);
        return 0;
    }

    /// <summary>
    /// 编码职业-转职-觉醒技能表索引键（对应 progression_skills.h CareerSkillKey）。
    /// </summary>
    public static ushort CareerSkillKey(byte job, byte grow, byte awakening = 0)
        => (ushort)((job << 8) | (awakening << 4) | grow);

    /// <summary>
    /// 将转职/觉醒/副职业赠送技能集合原子合并进当前技能列表（对应 progression_skills.h MergeGrantedSkills）。
    /// </summary>
    public static bool MergeGrantedSkills(
        List<CharacterSkill> current,
        IReadOnlyList<CharacterSkill> grants,
        out List<CharacterSkill> changed)
    {
        changed = [];
        if (current is null || grants is null)
            return false;

        var merged = new List<CharacterSkill>(current);
        var updates = new List<CharacterSkill>();
        bool[,] ids = new bool[2, 256];

        foreach (CharacterSkill rawGrant in grants)
        {
            CharacterSkill skill = rawGrant;
            if (skill.Tree > 1 || skill.Slot >= 204 || skill.Level == 0 || ids[skill.Tree, skill.SkillId])
                return false;

            ids[skill.Tree, skill.SkillId] = true;

            int foundIndex = -1;
            for (int i = 0; i < merged.Count; i++)
            {
                if (merged[i].Tree == skill.Tree && merged[i].SkillId == skill.SkillId)
                {
                    foundIndex = i;
                    break;
                }
            }

            if (foundIndex >= 0)
            {
                CharacterSkill existing = merged[foundIndex];
                if (existing.Level >= skill.Level)
                    continue;
                existing.Level = skill.Level;
                merged[foundIndex] = existing;
                updates.Add(existing);
                continue;
            }

            uint begin = skill.Slot < 6 ? 0u : 6u + ((uint)(skill.Slot - 6) / 42u) * 42u;
            uint end = skill.Slot < 6 ? 6u : Math.Min(begin + 42u, 204u);
            bool free = false;

            for (uint slot = begin; slot < end; slot++)
            {
                bool taken = false;
                for (int i = 0; i < merged.Count; i++)
                {
                    if (merged[i].Tree == skill.Tree && merged[i].Slot == slot)
                    {
                        taken = true;
                        break;
                    }
                }
                if (taken) continue;

                skill.Slot = (byte)slot;
                free = true;
                break;
            }

            if (!free)
                return false;

            merged.Add(skill);
            updates.Add(skill);
        }

        current.Clear();
        current.AddRange(merged);
        changed = updates;
        return true;
    }

    /// <summary>
    /// 读取 PVF 角色初始属性段单个字段（乘 10 四舍五入，对应 data/character_data.cpp ReadPvfStat）。
    /// </summary>
    public static int ReadPvfStat(string section, string name)
    {
        if (string.IsNullOrEmpty(section) || string.IsNullOrEmpty(name))
            return 0;

        string pattern = @"\[" + Regex.Escape(name) + @"\]\s*([+-]?[0-9]+(?:\.[0-9]+)?)";
        Match match = Regex.Match(section, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!match.Success ||
            !double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double raw))
        {
            return 0;
        }
        return (int)Math.Round(raw * 10.0, MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// 解析角色 PVF [initial value] 初始属性表（对应 data/character_data.cpp ParseInitialStats）。
    /// </summary>
    public static bool ParseInitialStats(string text, out CharacterStats stats)
    {
        stats = new CharacterStats();
        if (string.IsNullOrEmpty(text))
            return false;

        int begin = text.IndexOf("[initial value]", StringComparison.Ordinal);
        if (begin < 0)
            return false;

        int end = text.IndexOf("[skill]", begin, StringComparison.Ordinal);
        if (end < 0)
            end = text.Length;

        string section = text.Substring(begin, end - begin);
        stats.MaxHp = (uint)ReadPvfStat(section, "HP MAX");
        stats.MaxMp = (uint)ReadPvfStat(section, "MP MAX");
        stats.Strength = (short)ReadPvfStat(section, "physical attack");
        stats.Vitality = (short)ReadPvfStat(section, "physical defense");
        stats.Intelligence = (short)ReadPvfStat(section, "magical attack");
        stats.Spirit = (short)ReadPvfStat(section, "magical defense");
        stats.FireResistance = (short)ReadPvfStat(section, "fire resistance");
        stats.WaterResistance = (short)ReadPvfStat(section, "water resistance");
        stats.DarkResistance = (short)ReadPvfStat(section, "dark resistance");
        stats.LightResistance = (short)ReadPvfStat(section, "light resistance");
        stats.InventoryLimit = (uint)ReadPvfStat(section, "inventory limit");
        stats.HpRegen = (short)ReadPvfStat(section, "HP regen speed");
        stats.MpRegen = (short)ReadPvfStat(section, "MP regen speed");
        stats.MoveSpeed = (ushort)ReadPvfStat(section, "move speed");
        stats.AttackSpeed = (ushort)ReadPvfStat(section, "attack speed");
        stats.CastSpeed = (ushort)ReadPvfStat(section, "cast speed");
        stats.HitRecovery = (short)ReadPvfStat(section, "hit recovery");
        stats.JumpPower = (short)ReadPvfStat(section, "jump power");
        stats.Weight = (uint)ReadPvfStat(section, "weight");

        return stats.MaxHp != 0 && stats.MaxMp != 0;
    }

    /// <summary>
    /// 解析技能分类 [skill class] 0..4（对应 data/character_data.cpp ParseSkillClass）。
    /// </summary>
    public static int ParseSkillClass(string text)
    {
        if (string.IsNullOrEmpty(text))
            return -1;

        Match match = Regex.Match(text, @"\[skill class\]\s*([0-4])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return match.Success ? (match.Groups[1].Value[0] - '0') : -1;
    }

    /// <summary>
    /// 判断技能是否为主动技能 [type] `[active]`（对应 data/character_data.cpp IsActiveSkill）。
    /// </summary>
    public static bool IsActiveSkill(string text)
    {
        return !string.IsNullOrEmpty(text) &&
               Regex.IsMatch(text, @"\[type\]\s*`?\[active\]`?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    /// <summary>
    /// 解析角色初始技能并分配快捷栏/面板槽位（对应 data/character_data.cpp ParseInitialSkills）。
    /// </summary>
    public static List<CharacterSkill> ParseInitialSkills(
        PvfReader pvf,
        string characterText,
        string skillListPath,
        bool panelOnly = false)
    {
        if (pvf is null || string.IsNullOrEmpty(characterText))
            return [];

        int initial = characterText.IndexOf("[initial value]", StringComparison.Ordinal);
        int begin = initial < 0 ? -1 : characterText.IndexOf("[skill]", initial, StringComparison.Ordinal);
        int end = begin < 0 ? -1 : characterText.IndexOf("[/skill]", begin, StringComparison.Ordinal);
        if (end < 0)
            return [];

        string skillList = pvf.ReadText(skillListPath);
        byte nextQuickSlot = 0;
        Span<byte> nextPanelSlot = [6, 48, 90, 132, 174];

        string body = LearningText(characterText.Substring(begin + 7, end - begin - 7));
        List<int> pairs = ReadStreamInts(body.AsSpan());
        var result = new List<CharacterSkill>();

        for (int i = 0; i + 1 < pairs.Count; i += 2)
        {
            int skillId = pairs[i];
            int level = pairs[i + 1];
            if (skillId < 0 || skillId > byte.MaxValue || level <= 0 || level > byte.MaxValue)
                continue;

            var skill = new CharacterSkill(0, 0, (byte)skillId, (byte)level);
            bool found = PvfScriptHelpers.FindListPath(skillList, (uint)skillId, out string path);
            string metadata = found ? pvf.ReadText("skill/" + PvfScriptHelpers.LowerPath(path)) : string.Empty;
            int skillClass = ParseSkillClass(metadata);

            if (panelOnly && (!found || skillClass < 0))
                return [];

            if (!panelOnly && found && IsActiveSkill(metadata) && nextQuickSlot <= 5)
            {
                skill.Slot = nextQuickSlot++;
            }
            else
            {
                int resolvedClass = skillClass >= 0 ? skillClass : (skillId >= 170 ? 4 : 0);
                int lastSlot = resolvedClass == 4 ? 203 : 47 + resolvedClass * 42;
                if (nextPanelSlot[resolvedClass] > lastSlot)
                    continue;
                skill.Slot = nextPanelSlot[resolvedClass]++;
            }

            result.Add(skill);
        }

        return result;
    }

    /// <summary>
    /// 解析转职默认技能集合（同时复制到双天赋树 0 和 1，对应 data/character_data.cpp ParseCareerSkills）。
    /// </summary>
    public static List<CharacterSkill> ParseCareerSkills(
        PvfReader pvf,
        string characterText,
        string skillListPath,
        byte growType)
    {
        if (pvf is null || string.IsNullOrEmpty(characterText) || growType > 4)
            return [];

        var levels = new SortedDictionary<uint, uint>();

        void MergeSection(string section)
        {
            int begin = section.IndexOf("[skill]", StringComparison.Ordinal);
            int end = begin < 0 ? -1 : section.IndexOf("[/skill]", begin, StringComparison.Ordinal);
            if (end < 0) return;

            string inner = LearningText(section.Substring(begin + 7, end - begin - 7));
            List<int> nums = ReadStreamInts(inner.AsSpan());
            for (int i = 0; i + 1 < nums.Count; i += 2)
            {
                if (nums[i] >= 0 && nums[i] <= byte.MaxValue && nums[i + 1] >= 0 && nums[i + 1] <= byte.MaxValue)
                    levels[(uint)nums[i]] = (uint)nums[i + 1];
            }
        }

        int initial = characterText.IndexOf("[initial value]", StringComparison.Ordinal);
        if (initial < 0)
            return [];

        int grow1 = characterText.IndexOf("[growtype 1]", initial, StringComparison.Ordinal);
        MergeSection(grow1 < 0 ? characterText[initial..] : characterText.Substring(initial, grow1 - initial));

        if (growType != 0)
        {
            string tag = $"[growtype {growType + 1}]";
            int begin = characterText.IndexOf(tag, StringComparison.Ordinal);
            if (begin < 0)
                return [];

            int nextGrow = characterText.IndexOf("[growtype ", begin + 1, StringComparison.Ordinal);
            int nextAwakening = characterText.IndexOf("[awakening ", begin + 1, StringComparison.Ordinal);
            int end = characterText.Length;
            if (nextGrow >= 0 && nextGrow < end) end = nextGrow;
            if (nextAwakening >= 0 && nextAwakening < end) end = nextAwakening;
            MergeSection(characterText.Substring(begin, end - begin));
        }

        var sb = new StringBuilder("[initial value]\n[skill]\n");
        foreach (var kv in levels)
        {
            if (kv.Value != 0)
                sb.Append(kv.Key).Append(' ').Append(kv.Value).Append('\n');
        }
        sb.Append("[/skill]\n");

        List<CharacterSkill> result = ParseInitialSkills(pvf, sb.ToString(), skillListPath);
        int count = result.Count;
        for (int i = 0; i < count; i++)
        {
            CharacterSkill copy = result[i];
            copy.Tree = 1;
            result.Add(copy);
        }
        return result;
    }

    /// <summary>
    /// 解析觉醒赠送技能（同时生成双天赋树 0 和 1，对应 data/character_data.cpp ParseAwakeningSkills）。
    /// </summary>
    public static bool ParseAwakeningSkills(
        PvfReader pvf,
        string source,
        string skillListPath,
        byte growType,
        byte awakening,
        out List<CharacterSkill> skills)
    {
        skills = [];
        if (pvf is null || string.IsNullOrEmpty(source) || growType == 0 || growType > 4 || awakening == 0 || awakening > 2)
            return false;

        string text = LearningText(source);
        int grow = text.IndexOf($"[growtype {growType + 1}]", StringComparison.Ordinal);
        if (grow < 0)
            return false;

        int growEnd = text.IndexOf("[growtype ", grow + 1, StringComparison.Ordinal);
        string section = growEnd < 0 ? text[grow..] : text.Substring(grow, growEnd - grow);

        int start = section.IndexOf($"[awakening {awakening}]", StringComparison.Ordinal);
        if (start < 0)
            return false;

        Match nextSection = Regex.Match(section[(start + 1)..], @"\[awakening [0-9]+\]", RegexOptions.CultureInvariant);
        string block = nextSection.Success
            ? section.Substring(start, 1 + nextSection.Index)
            : section[start..];

        int beginSkills = block.IndexOf("[awakening skill]", StringComparison.Ordinal);
        int endSkills = beginSkills < 0 ? -1 : block.IndexOf("[/awakening skill]", beginSkills, StringComparison.Ordinal);
        if (endSkills < 0)
            return false;

        string grantText = block.Substring(beginSkills + 17, endSkills - beginSkills - 17);
        List<string> tokens = SplitAsciiWhitespace(grantText);
        if ((tokens.Count % 2) != 0)
            return false;

        var expected = new Dictionary<uint, uint>();
        for (int i = 0; i < tokens.Count; i += 2)
        {
            if (!TryParseUnsigned64(tokens[i], out ulong id) ||
                !TryParseUnsigned64(tokens[i + 1], out ulong level) ||
                id > byte.MaxValue || level == 0 || level > byte.MaxValue ||
                !expected.TryAdd((uint)id, (uint)level))
            {
                return false;
            }
        }

        List<CharacterSkill> grants = ParseInitialSkills(
            pvf,
            $"[initial value]\n[skill]\n{grantText}\n[/skill]\n",
            skillListPath,
            panelOnly: true);

        if (grants.Count != expected.Count)
            return false;

        int count = grants.Count;
        for (int i = 0; i < count; i++)
        {
            CharacterSkill copy = grants[i];
            copy.Tree = 1;
            grants.Add(copy);
        }

        skills = grants;
        return true;
    }

    internal static IEnumerable<string> EnumerateLines(string text)
    {
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                yield return text.Substring(start, i - start);
                start = i + 1;
            }
        }
        if (start < text.Length)
            yield return text[start..];
    }

    internal static string StripLineComment(string line)
    {
        int comment = line.IndexOf("//", StringComparison.Ordinal);
        return comment >= 0 ? line[..comment] : line;
    }

    internal static List<string> SplitAsciiWhitespace(ReadOnlySpan<char> text)
    {
        var list = new List<string>();
        int i = 0;
        while (i < text.Length)
        {
            while (i < text.Length && IsAsciiSpace(text[i]))
                i++;
            if (i >= text.Length)
                break;
            int start = i;
            while (i < text.Length && !IsAsciiSpace(text[i]))
                i++;
            list.Add(text.Slice(start, i - start).ToString());
        }
        return list;
    }

    internal static bool TryParseUnsigned64(ReadOnlySpan<char> token, out ulong value)
    {
        value = 0;
        if (token.IsEmpty)
            return false;
        int start = token[0] == '+' ? 1 : 0;
        if (start == token.Length)
            return false;
        for (int i = start; i < token.Length; i++)
        {
            if (token[i] is < '0' or > '9')
                return false;
        }
        return ulong.TryParse(token[start..], NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    private static List<int> ReadStreamInts(ReadOnlySpan<char> slice)
    {
        var result = new List<int>();
        int i = 0;
        while (i < slice.Length)
        {
            while (i < slice.Length && IsAsciiSpace(slice[i]))
                i++;
            if (i >= slice.Length)
                break;

            int start = i;
            if (slice[i] is '+' or '-')
                i++;

            int digitStart = i;
            while (i < slice.Length && slice[i] is >= '0' and <= '9')
                i++;

            if (i == digitStart ||
                !int.TryParse(slice.Slice(start, i - start), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int value))
            {
                break;
            }

            result.Add(value);
        }
        return result;
    }

    private static bool IsAsciiSpace(char c)
        => c is ' ' or '\t' or '\n' or '\r' or '\v' or '\f';
}
