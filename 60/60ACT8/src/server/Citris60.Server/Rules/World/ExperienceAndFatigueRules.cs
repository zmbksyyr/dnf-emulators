using System.Globalization;

namespace Citris60.Server;

/// <summary>
/// 服务端经验倍率与 COF 参数配置（对应 C++ experience_parameters.h ExperienceParameters）。
/// </summary>
public sealed class ExperienceParameters
{
    public bool Valid { get; set; }
    public float Clear { get; set; }
    public float Monster { get; set; }
    public float[] Party { get; set; } = new float[4];
    public float[] Difficulty { get; set; } = new float[4];
    public float[] Rank { get; set; } = new float[5];
    public float[] MonsterKind { get; set; } = new float[4];
    public uint[] Cof { get; set; } = new uint[4];
    public bool CofConfigured { get; set; }
}

/// <summary>
/// 副本通关结算经验输入参数（对应 C++ experience_reward.h ExperienceRewardInput）。
/// </summary>
public sealed class ExperienceRewardInput
{
    public uint BaseMonsterExp { get; set; }
    public uint KilledMonsterCount { get; set; }
    public uint PartyMemberCount { get; set; } = 1;
    public float PartyBonusRate { get; set; } = 1.0f;
    public float DifficultyBonusRate { get; set; } = 1.0f;
    public float DungeonExpWeight { get; set; } = 1.0f;
    public float LevelPenaltyRate { get; set; } = 1.0f;
    public float RankBonusRate { get; set; }
    public float ItemBonusRate { get; set; }
    public byte ChannelBonusPercent { get; set; }
    public ushort PcRoomBonusPercent { get; set; }
    public ushort PremiumBonusPercent { get; set; }
    public ushort EventBonusPercent { get; set; }
    public ushort BurningBonusPercent { get; set; }
    public uint PartyEventBonusPercent { get; set; }
    public ushort AvatarBonusPercent { get; set; }
    public ushort PetBonusPercent { get; set; }
}

/// <summary>
/// 副本通关经验结算各分项结果（对应 C++ experience_reward.h ClearExperienceReward）。
/// </summary>
public sealed class ClearExperienceReward
{
    public uint Base { get; set; }
    public uint Rank { get; set; }
    public uint Channel { get; set; }
    public uint Total { get; set; }
    public uint PcRoom { get; set; }
    public uint Premium { get; set; }
    public uint Item { get; set; }
    public uint Event { get; set; }
    public uint Burning { get; set; }
    public uint PartyEvent { get; set; }
    public uint Avatar { get; set; }
    public uint Pet { get; set; }
}

/// <summary>
/// 角色虚弱体力状态快照（对应 C++ stamina.h StaminaState）。
/// </summary>
public struct StaminaState
{
    public byte Value;
    public long UpdatedAt;

    public StaminaState()
    {
        Value = 100;
        UpdatedAt = 0;
    }

    public StaminaState(byte value, long updatedAt = 0)
    {
        Value = value;
        UpdatedAt = updatedAt;
    }
}

/// <summary>
/// 燃烧疲劳阶段规则条目（对应 C++ burning_fatigue.h BurningFatigueRule）。
/// </summary>
public struct BurningFatigueRule
{
    public ushort Threshold;
    public ushort Experience;
    public ushort Refill;

    public BurningFatigueRule(ushort threshold = 0, ushort experience = 0, ushort refill = 0)
    {
        Threshold = threshold;
        Experience = experience;
        Refill = refill;
    }
}

/// <summary>
/// 每日凌晨 6 点自动补发物品规则（对应 C++ daily_reset.h DailyItemRule）。
/// </summary>
public sealed class DailyItemRule
{
    public uint Item { get; set; }
    public uint MinimumLevel { get; set; }
    public uint TargetCount { get; set; }
    public long ExpiresUtc { get; set; } = long.MaxValue;
    public bool Replace { get; set; }
}

