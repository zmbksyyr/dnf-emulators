namespace Citris60.Server;

/// <summary>
/// 公会升级消耗与成员等级经验权重配置（保留按实际表长动态读取公会等级上限逻辑，对应 C++ guild_rules.h GuildRules）。
/// </summary>
public sealed class GuildRules
{
    public List<GuildLevelCost> Levels { get; set; } = [];
    public uint[] ExperienceWeights { get; set; } = new uint[256];
    public bool Valid { get; set; }
}

/// <summary>
/// 师徒系统容量、经验阈值与疲劳返还上限规则（对应 C++ mentor.h MentorRules）。
/// </summary>
public sealed class MentorRules
{
    public byte[] Capacity { get; set; } = new byte[100];
    public List<uint> Experience { get; set; } = [];
    public ushort CharacterFatigueLimit { get; set; }
    public ushort AccountFatigueLimit { get; set; }
    public bool Valid { get; set; }
}

/// <summary>
/// 师徒结算金币/疲劳奖励记录（对应 C++ mentor.h MentorReward）。
/// </summary>
public sealed class MentorReward
{
    public long CharacterId { get; set; }
    public uint Gold { get; set; }
    public ushort Fatigue { get; set; }
    public string Source { get; set; } = string.Empty;
}

/// <summary>
/// 师徒关系成员视图（对应 C++ mentor.h MentorMember）。
/// </summary>
public sealed class MentorMember
{
    public long CharacterId { get; set; }
    public string Name { get; set; } = string.Empty;
    public byte Level { get; set; }
    public bool Upper { get; set; }
    public uint Experience { get; set; }
}

/// <summary>
/// COF（Champion Of Fighter / 带刷惩罚指数）经验衰减规则（对应 C++ cof_rules.h CofRules）。
/// </summary>
public static class CofRules
{
    public static uint Increase { get; private set; }
    public static uint Decrease { get; private set; }
    // 每 1 点 COF 对应 PenaltyStep / 1,000,000 经验惩罚；默认按 PVF etc/serverparameter.etc 初始化（Citris 60 原版为 0 不惩罚）。
    public static uint Threshold { get; private set; } = 1000;
    public static uint PenaltyStep { get; private set; }
    public const uint LevelGap = 7;

    public static void ConfigureFromPvf(ReadOnlySpan<uint> cof)
    {
        if (cof.Length < 4)
            return;
        Increase = cof[0];
        Decrease = cof[1];
        Threshold = cof[2];
        PenaltyStep = cof[3];
    }

    public static uint Percent(uint points)
    {
        ulong wirePercent = (ulong)points * PenaltyStep;
        return wirePercent >= 1_000_000UL ? 1_000_000u : (uint)wirePercent;
    }

    public static uint WirePercent(uint points) => Percent(points);

    public static uint Experience(uint amount, uint points)
    {
        uint penalty = Percent(points);
        return (uint)((ulong)amount * (1_000_000u - penalty) / 1_000_000u);
    }
}

/// <summary>
/// NPC 赠礼喜好/厌恶配置项（对应 C++ npc_favor.h NpcGiftPreference）。
/// </summary>
public sealed class NpcGiftPreference
{
    public byte Level { get; set; }
    public uint Item { get; set; }
    public uint Minimum { get; set; }
    public string Group { get; set; } = string.Empty;
    public int Delta { get; set; }
}

/// <summary>
/// NPC 赠礼回礼权重项（对应 C++ npc_favor.h NpcGiftReward）。
/// </summary>
public struct NpcGiftReward
{
    public uint Item;
    public uint Count;
    public uint Weight;

    public NpcGiftReward(uint item = 0, uint count = 0, uint weight = 0)
    {
        Item = item;
        Count = count;
        Weight = weight;
    }
}

/// <summary>
/// 角色对单个 NPC 的好感度快照与乐观锁版本（对应 C++ npc_favor.h / data/npc_favor_store.cpp NpcFavorSnapshot）。
/// </summary>
public struct NpcFavorSnapshot
{
    public ushort Favor;
    public uint Gifts;
    public uint FriendlyNpcs;
    public long Version;
    public long Day;

    public NpcFavorSnapshot()
    {
        Favor = 0;
        Gifts = 0;
        FriendlyNpcs = 0;
        Version = 0;
        Day = -1;
    }
}

