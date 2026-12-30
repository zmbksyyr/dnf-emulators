#nullable enable
using System;
using System.Globalization;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public readonly record struct Cn110GuildCombatBonus(
    int Strength,
    int Vitality,
    int Intelligence,
    int Spirit,
    int AttackSpeedPercent,
    int CastSpeedPercent,
    int MoveSpeedPercent,
    int BonusAttack,
    int CriticalPercent,
    string SourceSummary)
{
    public static Cn110GuildCombatBonus Zero { get; } = new(0, 0, 0, 0, 0, 0, 0, 0, 0, "");

    public bool IsActive =>
        Strength != 0 || Vitality != 0 || Intelligence != 0 || Spirit != 0 ||
        AttackSpeedPercent != 0 || CastSpeedPercent != 0 || MoveSpeedPercent != 0 ||
        BonusAttack != 0 || CriticalPercent != 0;

    public Cn110GuildCombatBonus Combine(Cn110GuildCombatBonus other)
    {
        if (!IsActive) return other;
        if (!other.IsActive) return this;
        string summary = string.IsNullOrEmpty(SourceSummary)
            ? other.SourceSummary
            : string.IsNullOrEmpty(other.SourceSummary)
                ? SourceSummary
                : SourceSummary + "+" + other.SourceSummary;
        return new Cn110GuildCombatBonus(
            Strength + other.Strength,
            Vitality + other.Vitality,
            Intelligence + other.Intelligence,
            Spirit + other.Spirit,
            AttackSpeedPercent + other.AttackSpeedPercent,
            CastSpeedPercent + other.CastSpeedPercent,
            MoveSpeedPercent + other.MoveSpeedPercent,
            BonusAttack + other.BonusAttack,
            CriticalPercent + other.CriticalPercent,
            summary);
    }

    public bool EqualsStats(Cn110GuildCombatBonus other) =>
        Strength == other.Strength &&
        Vitality == other.Vitality &&
        Intelligence == other.Intelligence &&
        Spirit == other.Spirit &&
        AttackSpeedPercent == other.AttackSpeedPercent &&
        CastSpeedPercent == other.CastSpeedPercent &&
        MoveSpeedPercent == other.MoveSpeedPercent &&
        BonusAttack == other.BonusAttack &&
        CriticalPercent == other.CriticalPercent;
}

public sealed partial class Cn110GuildR28
{
    public const string BuffDdl = """
        CREATE TABLE IF NOT EXISTS cn110_guild_buff_r30(
            guild_id INTEGER PRIMARY KEY REFERENCES cn110_guild_r28(guild_id) ON DELETE CASCADE,
            stat_until INTEGER NOT NULL DEFAULT 0 CHECK(stat_until>=0),
            stat_level INTEGER NOT NULL DEFAULT 1 CHECK(stat_level BETWEEN 1 AND 5),
            exp_until INTEGER NOT NULL DEFAULT 0 CHECK(exp_until>=0));
        """;

    // Default values verified from CN115 PVF etc/guild.etc (items 10149667/10150602: +60 STR/VIT/INT/SPR)
    // and etc/guildreform.etc [training buff info] (NPC 400001064 Lv1..4).
    public Cn110GuildCombatBonus StatBuffBonus { get; set; } = new(60, 60, 60, 60, 0, 0, 0, 0, 0, "公会属性");

    public long StatBuffDailyFunds { get; set; } = 3000;

    public Func<int, Cn110GuildCombatBonus> CoachBuffByLevel { get; set; } = DefaultCoachBuff;

    public Func<int, Cn110GuildCombatBonus> TrainerSlotBuffByIndex { get; set; } = DefaultTrainerSlotBuff;

    public static Cn110GuildCombatBonus DefaultCoachBuff(int level) => Math.Clamp(level, 1, 4) switch
    {
        1 => new(40, 40, 40, 40, 1, 1, 1, 25, 1, "教官Lv1"),
        2 => new(50, 50, 50, 50, 2, 2, 2, 30, 2, "教官Lv2"),
        3 => new(60, 60, 60, 60, 3, 3, 3, 35, 3, "教官Lv3"),
        _ => new(80, 80, 80, 80, 4, 4, 4, 50, 5, "教官Lv4")
    };

    public static Cn110GuildCombatBonus DefaultTrainerSlotBuff(int slotIndex)
    {
        if (slotIndex is < 0 or >= 16) return Cn110GuildCombatBonus.Zero;
        int group = slotIndex / 4;
        int lv = (slotIndex % 4) + 1;
        Cn110GuildCombatBonus tier = DefaultCoachBuff(lv);
        return group switch
        {
            0 => new(0, 0, 0, 0, 0, 0, 0, tier.BonusAttack, 0, $"教官三攻Lv{lv}"),
            1 => new(0, 0, 0, 0, 0, 0, 0, 0, tier.CriticalPercent, $"教官暴击Lv{lv}"),
            2 => new(0, 0, 0, 0, tier.AttackSpeedPercent, tier.CastSpeedPercent, tier.MoveSpeedPercent, 0, 0, $"教官三速Lv{lv}"),
            _ => new(tier.Strength, tier.Vitality, tier.Intelligence, tier.Spirit, 0, 0, 0, 0, 0, $"教官四维Lv{lv}")
        };
    }