/// <summary>
/// 经验等级、等级惩罚、通关经验、组队活动加成、虚弱体力、燃烧疲劳与每日重置规则
/// （对应 C++ experience_levels.h / experience_parameters.h / experience_penalty.h / experience_reward.h /
/// party_event_experience.h / stamina.h / burning_fatigue.h / daily_reset.h）。
/// </summary>
public static class ExperienceAndFatigueRules
{
    public const byte CharacterLevelLimit = 60;

    /// <summary>
    /// 计算受等级上限（60 级）封顶后的实际可获得经验增量（满级丢弃溢出，对应 experience_levels.h CappedExperienceGain）。
    /// </summary>
    public static uint CappedExperienceGain(
        byte level,
        uint current,
        uint requested,
        IReadOnlyList<uint> thresholds)
    {
        if (level >= CharacterLevelLimit)
            return 0;
        if (thresholds is null || thresholds.Count < CharacterLevelLimit - 1)
            return requested;

        uint cap = thresholds[CharacterLevelLimit - 2];
        return current >= cap ? 0u : Math.Min(requested, cap - current);
    }

    /// <summary>
    /// 解析经验升级阈值表，支持 signedEncoding 有符号 32 位补码编码阈值兼容（对应 experience_levels.h ParseExperienceLevels）。
    /// </summary>
    public static bool ParseExperienceLevels(
        string text,
        out List<uint> thresholds,
        bool signedEncoding = false)
    {
        thresholds = [];
        if (string.IsNullOrEmpty(text))
            return false;

        var parsed = new List<uint>();
        foreach (string rawLine in CharacterGrowthAndSkillRules.EnumerateLines(text))
        {
            string line = CharacterGrowthAndSkillRules.StripLineComment(rawLine);
            List<string> tokens = CharacterGrowthAndSkillRules.SplitAsciiWhitespace(line);
            foreach (string token in tokens)
            {
                int digits = signedEncoding && token.Length > 0 && token[0] == '-' ? 1 : 0;
                if (digits == token.Length)
                    return false;

                for (int i = digits; i < token.Length; i++)
                {
                    if (token[i] is < '0' or > '9')
                        return false;
                }

                if (!long.TryParse(token, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long encoded) ||
                    encoded < (signedEncoding ? int.MinValue : 0L) ||
                    encoded > uint.MaxValue)
                {
                    return false;
                }

                uint value = unchecked((uint)encoded);
                if (value == 0 || (parsed.Count > 0 && value <= parsed[^1]))
                    return false;

                parsed.Add(value);
            }
        }

        if (parsed.Count == 0 || parsed.Count >= byte.MaxValue)
            return false;

        thresholds = parsed;
        return true;
    }

    /// <summary>
    /// 根据累计经验值二分查找当前角色等级（上限 CharacterLevelLimit=60，对应 experience_levels.h ExperienceLevel）。
    /// </summary>
    public static byte ExperienceLevel(uint total, IReadOnlyList<uint> thresholds)
    {
        if (thresholds is null || thresholds.Count == 0)
            return 1;

        int lo = 0;
        int hi = thresholds.Count;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (thresholds[mid] <= total)
                lo = mid + 1;
            else
                hi = mid;
        }