/// <summary>
/// NPC 赠礼事务提交上下文（对应 C++ npc_favor.h / data/npc_favor_store.cpp NpcGiftTrade）。
/// </summary>
public sealed class NpcGiftTrade
{
    public List<(byte Mood, uint Duration)> MoodCycle { get; set; } = [];
    public byte ResultMood { get; set; } = 1;
    public ushort Npc { get; set; }
    public ushort DefaultFavor { get; set; }
    public ushort NewFavor { get; set; }
    public ushort FriendlyThreshold { get; set; }
    public ushort MaximumFriendlyNpcs { get; set; }
    public uint DailyLimit { get; set; }
    public long Day { get; set; }
    public NpcFavorSnapshot Expected { get; set; } = new();
}

public sealed partial class AccountTrade
{
    public NpcGiftTrade? NpcGift { get; set; }
}

/// <summary>
/// 单个 NPC 的好感度规则（对应 C++ npc_favor.h NpcFavorRule）。
/// </summary>
public sealed class NpcFavorRule
{
    public ushort DefaultFavor { get; set; }
    public uint DailyLimit { get; set; }
    public int[] MoodRates { get; set; } = [100, 100, 100];
    public List<(byte Mood, uint Duration)> MoodCycle { get; set; } = [];
    public Dictionary<uint, uint> KeyItems { get; set; } = [];
    public List<NpcGiftPreference> Preferences { get; set; } = [];
    public Dictionary<uint, List<NpcGiftReward>> Rewards { get; set; } = [];
}

/// <summary>
/// 全局 NPC 好感度目录与等级阈值表（对应 C++ npc_favor.h NpcFavorCatalog）。
/// </summary>
public sealed class NpcFavorCatalog
{
    public byte MinimumLevel { get; set; }
    public ushort RequiredQuest { get; set; }
    public ushort MaximumFriendlyNpcs { get; set; }
    public ushort[] Thresholds { get; set; } = new ushort[4];
    public Dictionary<ushort, NpcFavorRule> Npcs { get; set; } = [];

    public uint Level(ushort favor)
    {
        for (uint i = 0; i < 3; i++)
        {
            if (favor <= Thresholds[i])
                return i + 1;
        }
        return 4;
    }
}

/// <summary>
/// 玩家面对面交易单侧账本（对应 C++ player_exchange.h PlayerExchangeSide）。
/// </summary>
public sealed class PlayerExchangeSide
{
    public long Account { get; set; }
    public long Character { get; set; }
    public uint Gold { get; set; }
    public uint Balance { get; set; }
    /// <summary>s258：活动 29 —— 本侧作为收款方收到的金币手续费 %（0..100，由服务端按该角色有效黑名单层数填入；付款方仍全额扣款）。</summary>
    public int GoldFeePercent { get; set; }
    public List<CharacterItem> Expected { get; set; } = [];
    public List<uint> Amounts { get; set; } = [];
    public List<QuestItemGrant> Grants { get; set; } = [];
    public List<CharacterItem> Received { get; set; } = [];
    public List<CharacterItem> Consumed { get; set; } = [];
}

/// <summary>
/// 玩家面对面交易双侧上下文（对应 C++ player_exchange.h PlayerExchange）。
/// </summary>
public sealed class PlayerExchange
{
    public PlayerExchangeSide[] Sides { get; set; } = [new(), new()];
}

/// <summary>
/// 公会等级与公会技能、师徒系统、NPC 好感度与社交规则集合
/// （对应 C++ guild_rules.h / guild_skill_rules.h / mentor.h / data/mentor_rules.cpp / npc_favor.h / friend_state.h）。
/// 注：FriendEntry 已在 CoreModels.cs 中提供。
/// </summary>
public static class SocialAndGuildRules
{
    /// <summary>
    /// 解析公会升级消耗与等级经验权重（保留按实际表长读取公会等级上限的兼容逻辑，对应 guild_rules.h ReadGuildRules）。
    /// </summary>
    public static GuildRules ReadGuildRules(string text)
    {
        var rules = new GuildRules();
        var fields = QuestRules.ReadQuestFields(text);

        if (!QuestRules.QuestNumbers(fields, "[guild levelup cost]", out List<int> levels) ||
            levels.Count == 0 ||
            (levels.Count % 3) != 0 ||
            levels.Count > byte.MaxValue * 3 ||
            !QuestRules.QuestNumbers(fields, "[guild exp prob]", out List<int> groups) ||
            groups.Count != 1 ||
            groups[0] <= 0 ||
            !QuestRules.QuestNumbers(fields, "[guild exp weight]", out List<int> weights) ||
            weights.Count != groups[0] * 3)
        {
            return rules;
        }

        for (int i = 0; i < levels.Count; i += 3)
        {
            if (levels[i] != (i / 3 + 1) ||
                levels[i + 1] < 0 ||
                levels[i + 2] < 0 ||
                (rules.Levels.Count > 0 && (uint)levels[i + 1] <= rules.Levels[^1].Experience))
            {
                return new GuildRules();
            }

            rules.Levels.Add(new GuildLevelCost
            {
                Experience = (uint)levels[i + 1],
                Gold = (uint)levels[i + 2],
            });
        }

        Span<bool> assigned = stackalloc bool[256];
        for (int i = 0; i < weights.Count; i += 3)
        {
            if (weights[i] < 1 ||
                weights[i + 1] < weights[i] ||
                weights[i + 1] > 255 ||
                weights[i + 2] < 0)
            {
                return new GuildRules();
            }

            for (int level = weights[i]; level <= weights[i + 1]; level++)
            {
                if (assigned[level])
                    return new GuildRules();
                assigned[level] = true;
                rules.ExperienceWeights[level] = (uint)weights[i + 2];
            }
        }

        rules.Valid = true;
        return rules;
    }