    /// <summary>
    /// Computes the live combat buff bonus purely from the character's current guild membership
    /// and unexpired guild buff / coach contract timestamps. Never stacks across maps, revives,
    /// or relogs, and never leaks to non-members or expired contracts.
    /// </summary>
    public Cn110GuildCombatBonus ActiveCombatBonus(long characterId)
    {
        if (characterId <= 0) return Cn110GuildCombatBonus.Zero;
        long now = clock.GetUtcNow().ToUnixTimeSeconds();
        try
        {
            using var db = factory.Open();
            long guildId;
            long statUntil;
            int coachLevel;
            long coachFinish;
            long coachContract;
            using (var q = db.CreateCommand())
            {
                q.CommandText = """
                    SELECT m.guild_id,
                           COALESCE(b.stat_until, 0),
                           COALESCE(n.level, 0),
                           COALESCE(n.finish, 0),
                           COALESCE(n.contract, 0)
                    FROM cn110_guild_member_r28 m
                    JOIN cn110_guild_r28 g ON g.guild_id = m.guild_id
                    LEFT JOIN cn110_guild_buff_r30 b ON b.guild_id = m.guild_id
                    LEFT JOIN cn110_guild_npc_r30 n ON n.guild_id = m.guild_id AND n.npc = 'coach'
                    WHERE m.character_id = $c
                    """;
                q.Parameters.AddWithValue("$c", characterId);
                using var reader = q.ExecuteReader();
                if (!reader.Read()) return Cn110GuildCombatBonus.Zero;
                guildId = reader.GetInt64(0);
                statUntil = reader.GetInt64(1);
                coachLevel = reader.GetInt32(2);
                coachFinish = reader.GetInt64(3);
                coachContract = reader.GetInt64(4);
            }

            Cn110GuildCombatBonus bonus = Cn110GuildCombatBonus.Zero;
            if (statUntil > now)
            {
                bonus = bonus.Combine(StatBuffBonus);
            }
            if (coachContract > now && coachLevel > 0)
            {
                int effectiveLevel = Math.Clamp(coachFinish > 0 && coachFinish <= now ? coachLevel + 1 : coachLevel, 1, 4);
                bool hasActiveSlots = false;
                Cn110GuildCombatBonus slotBonus = Cn110GuildCombatBonus.Zero;
                try
                {
                    using var sq = db.CreateCommand();
                    sq.CommandText = "SELECT slot_index, state FROM cn110_guild_trainer_buff_r30 WHERE guild_id=$g AND character_id=$c ORDER BY slot_index";
                    sq.Parameters.AddWithValue("$g", guildId);
                    sq.Parameters.AddWithValue("$c", characterId);
                    using var sr = sq.ExecuteReader();
                    while (sr.Read())
                    {
                        int slot = sr.GetInt32(0);
                        int state = sr.GetInt32(1);
                        if (state == 3 && slot is >= 0 and < 16 && ((slot % 4) + 1) <= effectiveLevel)
                        {
                            hasActiveSlots = true;
                            slotBonus = slotBonus.Combine(TrainerSlotBuffByIndex(slot));
                        }
                    }
                }
                catch (SqliteException)
                {
                    hasActiveSlots = false;
                }
                bonus = bonus.Combine(hasActiveSlots ? slotBonus : CoachBuffByLevel(effectiveLevel));
            }
            return bonus;
        }
        catch (SqliteException)
        {
            return Cn110GuildCombatBonus.Zero;
        }
    }