        return (byte)Math.Min((int)CharacterLevelLimit, 1 + lo);
    }

    /// <summary>
    /// 解析服务端经验倍率与 COF 参数脚本（对应 experience_parameters.h ParseExperienceParameters）。
    /// </summary>
    public static bool ParseExperienceParameters(
        string text,
        out ExperienceParameters result,
        out string error)
    {
        result = new ExperienceParameters();
        error = string.Empty;

        ReadOnlySpan<string> tags =
        [
            "[clear exp bonusrate]", "[monster exp bonusrate]",
            "[party user number exp bonusrate]", "[dungeon difficulty exp bonusrate]",
            "[clear rank exp bonusrate]", "[drop bonusrate of monster kind]",
            "[increase abuse point]", "[decrease abuse point]",
            "[abuse point penalty]", "[decrease experience point]",
        ];
        ReadOnlySpan<int> counts = [1, 1, 4, 4, 5, 4, 1, 1, 1, 1];

        var values = new List<float>[10];
        for (int i = 0; i < 10; i++)
            values[i] = [];

        Span<bool> seen = stackalloc bool[10];
        int current = -1;

        if (!string.IsNullOrEmpty(text))
        {
            foreach (string rawLine in CharacterGrowthAndSkillRules.EnumerateLines(text))
            {
                string line = CharacterGrowthAndSkillRules.StripLineComment(rawLine).TrimStart(' ', '\t', '\r');
                if (line.Length == 0)
                    continue;

                if (line[0] == '[')
                {
                    current = -1;
                    int end = line.IndexOf(']');
                    string tag = end < 0 ? line : line[..(end + 1)];
                    for (int i = 0; i < 10; i++)
                    {
                        if (tag == tags[i])
                        {
                            if (seen[i])
                            {
                                error = $"duplicate {tag}";
                                return false;
                            }
                            seen[i] = true;
                            current = i;
                            line = end < 0 ? string.Empty : line[(end + 1)..];
                            break;
                        }
                    }
                }

                if (current < 0)
                    continue;

                List<string> rowTokens = CharacterGrowthAndSkillRules.SplitAsciiWhitespace(line);
                foreach (string tok in rowTokens)
                {
                    if (!float.TryParse(tok, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) ||
                        !float.IsFinite(value) ||
                        value < 0f ||
                        values[current].Count >= counts[current])
                    {
                        error = $"invalid values for {tags[current]}";
                        return false;
                    }
                    values[current].Add(value);
                }
            }
        }

        for (int i = 0; i < 6; i++)
        {
            if (!seen[i] || values[i].Count != counts[i])
            {
                error = $"missing values for {tags[i]}";
                return false;
            }
        }

        result.Clear = values[0][0];
        result.Monster = values[1][0];
        for (int i = 0; i < 4; i++)
        {
            result.Party[i] = values[2][i];
            result.Difficulty[i] = values[3][i];
            result.MonsterKind[i] = values[5][i];
        }
        for (int i = 0; i < 5; i++)
            result.Rank[i] = values[4][i];

        for (int i = 6; i < 10; i++)
        {
            if (seen[i])
                result.CofConfigured = true;
        }

        if (result.CofConfigured)
        {
            for (int i = 6; i < 10; i++)
            {
                if (!seen[i] ||
                    values[i].Count != 1 ||
                    (double)values[i][0] >= 4294967296.0 ||
                    MathF.Floor(values[i][0]) != values[i][0])
                {
                    error = $"invalid or missing values for {tags[i]}";
                    return false;
                }
                result.Cof[i - 6] = (uint)values[i][0];
            }
        }

        result.Valid = true;
        return true;
    }

    /// <summary>
    /// 解析副本脚本中的 [experience increasing point] 经验权重（未配置时默认 1.0f，对应 experience_parameters.h ParseDungeonExperienceWeight）。
    /// </summary>
    public static bool ParseDungeonExperienceWeight(string text, out float weight)
    {
        weight = 1.0f;
        if (string.IsNullOrEmpty(text))
            return true;

        bool seen = false;
        bool reading = false;
        bool found = false;
        float value = 1.0f;

        foreach (string rawLine in CharacterGrowthAndSkillRules.EnumerateLines(text))
        {
            string line = CharacterGrowthAndSkillRules.StripLineComment(rawLine).TrimStart(' ', '\t', '\r');
            if (line.Length == 0)
                continue;

            if (line[0] == '[')
            {
                if (reading && !found)
                    return false;

                int end = line.IndexOf(']');
                string tag = end < 0 ? line : line[..(end + 1)];
                reading = tag == "[experience increasing point]";
                if (!reading)
                    continue;
                if (seen)
                    return false;
                seen = true;
                line = end < 0 ? string.Empty : line[(end + 1)..];
            }

            if (!reading)
                continue;

            List<string> tokens = CharacterGrowthAndSkillRules.SplitAsciiWhitespace(line);
            if (tokens.Count == 0)
                continue;
            if (found ||
                tokens.Count != 1 ||
                !float.TryParse(tokens[0], NumberStyles.Float, CultureInfo.InvariantCulture, out value) ||
                !float.IsFinite(value) ||
                value < 0f)
            {
                return false;
            }
            found = true;
        }

        if (seen && !found)
            return false;

        weight = value;
        return true;
    }

    /// <summary>
    /// 等级压制经验倍率（国服 2010 年 ACT8 同期玩家实测表；见 7k7k 2010-06-25《DNF刷图获取经验值详细分析》、
    /// 新浪游戏 2010-05-07《深度分析 DNF 升级经验获得详解》）。
    /// 源表的“你等级压制怪的级数” = 角色等级 − 怪物等级，这里统一换算为 difference = 怪物等级 − 角色等级：
    ///   压制 -7 以下（difference ≥ 7）→ 很少 0.05；压制 -6 → 0.7；-5 → 1.2；-4 → 1.12；-3 → 1.07；
    ///   -2 → 1.04；-1 → 1.01；0 → 1.0；1 → 0.98；2 → 0.95；3 → 0.88；4 → 0.79；5 → 0.5；
    ///   6 以上（difference ≤ -6）→ 很少 0.05。
    /// 注：此前沿用台服/ACT12 参考端 experience_penalty.h 的 A66BaseExperiencePenalty 表（-4→0.75、1~3→1.12、7~9→0.7/0.6/0.5 等），
    /// 与国服 2010 实测表不符，已按用户“最大限度还原国服 ACT8 经验细节”的要求替换。
    /// “很少”取服务端既有下限 0.05。
    /// </summary>
    public static float Act8ExperiencePenalty(byte characterLevel, byte monsterLevel)
    {
        int difference = (int)monsterLevel - (int)characterLevel;

        return difference switch
        {
            >= 7 => 0.05f,
            6 => 0.7f,
            5 => 1.2f,
            4 => 1.12f,
            3 => 1.07f,
            2 => 1.04f,
            1 => 1.01f,
            0 => 1.0f,
            -1 => 0.98f,
            -2 => 0.95f,
            -3 => 0.88f,
            -4 => 0.79f,
            -5 => 0.5f,
            _ => 0.05f, // difference ≤ -6：比怪高 6 级以上，经验“很少，忽略不计”
        };
    }

    /// <summary>
    /// 对通关经验奖励各分项应用 COF 惩罚并归并舍入差额至 Base（对应 experience_reward.h ApplyCofPenalty）。
    /// </summary>
    public static void ApplyCofPenalty(ClearExperienceReward reward, uint points, ushort reliefPercent = 0)
    {
        if (reward is null)
            return;

        // id=40「COF 指数活动」自定义模拟：按比例折算 COF 指数后再套用原惩罚曲线（100% 减免 = 无惩罚）。
        if (reliefPercent > 0)
        {
            points = reliefPercent >= 100 ? 0u : (uint)((ulong)points * (100u - reliefPercent) / 100u);
        }

        uint total = CofRules.Experience(reward.Total, points);
        reward.Base = CofRules.Experience(reward.Base, points);
        reward.Rank = CofRules.Experience(reward.Rank, points);
        reward.Channel = CofRules.Experience(reward.Channel, points);
        reward.PcRoom = CofRules.Experience(reward.PcRoom, points);
        reward.Premium = CofRules.Experience(reward.Premium, points);
        reward.Item = CofRules.Experience(reward.Item, points);
        reward.Event = CofRules.Experience(reward.Event, points);
        reward.Burning = CofRules.Experience(reward.Burning, points);
        reward.PartyEvent = CofRules.Experience(reward.PartyEvent, points);
        reward.Avatar = CofRules.Experience(reward.Avatar, points);
        reward.Pet = CofRules.Experience(reward.Pet, points);

        unchecked
        {
            uint components = reward.Base + reward.Rank + reward.Channel + reward.PcRoom +
                              reward.Premium + reward.Item + reward.Event + reward.Burning +
                              reward.PartyEvent + reward.Avatar + reward.Pet;
            reward.Base += total - components;
        }
        reward.Total = total;
    }

    /// <summary>
    /// 计算 Citris 原生副本通关结算经验及各渠道加成（对应 experience_reward.h CalculateCitrisBaseClearExp）。
    /// </summary>
    public static bool CalculateCitrisBaseClearExp(ExperienceRewardInput input, out ClearExperienceReward result)
    {
        result = new ClearExperienceReward();
        if (input is null ||
            input.PartyMemberCount == 0 || input.PartyMemberCount > 4 ||
            !float.IsFinite(input.PartyBonusRate) || !float.IsFinite(input.DifficultyBonusRate) ||
            !float.IsFinite(input.DungeonExpWeight) || !float.IsFinite(input.LevelPenaltyRate) ||
            !float.IsFinite(input.RankBonusRate) || !float.IsFinite(input.ItemBonusRate) ||
            input.PartyBonusRate < 0.0f || input.DifficultyBonusRate < 0.0f ||
            input.DungeonExpWeight < 0.0f || input.LevelPenaltyRate < 0.0f ||
            input.RankBonusRate < 0.0f || input.ItemBonusRate < 0.0f)
        {
            return false;
        }

        double perMember = (double)input.KilledMonsterCount * input.BaseMonsterExp / 2.0 * input.PartyBonusRate;
        double weighted = perMember * input.DifficultyBonusRate * input.DungeonExpWeight;
        if (!double.IsFinite(weighted) || weighted < 0.0 || weighted > uint.MaxValue)
            return false;

        double distributed = (uint)weighted * (double)input.LevelPenaltyRate / (double)input.PartyMemberCount;
        if (!double.IsFinite(distributed) || distributed < 0.0 || distributed > uint.MaxValue)
            return false;

        uint baseExp = (uint)distributed;
        double item = baseExp * (double)input.ItemBonusRate;
        if (!double.IsFinite(item) || item > uint.MaxValue)
            return false;

        double rank = baseExp * (double)input.RankBonusRate;
        float channelRate = input.ChannelBonusPercent / 100.0f;
        double channel = baseExp * (double)channelRate;
        float pcRoomRate = input.PcRoomBonusPercent / 100.0f;
        double pcRoom = baseExp * (double)pcRoomRate;
        float premiumRate = input.PremiumBonusPercent / 100.0f;
        double premium = baseExp * (double)premiumRate;

        if (!double.IsFinite(rank) ||
            rank > uint.MaxValue ||
            channel > uint.MaxValue ||
            pcRoom > uint.MaxValue ||
            premium > uint.MaxValue)
        {
            return false;
        }

        static uint EligibleBonus(double amount, ushort percent)
        {
            uint truncated = (uint)amount;
            return percent != 0 && truncated == 0 ? 1u : truncated;
        }

        uint channelBonus = EligibleBonus(channel, input.ChannelBonusPercent);
        uint pcRoomBonus = EligibleBonus(pcRoom, input.PcRoomBonusPercent);
        uint premiumBonus = EligibleBonus(premium, input.PremiumBonusPercent);

        ulong eventBonus = (ulong)baseExp * input.EventBonusPercent / 100UL;
        ulong burningBonus = (ulong)baseExp * input.BurningBonusPercent / 100UL;
        ulong partyEventBonus = (ulong)baseExp * input.PartyEventBonusPercent / 100UL;
        if (eventBonus > uint.MaxValue || burningBonus > uint.MaxValue || partyEventBonus > uint.MaxValue)
            return false;

        ulong EquipmentBonus(ushort percent)
            => percent != 0 ? Math.Max(1UL, (ulong)baseExp * percent / 100UL) : 0UL;

        ulong avatar = EquipmentBonus(input.AvatarBonusPercent);
        ulong pet = EquipmentBonus(input.PetBonusPercent);
        ulong total = (ulong)baseExp + (uint)rank + channelBonus + pcRoomBonus + premiumBonus +
                      (uint)item + eventBonus + burningBonus + partyEventBonus + avatar + pet;
        if (total > uint.MaxValue)
            return false;

        result.Avatar = (uint)avatar;
        result.Pet = (uint)pet;
        result.Event = (uint)eventBonus;
        result.Burning = (uint)burningBonus;
        result.PartyEvent = (uint)partyEventBonus;
        result.Item = (uint)item;
        result.Base = baseExp;
        result.Rank = (uint)rank;
        result.Channel = channelBonus;
        result.PcRoom = pcRoomBonus;
        result.Premium = premiumBonus;
        result.Total = (uint)total;
        return true;
    }

    /// <summary>
    /// 计算组队男女搭配与女枪手组队活动经验百分比加成（EventEffects 重载，对应 party_event_experience.h PartyEventExperiencePercent）。
    /// </summary>
    public static bool PartyEventExperiencePercent(
        EventEffects effects,
        ReadOnlySpan<byte> jobs,
        out uint percent)
        => PartyEventExperiencePercent(
            effects.CoupleExperiencePercent,
            effects.FemaleGunnerPartyPercent,
            effects.PartyExperiencePercent,
            effects.QuickPartyExperiencePercent,
            effects.PriestPartyExperiencePercent,
            jobs,
            out percent);

    /// <summary>
    /// 计算组队男女搭配与女枪手组队活动经验百分比加成（EventEffects + IReadOnlyList 重载）。
    /// </summary>
    public static bool PartyEventExperiencePercent(
        EventEffects effects,
        IReadOnlyList<byte> jobs,
        out uint percent)
        => PartyEventExperiencePercent(
            effects.CoupleExperiencePercent,
            effects.FemaleGunnerPartyPercent,
            effects.PartyExperiencePercent,
            effects.QuickPartyExperiencePercent,
            effects.PriestPartyExperiencePercent,
            jobs,
            out percent);

    /// <summary>
    /// 计算组队男女搭配与女枪手组队活动经验百分比加成（对应 party_event_experience.h PartyEventExperiencePercent）。
    /// </summary>
    public static bool PartyEventExperiencePercent(
        ushort coupleExperiencePercent,
        ushort femaleGunnerPartyPercent,
        ReadOnlySpan<byte> jobs,
        out uint percent)
        => PartyEventExperiencePercent(
            coupleExperiencePercent,
            femaleGunnerPartyPercent,
            0,
            0,
            0,
            jobs,
            out percent);

    /// <summary>
    /// 计算组队经验活动加成：75 情侣（男女搭配）、54 女枪手、53 与圣职者组队（队内有职业 4）、
    /// 24 组队经验 / 25 快速组队奖励经验（2 人及以上组队；二者同时开启取较大值，不叠加）。
    /// </summary>
    public static bool PartyEventExperiencePercent(
        ushort coupleExperiencePercent,
        ushort femaleGunnerPartyPercent,
        ushort partyExperiencePercent,
        ushort quickPartyExperiencePercent,
        ushort priestPartyExperiencePercent,
        ReadOnlySpan<byte> jobs,
        out uint percent)
    {
        percent = 0;
        if (jobs.Length != 4)
            return false;

        uint count = 0;
        bool male = false;
        bool female = false;
        bool gunner = false;
        bool priest = false;

        foreach (byte job in jobs)
        {
            if (job == byte.MaxValue)
                continue;
            if (job > 6)
                return false;
            count++;
            male |= job is 0 or 2 or 4;
            female |= job is 1 or 3 or 5 or 6;
            // s158：ACT8 无女枪手（job 5 不可创建），活动 54 改判为「队内有 ACT8 实有女性职业（格斗家 1 / 魔法师 3 / 暗夜使者 6）」
            gunner |= job is 1 or 3 or 6;
            priest |= job == 4;
        }

        if (count < 2)
            return true;

        if (male && female)
            percent += coupleExperiencePercent;
        if (gunner)
            percent += femaleGunnerPartyPercent;
        if (priest)
            percent += priestPartyExperiencePercent;
        percent += Math.Max(partyExperiencePercent, quickPartyExperiencePercent);

        return true;
    }

    /// <summary>
    /// 计算组队男女搭配与女枪手组队活动经验百分比加成（IReadOnlyList 重载）。
    /// </summary>
    public static bool PartyEventExperiencePercent(
        ushort coupleExperiencePercent,
        ushort femaleGunnerPartyPercent,
        IReadOnlyList<byte> jobs,
        out uint percent)
        => PartyEventExperiencePercent(coupleExperiencePercent, femaleGunnerPartyPercent, 0, 0, 0, jobs, out percent);

    /// <summary>IReadOnlyList 重载：含 24/25/53 组队经验活动百分比。</summary>
    public static bool PartyEventExperiencePercent(
        ushort coupleExperiencePercent,
        ushort femaleGunnerPartyPercent,
        ushort partyExperiencePercent,
        ushort quickPartyExperiencePercent,
        ushort priestPartyExperiencePercent,
        IReadOnlyList<byte> jobs,
        out uint percent)
    {
        percent = 0;
        if (jobs is null || jobs.Count != 4)
            return false;

        Span<byte> buf = [jobs[0], jobs[1], jobs[2], jobs[3]];
        return PartyEventExperiencePercent(
            coupleExperiencePercent,
            femaleGunnerPartyPercent,
            partyExperiencePercent,
            quickPartyExperiencePercent,
            priestPartyExperiencePercent,
            buf,
            out percent);
    }

    /// <summary>
    /// 按时间流逝步进恢复虚弱体力（上限 100，对应 stamina.h RecoverStamina）。
    /// </summary>
    public static StaminaState RecoverStamina(StaminaState state, long now, uint interval, byte gain)
    {
        if (now <= 0 || interval == 0 || gain == 0 || state.Value > 100)
            return state;
        if (state.UpdatedAt <= 0 || state.Value == 100)
            return new StaminaState(state.Value, now);
        if (now <= state.UpdatedAt)
            return state;

        ulong steps = (ulong)(now - state.UpdatedAt) / interval;
        ulong needed = (100u - state.Value + gain - 1u) / gain;
        if (steps >= needed)
            return new StaminaState(100, now);

        state.Value = (byte)(state.Value + steps * gain);
        state.UpdatedAt += (long)(steps * interval);
        return state;
    }

    /// <summary>
    /// 解析燃烧疲劳配置表 [burning fatigue event param]（对应 burning_fatigue.h / game_services.cpp ReadBurningFatigueRules）。
    /// </summary>
    public static bool ReadBurningFatigueRules(string script, out List<BurningFatigueRule> result)
    {
        result = [];
        List<string> values = QuestRules.QuestValues(QuestRules.ReadQuestFields(script), "[burning fatigue event param]");
        if (values.Count < 20 || (values.Count % 10) != 0)
            return false;

        var rows = new List<BurningFatigueRule>(values.Count / 10);
        for (int i = 0; i < values.Count; i += 10)
        {
            if (!QuestRules.QuestInteger(values[i], out int threshold) ||
                !QuestRules.QuestInteger(values[i + 1], out int experience) ||
                !QuestRules.QuestInteger(values[i + 2], out int refill) ||
                threshold < 0 || threshold > ushort.MaxValue ||
                experience < 0 || experience > ushort.MaxValue ||
                refill < 0 || refill > ushort.MaxValue ||
                (rows.Count == 0 ? threshold != 0 : threshold <= rows[^1].Threshold))
            {
                return false;
            }
            rows.Add(new BurningFatigueRule((ushort)threshold, (ushort)experience, (ushort)refill));
        }

        result = rows;
        return true;
    }

    /// <summary>
    /// 根据已消耗疲劳值查询当前燃烧疲劳经验加成百分比（对应 burning_fatigue.h BurningExperience）。
    /// </summary>
    public static ushort BurningExperience(IReadOnlyList<BurningFatigueRule> rows, ushort used)
    {
        if (rows is null) return 0;
        for (int i = 1; i < rows.Count; i++)
        {
            if (used < rows[i].Threshold)
                return rows[i - 1].Experience;
        }
        return 0;
    }

    /// <summary>
    /// 判断本次疲劳跨越阈值时触发的燃烧疲劳返还点数（对应 burning_fatigue.h BurningRefill）。
    /// </summary>
    public static ushort BurningRefill(IReadOnlyList<BurningFatigueRule> rows, ushort before, ushort after)
    {
        if (rows is null) return 0;
        for (int i = 1; i < rows.Count; i++)
        {
            if (before < rows[i].Threshold && after >= rows[i].Threshold)
                return rows[i].Refill;
        }
        return 0;
    }

    /// <summary>
    /// 解析 PVF [refill item] 与外部覆盖配置 [refill] 每日补发物品规则（对应 daily_reset.h ReadDailyItemRules）。
    /// </summary>
    public static bool ReadDailyItemRules(string pvfScript, string overrides, out List<DailyItemRule> rules)
    {
        rules = [];
        var parsed = new SortedDictionary<uint, DailyItemRule>();

        var fields = QuestRules.ReadQuestFields(pvfScript);
        List<string> values = QuestRules.QuestValues(fields, "[refill item]");
        if ((values.Count % 3) != 0)
            return false;

        for (int i = 0; i < values.Count; i += 3)
        {
            string dateToken = values[i + 2];
            if (!QuestRules.QuestInteger(values[i], out int id) ||
                !QuestRules.QuestInteger(values[i + 1], out int count) ||
                id <= 0 || count < 0 ||
                dateToken.Length != 21 || dateToken[0] != '`' || dateToken[^1] != '`')
            {
                return false;
            }

            if (!DateTime.TryParseExact(
                    dateToken.AsSpan(1, 19),
                    "yyyy-MM-dd HH:mm:ss",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out DateTime dt))
            {
                return false;
            }

            long utc = new DateTimeOffset(dt, TimeSpan.Zero).ToUnixTimeSeconds();
            if (utc < 0)
                return false;

            parsed[(uint)id] = new DailyItemRule
            {
                Item = (uint)id,
                MinimumLevel = 0,
                TargetCount = (uint)count,
                ExpiresUtc = utc - 8 * 3600L,
                Replace = true,
            };
        }

        if (!QuestRules.QuestNumbers(QuestRules.ReadQuestFields(overrides), "[refill]", out List<int> configured) ||
            (configured.Count % 3) != 0)
        {
            return false;
        }

        for (int i = 0; i < configured.Count; i += 3)
        {
            if (configured[i] <= 0 ||
                configured[i + 1] < 0 || configured[i + 1] > byte.MaxValue ||
                configured[i + 2] <= 0)
            {
                return false;
            }

            parsed[(uint)configured[i]] = new DailyItemRule
            {
                Item = (uint)configured[i],
                MinimumLevel = (uint)configured[i + 1],
                TargetCount = (uint)configured[i + 2],
                ExpiresUtc = long.MaxValue,
                Replace = false,
            };
        }

        rules = [.. parsed.Values];
        return true;
    }

    /// <summary>
    /// 按东八区每日 06:00 计算给定 UTC 秒时间戳所属的游戏日编号（对应 daily_reset.h GameDayAt）。
    /// </summary>
    public static long GameDayAt(long utcSeconds)
    {
        long shifted = utcSeconds + (8 - 6) * 3600L;
        return shifted >= 0 ? shifted / 86400L : (shifted - 86399L) / 86400L;
    }

    /// <summary>
    /// 获取当前时刻所属的游戏日编号（对应 daily_reset.h CurrentGameDay）。
    /// </summary>
    public static long CurrentGameDay()
        => GameDayAt(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
}