    /// <summary>
    /// 校验并计算购买公会技能所需的 GSP、金币及公会等级（对应 guild_skill_rules.h PrepareGuildSkill）。
    /// </summary>
    public static byte PrepareGuildSkill(
        string source,
        CharacterRecord character,
        byte id,
        out GuildSkillPurchase purchase)
    {
        purchase = default;
        if (character is null || id < 200 || id > 211 || string.IsNullOrEmpty(source))
            return 0x15;

        string text = CharacterGrowthAndSkillRules.LearningText(source);
        List<int> skillClass = CharacterGrowthAndSkillRules.LearningNumbers(text, "skill class");
        List<int> required = CharacterGrowthAndSkillRules.LearningNumbers(text, "required level");
        List<int> interval = CharacterGrowthAndSkillRules.LearningNumbers(text, "required level range");
        List<int> points = CharacterGrowthAndSkillRules.LearningNumbers(text, "purchase gsp");
        List<int> gold = CharacterGrowthAndSkillRules.LearningNumbers(text, "purchase gold");

        if (skillClass.Count != 1 || skillClass[0] != 4 ||
            required.Count != 1 || interval.Count != 1 ||
            required[0] < 1 || interval[0] < 0 ||
            points.Count == 0 || gold.Count == 0 ||
            !CharacterGrowthAndSkillRules.SkillLearningMaximum(text, character, out byte maximum))
        {
            return 0x15;
        }

        purchase = new GuildSkillPurchase
        {
            Id = id,
            Maximum = maximum,
        };

        foreach (GuildSkillLevel skill in character.GuildSkills)
        {
            if (skill.Id == id)
                purchase.Previous = skill.Level;
        }

        if (purchase.Previous >= maximum)
            return 0x12;

        int gsp = points[Math.Min((int)purchase.Previous, points.Count - 1)];
        int price = gold[Math.Min((int)purchase.Previous, gold.Count - 1)];
        long level = required[0] + (long)interval[0] * purchase.Previous;
        if (gsp < 0 || gsp > ushort.MaxValue || price < 0 || level > ushort.MaxValue)
            return 0x15;

        purchase.Points = (ushort)gsp;
        purchase.Gold = (uint)price;
        purchase.RequiredLevel = (ushort)level;
        return 0;
    }

    /// <summary>
    /// 根据师徒亲密经验计算师徒等级（对应 mentor.h MentorExperienceLevel）。
    /// </summary>
    public static byte MentorExperienceLevel(MentorRules rules, uint experience)
    {
        if (rules is null || !rules.Valid || rules.Experience.Count < 2)
            return 0;

        int level = 1;
        while (level + 1 < rules.Experience.Count && experience > rules.Experience[level])
            level++;

        return (byte)level;
    }