    /// <summary>
    /// 角色面板只写守护石和有效期内的公会属性；教官另走 N1814，避免重复叠加。
    /// 与 ReadHallNpcs 一致：优先旧表，缺行取扩展表，新公会默认有一级守护石。
    /// </summary>
    public Cn110GuildCombatBonus ActivePersistentCombatBonus(long characterId)
    {
        if (characterId <= 0) return Cn110GuildCombatBonus.Zero;
        long now = clock.GetUtcNow().ToUnixTimeSeconds();
        try
        {
            using var db = factory.Open();
            long statUntil = 0;
            int stoneLevel = 0;
            using (var q = db.CreateCommand())
            {
                q.CommandText = """
                    SELECT COALESCE(b.stat_until, 0), COALESCE(n.level, e.level, 1)
                    FROM cn110_guild_member_r28 m
                    JOIN cn110_guild_r28 g ON g.guild_id = m.guild_id
                    LEFT JOIN cn110_guild_buff_r30 b ON b.guild_id = m.guild_id
                    LEFT JOIN cn110_guild_npc_r30 n ON n.guild_id = m.guild_id AND n.npc = 'stone'
                    LEFT JOIN cn110_guild_npc_ext_r30 e ON e.guild_id = m.guild_id AND e.npc_id = 400001060
                    WHERE m.character_id = $c
                    """;
                q.Parameters.AddWithValue("$c", characterId);
                using var reader = q.ExecuteReader();
                if (!reader.Read()) return Cn110GuildCombatBonus.Zero;
                statUntil = reader.GetInt64(0);
                stoneLevel = reader.GetInt32(1);
            }
            Cn110GuildCombatBonus bonus = Cn110GuildCombatBonus.Zero;
            if (stoneLevel >= 1)
            {
                int level = Math.Clamp(stoneLevel, 1, 5);
                bonus = bonus.Combine(new Cn110GuildCombatBonus(120, 120, 120, 120, 0, 0, 0, 0, 0, $"守护石Lv{level}·四维+120"));
            }
            if (statUntil > now) bonus = bonus.Combine(StatBuffBonus);
            return bonus;
        }
        catch (SqliteException)
        {
            return Cn110GuildCombatBonus.Zero;
        }
    }

    private string Buff(SqliteCommand q, long guild, bool leader, string input, long now)
    {
        if (guild == 0) return "需要公会成员身份。";
        var parts = input.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        q.Parameters.AddWithValue("$now", now);
        int Write(string sql) { q.CommandText = sql; return q.ExecuteNonQuery(); }
        long N(string sql) { q.CommandText = sql; return Convert.ToInt64(q.ExecuteScalar() ?? 0, CultureInfo.InvariantCulture); }

        Write("INSERT OR IGNORE INTO cn110_guild_hall_r30(guild_id) VALUES($g)");
        Write("INSERT OR IGNORE INTO cn110_guild_buff_r30(guild_id) VALUES($g)");

        long statUntil = N("SELECT stat_until FROM cn110_guild_buff_r30 WHERE guild_id=$g");
        long coachLevel = N("SELECT COALESCE((SELECT CASE WHEN finish>0 AND finish<=$now THEN level+1 ELSE level END FROM cn110_guild_npc_r30 WHERE guild_id=$g AND npc='coach'),0)");
        long coachContract = N("SELECT COALESCE((SELECT contract FROM cn110_guild_npc_r30 WHERE guild_id=$g AND npc='coach'),0)");

        if (parts.Length == 0 || parts[0] == "status")
        {
            Cn110GuildCombatBonus active = Cn110GuildCombatBonus.Zero;
            if (statUntil > now) active = active.Combine(StatBuffBonus);
            if (coachContract > now && coachLevel > 0) active = active.Combine(CoachBuffByLevel((int)coachLevel));
            if (!active.IsActive)
                return "当前公会战斗增益未激活。会长可输入 #guild buff on [天数] 或续约训练教官 #guild hall coach days。";
            long statRemain = Math.Max(0, statUntil - now);
            long coachRemain = Math.Max(0, coachContract - now);
            return $"公会战斗增益已生效({active.SourceSummary})：四维+{active.Strength}/{active.Vitality}/{active.Intelligence}/{active.Spirit}，三速+{active.AttackSpeedPercent}%，属性剩余{statRemain}秒，教官剩余{coachRemain}秒。";
        }

        if (!leader) return "仅会长可开启或关闭公会增益。";

        if (parts[0] == "off")
        {
            Write("UPDATE cn110_guild_buff_r30 SET stat_until=0 WHERE guild_id=$g");
            return "已关闭公会属性增益。";
        }

        if (parts[0] == "on")
        {
            int days = 7;
            if (parts.Length >= 2 && (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out days) || days is < 1 or > 90))
                return "天数须在 1 到 90 之间。";
            long newUntil = Math.Max(now, statUntil) + days * 86400L;
            if (newUntil > now + 90L * 86400L) return "公会属性增益累计剩余不得超过90天。";
            long fundCost = checked(Math.Max(0, StatBuffDailyFunds) * days);
            q.Parameters.AddWithValue("$fundCost", fundCost);
            if (fundCost > 0 && Write("UPDATE cn110_guild_hall_r30 SET funds=funds-$fundCost WHERE guild_id=$g AND funds>=$fundCost") != 1)
                return $"公会资金不足，需要 {fundCost} 公会资金。";
            q.Parameters.AddWithValue("$until", newUntil);
            Write("UPDATE cn110_guild_buff_r30 SET stat_until=$until WHERE guild_id=$g");
            return $"公会属性增益已激活 {days} 天（四维+{StatBuffBonus.Strength}，消耗资金 {fundCost}）。";
        }

        return "用法：#guild buff | #guild buff on [天数] | #guild buff off。";
    }
}