    /// <summary>
    /// 从外部脚本目录读取 member_cnt_config.tbl / member_exp.tbl / member_reward_config.etc（对应 data/mentor_rules.cpp ReadMentorRules）。
    /// </summary>
    public static MentorRules ReadMentorRules(string directory)
    {
        var result = new MentorRules();
        if (string.IsNullOrWhiteSpace(directory))
            return result;

        string countsPath = Path.Combine(directory, "member_cnt_config.tbl");
        string expPath = Path.Combine(directory, "member_exp.tbl");
        if (!File.Exists(countsPath) || !File.Exists(expPath))
            return result;

        string countsText;
        string expText;
        try
        {
            countsText = File.ReadAllText(countsPath);
            expText = File.ReadAllText(expPath);
        }
        catch
        {
            return result;
        }

        uint expected = 0;
        foreach (string rawLine in CharacterGrowthAndSkillRules.EnumerateLines(countsText))
        {
            string trimmed = rawLine.TrimStart(' ', '\t', '\r');
            if (trimmed.Length == 0 || trimmed[0] == '#')
                continue;

            List<string> fields = CharacterGrowthAndSkillRules.SplitAsciiWhitespace(trimmed);
            if (fields.Count != 3 ||
                !CharacterGrowthAndSkillRules.TryParseUnsigned64(fields[0], out ulong begin) ||
                !CharacterGrowthAndSkillRules.TryParseUnsigned64(fields[1], out ulong end) ||
                !CharacterGrowthAndSkillRules.TryParseUnsigned64(fields[2], out ulong limit) ||
                begin != expected ||
                end < begin ||
                end >= (ulong)result.Capacity.Length ||
                limit > 10)
            {
                return new MentorRules();
            }

            for (ulong level = begin; level <= end; level++)
                result.Capacity[level] = (byte)limit;

            expected = (uint)(end + 1);
        }

        if (expected != (uint)result.Capacity.Length)
            return new MentorRules();

        foreach (string rawLine in CharacterGrowthAndSkillRules.EnumerateLines(expText))
        {
            string trimmed = rawLine.TrimStart(' ', '\t', '\r');
            if (trimmed.Length == 0 || trimmed[0] == '#')
                continue;

            List<string> fields = CharacterGrowthAndSkillRules.SplitAsciiWhitespace(trimmed);
            if (fields.Count != 1 ||
                !CharacterGrowthAndSkillRules.TryParseUnsigned64(fields[0], out ulong value) ||
                value > int.MaxValue ||
                (result.Experience.Count > 0 && (uint)value <= result.Experience[^1]))
            {
                return new MentorRules();
            }

            result.Experience.Add((uint)value);
        }

        string rewardPath = Path.Combine(directory, "member_reward_config.etc");
        if (File.Exists(rewardPath))
        {
            string rewardText;
            try
            {
                rewardText = File.ReadAllText(rewardPath);
            }
            catch
            {
                return new MentorRules();
            }

            if (!QuestRules.QuestNumbers(QuestRules.ReadQuestFields(rewardText), "[member bonus fatigue limit]", out List<int> limits) ||
                limits.Count != 2 ||
                limits[0] < 0 || limits[0] > short.MaxValue ||
                limits[1] < 0 || limits[1] > short.MaxValue)
            {
                return new MentorRules();
            }

            result.CharacterFatigueLimit = (ushort)limits[0];
            result.AccountFatigueLimit = (ushort)limits[1];
        }

        result.Valid = result.Experience.Count is >= 2 and <= 256 && result.Experience[0] == 0;
        return result;
    }

    /// <summary>
    /// 解析 NPC 心情标签（`bad`=0, `normal`=1, `good`=2，对应 npc_favor.h NpcMood）。
    /// </summary>
    public static int NpcMood(string text)
        => text == "`bad`" ? 0 : text == "`normal`" ? 1 : text == "`good`" ? 2 : -1;

    /// <summary>
    /// 解析 NPC 好感度变化方向标签（`keep`=0, `up`=1, `down`=2，对应 npc_favor.h NpcFavorChange）。
    /// </summary>
    public static int NpcFavorChange(string text)
        => text == "`keep`" ? 0 : text == "`up`" ? 1 : text == "`down`" ? 2 : -1;

    /// <summary>
    /// 组合 NPC 回礼池键值（level * 9 + mood * 3 + change，对应 npc_favor.h NpcRewardKey）。
    /// </summary>
    public static uint NpcRewardKey(uint level, uint mood, uint change)
        => level * 9 + mood * 3 + change;

    /// <summary>
    /// 解析单个 NPC 脚本中的 [favorable relationship] 好感度规则（对应 npc_favor.h ReadNpcFavorRule）。
    /// </summary>
    public static bool ReadNpcFavorRule(string text, out NpcFavorRule result)
    {
        result = new NpcFavorRule();
        List<string> all = PvfScriptHelpers.ItemScriptTokens(text);
        int first = all.IndexOf("[favorable relationship]");
        if (first < 0)
            return false;

        int end = all.IndexOf("[/favorable relationship]", first);
        if (end < 0)
            return false;

        List<string> tokens = all.GetRange(first, end - first);
        var rule = new NpcFavorRule();
        int level = 0;
        int mood = -1;
        bool reward = false;
        bool hasDefault = false;

        bool ReadNum(int at, out int val)
        {
            val = 0;
            return at >= 0 && at < tokens.Count && QuestRules.QuestInteger(tokens[at], out val);
        }

        for (int i = 1; i < tokens.Count; i++)
        {
            string tag = tokens[i];
            if (tag is "[default favor]" or "[max gift per day]")
            {
                if (!ReadNum(++i, out int n) || n < 0 || n > ushort.MaxValue)
                    return false;
                if (tag == "[default favor]")
                {
                    rule.DefaultFavor = (ushort)n;
                    hasDefault = true;
                }
                else
                {
                    rule.DailyLimit = (uint)n;
                }
            }
            else if (tag == "[favor rate per mood]")
            {
                for (int j = 0; j < 3; j++)
                {
                    if (!ReadNum(++i, out int n) || n < -1000 || n > 1000)
                        return false;
                    rule.MoodRates[2 - j] = n;
                }
            }
            else if (tag == "[change]")
            {
                for (++i; i < tokens.Count && tokens[i] != "[/change]"; i++)
                {
                    int moodValue = NpcMood(tokens[i]);
                    if (moodValue < 0 || !ReadNum(++i, out int n) || n <= 0)
                        return false;
                    rule.MoodCycle.Add(((byte)moodValue, (uint)n));
                }
            }
            else if (tag == "[key item]")
            {
                for (++i; i < tokens.Count && tokens[i] != "[/key item]"; i++)
                {
                    if (!ReadNum(i, out int id) || id <= 0 || !ReadNum(++i, out int n) || n <= 0)
                        return false;
                    rule.KeyItems[(uint)id] = (uint)n;
                }
            }
            else if (tag is "[prefer item]" or "[prefer item group]" or "[unprefer item]" or "[unprefer item group]")
            {
                bool isGroup = tag.Contains("group", StringComparison.Ordinal);
                bool isDislike = tag.Contains("unprefer", StringComparison.Ordinal);
                string closing = "[/" + tag[1..];

                for (++i; i < tokens.Count && tokens[i] != closing; i++)
                {
                    var pref = new NpcGiftPreference();
                    if (!ReadNum(i, out int n) || n < 1 || n > 4)
                        return false;
                    pref.Level = (byte)n;

                    if (++i >= tokens.Count)
                        return false;
                    if (isGroup)
                    {
                        pref.Group = tokens[i];
                    }
                    else
                    {
                        if (!ReadNum(i, out n) || n <= 0)
                            return false;
                        pref.Item = (uint)n;
                    }

                    pref.Minimum = 1;
                    if (!isDislike)
                    {
                        if (!ReadNum(++i, out n) || n <= 0)
                            return false;
                        pref.Minimum = (uint)n;
                    }

                    if (!ReadNum(++i, out n) || n < 0 || n > short.MaxValue)
                        return false;

                    pref.Delta = isDislike ? -n : n;
                    rule.Preferences.Add(pref);
                }
            }
            else if (tag == "[reward item]")
            {
                reward = true;
            }
            else if (tag == "[/reward item]")
            {
                reward = false;
            }
            else if (reward && tag == "[favor level]")
            {
                if (!ReadNum(++i, out level) || level < 1 || level > 4)
                    return false;
            }
            else if (reward && tag == "[mood]")
            {
                if (++i >= tokens.Count || (mood = NpcMood(tokens[i])) < 0)
                    return false;
            }
            else if (reward && tag == "[favor]")
            {
                int change;
                if (++i >= tokens.Count || (change = NpcFavorChange(tokens[i])) < 0 || level == 0 || mood < 0)
                    return false;

                uint key = NpcRewardKey((uint)level, (uint)mood, (uint)change);
                if (!rule.Rewards.TryGetValue(key, out List<NpcGiftReward>? rows))
                {
                    rows = [];
                    rule.Rewards[key] = rows;
                }

                ulong totalWeight = 0;
                for (++i; i < tokens.Count && tokens[i] != "[/favor]"; i++)
                {
                    if (!ReadNum(i, out int itemVal) || itemVal < 0 ||
                        !ReadNum(++i, out int countVal) || countVal < 0 ||
                        !ReadNum(++i, out int weightVal) || weightVal < 0)
                    {
                        return false;
                    }

                    var row = new NpcGiftReward((uint)itemVal, (uint)countVal, (uint)weightVal);
                    if ((row.Item == 0) != (row.Count == 0))
                        return false;

                    totalWeight += row.Weight;
                    if (totalWeight > int.MaxValue)
                        return false;

                    rows.Add(row);
                }
            }
        }

        if (!hasDefault)
            return false;

        result = rule;
        return true;
    }

    /// <summary>
    /// 从 PVF 加载完整 NPC 好感度目录 npc/common.dat 与 npc/npc.lst（对应 data/npc_favor_data.cpp）。
    /// </summary>
    public static NpcFavorCatalog ReadNpcFavorCatalog(PvfReader pvf)
    {
        var empty = new NpcFavorCatalog();
        if (pvf is null || !pvf.Ok)
            return empty;

        var fields = QuestRules.ReadQuestFields(pvf.ReadText("npc/common.dat"));
        if (!QuestRules.QuestNumbers(fields, "[npc favor exp]", out List<int> values) || values.Count != 8)
            return empty;

        var catalog = new NpcFavorCatalog();
        for (int i = 0; i < 8; i += 2)
        {
            if (values[i] != (i / 2 + 1) || values[i + 1] < 0 || values[i + 1] > ushort.MaxValue)
                return empty;
            catalog.Thresholds[i / 2] = (ushort)values[i + 1];
        }

        for (int i = 1; i < catalog.Thresholds.Length; i++)
        {
            if (catalog.Thresholds[i] < catalog.Thresholds[i - 1])
                return empty;
        }
        if (catalog.Thresholds[^1] == 0)
            return empty;

        if (!QuestRules.QuestNumbers(fields, "[favor system begin level]", out values) ||
            values.Count != 1 || values[0] < 0 || values[0] > byte.MaxValue)
        {
            return empty;
        }
        catalog.MinimumLevel = (byte)values[0];

        if (!QuestRules.QuestNumbers(fields, "[favor system begin quest]", out values) ||
            values.Count != 1 || values[0] < 0 || values[0] > ushort.MaxValue)
        {
            return empty;
        }
        catalog.RequiredQuest = (ushort)values[0];

        if (!QuestRules.QuestNumbers(fields, "[max favor level npc]", out values) ||
            values.Count != 1 || values[0] < 0 || values[0] > ushort.MaxValue)
        {
            return empty;
        }
        catalog.MaximumFriendlyNpcs = (ushort)values[0];

        if (!QuestRules.QuestNumbers(fields, "[favorable npc list]", out values))
            return empty;

        Dictionary<uint, string> files = PvfScriptHelpers.ParseItemList(pvf.ReadText("npc/npc.lst"));
        foreach (int id in values)
        {
            if (id <= 0 || id >= 1100)
                return empty;

            if (!files.TryGetValue((uint)id, out string? filePath) ||
                !ReadNpcFavorRule(pvf.ReadText("npc/" + filePath), out NpcFavorRule rule))
            {
                DnfLog.Warn("pvf", $"NPC favor rule unsupported npc={id}");
                continue;
            }
            catalog.Npcs.TryAdd((ushort)id, rule);
        }

        DnfLog.Info("pvf", $"NPC favor loaded npcs={catalog.Npcs.Count}");
        return catalog;
    }

    /// <summary>
    /// 计算本次向 NPC 赠礼产生的好感度变化量（对应 npc_favor.h NpcGiftDelta）。
    /// </summary>
    public static int NpcGiftDelta(
        NpcFavorRule rule,
        uint level,
        byte mood,
        uint item,
        string group,
        uint count,
        out bool insufficient)
    {
        insufficient = false;
        if (rule is null)
            return 0;

        int positive = 0;
        int negative = 0;
        foreach (NpcGiftPreference pref in rule.Preferences)
        {
            if (pref.Level != level || (pref.Item != 0 ? pref.Item != item : pref.Group != group))
                continue;

            if (pref.Delta > 0)
            {
                if (count < pref.Minimum)
                    insufficient = true;
                else
                    positive = Math.Max(positive, pref.Delta);
            }
            else
            {
                negative = negative == 0 ? pref.Delta : Math.Max(negative, pref.Delta);
            }
        }

        return positive != 0 && mood < 3 ? positive * rule.MoodRates[mood] / 100 : negative;
    }
}
