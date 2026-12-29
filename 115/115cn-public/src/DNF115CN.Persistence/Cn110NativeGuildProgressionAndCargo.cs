#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record GuildItemDeliveryPlan(
    long AccountId,
    uint ItemId,
    uint Count,
    byte Space,
    short FirstSlot,
    short LastSlot,
    uint StackLimit,
    string DeterministicKey,
    string MailSender = "公会奖励");

public sealed record NativeGuildActivityGrantResult(
    bool Applied,
    long GuildId,
    int StoneLevel,
    long OldExp,
    long NewExp,
    int NewFunds,
    int NewCrystal,
    uint NewMileage,
    uint NewWeeklyContrib,
    uint NewTotalContrib,
    uint CoinsToDeliver,
    bool WeeklyRewardUnlocked,
    bool AnyNpcUpgradeFinished = false,
    bool WeeklyRewardDeliveredInTx = false,
    bool WeeklyRewardDeliveredToBag = false,
    bool CoinsDeliveredToBag = false,
    bool CoinsDeliveredToMail = false);

public sealed record NativeGuildPendingApplication(
    long GuildId,
    string GuildName,
    string ApplyMessage,
    uint MemberCount,
    uint GuildExp,
    byte JoinType,
    string LeaderName);

public sealed record NativeAccountCharGuildEntry(
    string CharacterName,
    string GuildName,
    bool IsRepresentative);

public sealed record NativeGuildDetailForJoin(
    long GuildId,
    string GuildName,
    ushort MemberCount,
    string LeaderName,
    uint Exp,
    byte HallRank,
    string PromoteMessage,
    byte JoinType,
    uint Mark,
    uint Tags,
    bool Open);

public sealed record NativeGuildMileageLogEntry(
    long LogId,
    long CharacterId,
    string CharName,
    byte Action,
    int Delta,
    int Balance,
    long At);

public sealed record NativeGuildRecommendEntry(
    long GuildId,
    string GuildName,
    string LeaderName);

public sealed record NativeGuildCargoPushResult(
    bool Success,
    ushort ErrorCode,
    long GuildId,
    byte InvSpace,
    ushort InvSlot,
    uint Count,
    ushort CargoSlot);

public sealed record NativeGuildCargoPopResult(
    bool Success,
    ushort ErrorCode,
    long GuildId,
    ushort CargoSlot,
    byte DestInvSpace,
    ushort DestInvSlot,
    uint Count);

public sealed record NativeGuildCargoMoveResult(
    bool Success,
    ushort ErrorCode,
    long GuildId,
    ushort FromSlot,
    ushort ToSlot);

public sealed record NativeGuildCargoUpgradeResult(
    bool Success,
    ushort ErrorCode,
    long GuildId,
    ushort NewCapacity,
    bool BagOrGoldChanged);

public sealed record NativeGuildSpecEventState(
    bool Eligible,
    IReadOnlyList<(byte StepId, ushort Progress, bool Claimed)> Steps);

public sealed partial class Cn110GuildR28
{
    public const uint ClearCubeFragmentItemId = 3261u;

    /// <summary>
    /// Computes the DNF weekly reset key matching etc/guildreform.etc [reset weekly day of week] (4 = Thursday 06:00).
    /// </summary>
    public string CurrentWeekString(int resetDayOfWeek = 4)
    {
        DateTime localDate = (clock.GetUtcNow().ToOffset(offset) - TimeSpan.FromHours(6)).Date;
        int dow = (int)localDate.DayOfWeek;
        int target = Math.Clamp(resetDayOfWeek, 0, 6);
        int delta = (dow - target + 7) % 7;
        return localDate.AddDays(-delta).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    private static bool TableExists(SqliteConnection db, SqliteTransaction? tx, string tableName)
    {
        using SqliteCommand cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT EXISTS(SELECT 1 FROM sqlite_master WHERE type='table' AND name=$t)";
        cmd.Parameters.AddWithValue("$t", tableName);
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) == 1;
    }

    private static Dictionary<long, uint> ReadSavedFamesForGuild(SqliteConnection db, long guildId)
    {
        var result = new Dictionary<long, uint>();
        if (!TableExists(db, null, "character_fame_maximum"))
        {
            return result;
        }
        try
        {
            using SqliteCommand cmd = db.CreateCommand();
            cmd.CommandText = """
                SELECT m.character_id, COALESCE(fm.maximum, 0)
                FROM cn110_guild_member_r28 m
                JOIN character_fame_maximum fm ON fm.character_id = m.character_id
                WHERE m.guild_id = $g
                """;
            cmd.Parameters.AddWithValue("$g", guildId);
            using SqliteDataReader r = cmd.ExecuteReader();
            while (r.Read())
            {
                long cid = r.GetInt64(0);
                long fame = Math.Max(0, r.GetInt64(1));
                result[cid] = checked((uint)Math.Min(fame, uint.MaxValue));
            }
        }
        catch (SqliteException)
        {
        }
        return result;
    }

    private static bool AccelerateNpcUpgradesInTx(SqliteConnection db, SqliteTransaction tx, long guildId, long nowUnix, int bonusHours)
    {
        if (bonusHours <= 0) return false;
        long reduceSec = checked(bonusHours * 3600L);
        int affected = 0;
        using (SqliteCommand u1 = db.CreateCommand())
        {
            u1.Transaction = tx;
            u1.CommandText = """
                UPDATE cn110_guild_npc_r30
                SET finish = MAX($now, finish - $sec)
                WHERE guild_id=$g AND finish > $now
                """;
            u1.Parameters.AddWithValue("$now", nowUnix);
            u1.Parameters.AddWithValue("$sec", reduceSec);
            u1.Parameters.AddWithValue("$g", guildId);
            affected += u1.ExecuteNonQuery();
        }
        using (SqliteCommand u2 = db.CreateCommand())
        {
            u2.Transaction = tx;
            u2.CommandText = """
                UPDATE cn110_guild_npc_ext_r30
                SET finish = MAX($now, finish - $sec)
                WHERE guild_id=$g AND finish > $now
                """;
            u2.Parameters.AddWithValue("$now", nowUnix);
            u2.Parameters.AddWithValue("$sec", reduceSec);
            u2.Parameters.AddWithValue("$g", guildId);
            affected += u2.ExecuteNonQuery();
        }
        if (affected > 0)
        {
            SettleFinishedUpgrades(db, tx, guildId, nowUnix);
            return true;
        }
        return false;
    }

    private static void InsertMileageLogInTx(
        SqliteConnection db,
        SqliteTransaction tx,
        long guildId,
        long characterId,
        byte action,
        int delta,
        int balance,
        long nowUnix)
    {
        using SqliteCommand cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO cn110_guild_mileage_log_r30(guild_id, character_id, char_name, action, delta, balance, at)
            SELECT $g, $c, COALESCE((SELECT name FROM character WHERE character_id=$c), ''), $act, $d, $bal, $at;
            DELETE FROM cn110_guild_mileage_log_r30
            WHERE guild_id=$g AND log_id NOT IN (
                SELECT log_id FROM cn110_guild_mileage_log_r30 WHERE guild_id=$g ORDER BY log_id DESC LIMIT 100
            );
            """;
        cmd.Parameters.AddWithValue("$g", guildId);
        cmd.Parameters.AddWithValue("$c", characterId);
        cmd.Parameters.AddWithValue("$act", (int)action);
        cmd.Parameters.AddWithValue("$d", delta);
        cmd.Parameters.AddWithValue("$bal", balance);
        cmd.Parameters.AddWithValue("$at", nowUnix);
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Automatically records daily attendance on login (idempotent per day).
    /// Grants daily contribution (+100), guild exp (+1000), guild funds (+10000), crystal (+1),
    /// mileage (+10), personal Guild Coins (+50), and accelerates any active NPC upgrade by bonusHours.
    /// </summary>
    public NativeGuildActivityGrantResult RecordDailyAttendance(
        long characterId,
        int maxFunds = 3_000_000,
        int maxCrystal = 5000,
        int weeklyContribAim = 1100,
        int npcTimeBonusHours = 1,
        int weeklyResetDayOfWeek = 4,
        GuildItemDeliveryPlan? weeklyRewardDelivery = null)
    {
        if (characterId <= 0)
        {
            return new(false, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, false);
        }

        long nowUnix = Math.Max(1, clock.GetUtcNow().ToUnixTimeSeconds());
        string today = CurrentDayString();
        string currentWeek = CurrentWeekString(weeklyResetDayOfWeek);

        using SqliteConnection db = factory.Open();
        EnsureTables(db);
        using SqliteTransaction tx = db.BeginTransaction(deferred: false);

        long? guildId = GetGuildIdInTx(db, tx, characterId);
        if (!guildId.HasValue)
        {
            return new(false, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, false);
        }

        // Check if already signed today
        using (SqliteCommand updSign = db.CreateCommand())
        {
            updSign.Transaction = tx;
            updSign.CommandText = "UPDATE cn110_guild_member_r28 SET sign_day=$day, last_login=$now WHERE character_id=$c AND guild_id=$g AND sign_day<$day";
            updSign.Parameters.AddWithValue("$day", today);
            updSign.Parameters.AddWithValue("$now", nowUnix);
            updSign.Parameters.AddWithValue("$c", characterId);
            updSign.Parameters.AddWithValue("$g", guildId.Value);
            if (updSign.ExecuteNonQuery() != 1)
            {
                // Still touch last_login & settle any finished upgrades
                using SqliteCommand touch = db.CreateCommand();
                touch.Transaction = tx;
                touch.CommandText = "UPDATE cn110_guild_member_r28 SET last_login=$now WHERE character_id=$c";
                touch.Parameters.AddWithValue("$now", nowUnix);
                touch.Parameters.AddWithValue("$c", characterId);
                touch.ExecuteNonQuery();
                SettleFinishedUpgrades(db, tx, guildId.Value, nowUnix);
                tx.Commit();
                return new(false, guildId.Value, 1, 0, 0, 0, 0, 0, 0, 0, 0, false);
            }
        }

        const int contribDelta = 100;
        const int expDelta = 1000;
        const int fundsDelta = 10000;
        const int crystalDelta = 1;
        const int mileageDelta = 10;
        const uint coinsDelta = 50u;

        var result = ApplyGuildGrantInTx(
            db, tx, guildId.Value, characterId,
            contribDelta, expDelta, fundsDelta, crystalDelta, mileageDelta, coinsDelta,
            maxFunds, maxCrystal, int.MaxValue, weeklyContribAim, today, currentWeek, nowUnix,
            actionCode: 1, weeklyRewardDelivery: weeklyRewardDelivery);

        bool upgraded = AccelerateNpcUpgradesInTx(db, tx, guildId.Value, nowUnix, npcTimeBonusHours);
        RecordGuildVisitR300(db, tx, guildId.Value, characterId, today, nowUnix);
        SaveSignReceiptR100(db, tx, characterId, guildId.Value, today, "已签到。", nowUnix);

        tx.Commit();
        return result with { AnyNpcUpgradeFinished = upgraded };
    }

    /// <summary>
    /// Idempotently grants guild contribution, exp, funds, crystal, mileage, and personal Guild Coins
    /// for a dungeon clear, raid clear, or festival minigame completion.
    /// </summary>
    public NativeGuildActivityGrantResult RecordGuildActivity(
        long characterId,
        string receiptKey,
        int contribDelta,
        int expDelta,
        int fundsDelta,
        int crystalDelta,
        int mileageDelta,
        uint coinsDelta,
        int maxFunds = 3_000_000,
        int maxCrystal = 5000,
        int maxWeeklyContrib = 10_000_000,
        int weeklyContribAim = 1100,
        int weeklyResetDayOfWeek = 4,
        byte actionCode = 2,
        GuildItemDeliveryPlan? weeklyRewardDelivery = null,
        GuildItemDeliveryPlan? coinDelivery = null,
        uint coinCap = uint.MaxValue,
        long? expectedGuild = null)
    {
        if (characterId <= 0 || string.IsNullOrWhiteSpace(receiptKey))
        {
            return new(false, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, false);
        }

        long nowUnix = Math.Max(1, clock.GetUtcNow().ToUnixTimeSeconds());
        string today = CurrentDayString();
        string currentWeek = CurrentWeekString(weeklyResetDayOfWeek);

        using SqliteConnection db = factory.Open();
        EnsureTables(db);
        using SqliteTransaction tx = db.BeginTransaction(deferred: false);

        long? guildId = GetGuildIdInTx(db, tx, characterId);
        if (!guildId.HasValue)
        {
            return new(false, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, false);
        }

        if (expectedGuild.HasValue && expectedGuild.Value != guildId.Value)
            return new(false, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, false);
        if (coinDelivery != null && coinsDelta > 0)
        {
            uint owned = CountCharacterInventoryItem(db, tx, characterId, coinDelivery.ItemId);
            coinsDelta = owned < coinCap ? Math.Min(coinsDelta, coinCap - owned) : 0;
        }

        // Idempotent per-(character_id, receipt_key) guard
        using (SqliteCommand receipt = db.CreateCommand())
        {
            receipt.Transaction = tx;
            receipt.CommandText = """
                INSERT OR IGNORE INTO cn110_guild_contrib_receipt_r30
                    (character_id, receipt_key, guild_id, contrib, exp, funds, crystal, coins, created_at)
                VALUES($c, $k, $g, $con, $e, $f, $cry, $coins, $now)
                """;
            receipt.Parameters.AddWithValue("$c", characterId);
            receipt.Parameters.AddWithValue("$k", receiptKey);
            receipt.Parameters.AddWithValue("$g", guildId.Value);
            receipt.Parameters.AddWithValue("$con", Math.Max(0, contribDelta));
            receipt.Parameters.AddWithValue("$e", Math.Max(0, expDelta));
            receipt.Parameters.AddWithValue("$f", Math.Max(0, fundsDelta));
            receipt.Parameters.AddWithValue("$cry", Math.Max(0, crystalDelta));
            receipt.Parameters.AddWithValue("$coins", (long)coinsDelta);
            receipt.Parameters.AddWithValue("$now", nowUnix);
            if (receipt.ExecuteNonQuery() != 1)
            {
                tx.Commit();
                return new(false, guildId.Value, 1, 0, 0, 0, 0, 0, 0, 0, 0, false);
            }
        }

        var result = ApplyGuildGrantInTx(
            db, tx, guildId.Value, characterId,
            contribDelta, expDelta, fundsDelta, crystalDelta, mileageDelta, coinsDelta,
            maxFunds, maxCrystal, maxWeeklyContrib, weeklyContribAim, today, currentWeek, nowUnix,
            actionCode, weeklyRewardDelivery);

        if (coinDelivery != null && result.CoinsToDeliver > 0)
        {
            // Receipt and contribution must not survive failed delivery. GuildId == 0
            // means a failed grant, not a receipt already consumed by an earlier clear.
            var coins = coinDelivery with { Count = result.CoinsToDeliver };
            if (!TryDeliverGuildItemInTx(db, tx, characterId, coins, nowUnix, out bool inBag))
                return new(false, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, false);
            result = result with { CoinsDeliveredToBag = inBag, CoinsDeliveredToMail = !inBag };
        }
        tx.Commit();
        return result;
    }

    private static NativeGuildActivityGrantResult ApplyGuildGrantInTx(
        SqliteConnection db,
        SqliteTransaction tx,
        long guildId,
        long characterId,
        int contribDelta,
        int expDelta,
        int fundsDelta,
        int crystalDelta,
        int mileageDelta,
        uint coinsDelta,
        int maxFunds,
        int maxCrystal,
        int maxWeeklyContrib,
        int weeklyContribAim,
        string today,
        string currentWeek,
        long nowUnix,
        byte actionCode,
        GuildItemDeliveryPlan? weeklyRewardDelivery = null)
    {
        SettleFinishedUpgrades(db, tx, guildId, nowUnix);

        using (SqliteCommand ensureHall = db.CreateCommand())
        {
            ensureHall.Transaction = tx;
            ensureHall.CommandText = """
                INSERT OR IGNORE INTO cn110_guild_hall_r30(guild_id) VALUES($g);
                INSERT OR IGNORE INTO cn110_guild_hall_ext_r30(guild_id) VALUES($g);
                """;
            ensureHall.Parameters.AddWithValue("$g", guildId);
            ensureHall.ExecuteNonQuery();
        }

        int stoneLevel = 1;
        using (SqliteCommand sCmd = db.CreateCommand())
        {
            sCmd.Transaction = tx;
            sCmd.CommandText = "SELECT COALESCE((SELECT level FROM cn110_guild_npc_r30 WHERE guild_id=$g AND npc='stone'), 1)";
            sCmd.Parameters.AddWithValue("$g", guildId);
            stoneLevel = Math.Clamp(Convert.ToInt32(sCmd.ExecuteScalar() ?? 1, CultureInfo.InvariantCulture), 1, 5);
        }

        long oldExp = 0;
        int oldFunds = 0;
        int oldCrystal = 0;
        int oldMileage = 0;
        using (SqliteCommand hCmd = db.CreateCommand())
        {
            hCmd.Transaction = tx;
            hCmd.CommandText = """
                SELECT h.exp, h.funds, h.crystal, COALESCE(he.mileage, 0)
                FROM cn110_guild_hall_r30 h
                LEFT JOIN cn110_guild_hall_ext_r30 he ON he.guild_id = h.guild_id
                WHERE h.guild_id = $g
                """;
            hCmd.Parameters.AddWithValue("$g", guildId);
            using SqliteDataReader r = hCmd.ExecuteReader();
            if (r.Read())
            {
                oldExp = r.GetInt64(0);
                oldFunds = r.GetInt32(1);
                oldCrystal = r.GetInt32(2);
                oldMileage = r.GetInt32(3);
            }
        }

        int safeFundsCap = Math.Max(oldFunds, Math.Clamp(maxFunds, 1_000_000, int.MaxValue));
        int safeCrystalCap = Math.Max(oldCrystal, Math.Clamp(maxCrystal, 1, 100_000));
        long newExp = Math.Min(int.MaxValue, oldExp + Math.Max(0, expDelta));
        int newFunds = Math.Min(safeFundsCap, oldFunds + Math.Max(0, fundsDelta));
        int newCrystal = Math.Min(safeCrystalCap, oldCrystal + Math.Max(0, crystalDelta));
        int newMileage = (int)Math.Min(int.MaxValue, (long)oldMileage + Math.Max(0, mileageDelta));

        using (SqliteCommand updHall = db.CreateCommand())
        {
            updHall.Transaction = tx;
            updHall.CommandText = """
                UPDATE cn110_guild_hall_r30
                SET exp = $exp,
                    funds = $funds,
                    crystal = $crystal
                WHERE guild_id = $g;
                UPDATE cn110_guild_hall_ext_r30
                SET today_exp = CASE WHEN COALESCE(today_exp_day, '')=$day THEN MIN(2147483647, COALESCE(today_exp, 0) + $ed) ELSE $ed END,
                    today_exp_day = $day,
                    mileage = $mileage
                WHERE guild_id = $g;
                """;
            updHall.Parameters.AddWithValue("$exp", newExp);
            updHall.Parameters.AddWithValue("$ed", Math.Max(0, expDelta));
            updHall.Parameters.AddWithValue("$day", today);
            updHall.Parameters.AddWithValue("$funds", newFunds);
            updHall.Parameters.AddWithValue("$crystal", newCrystal);
            updHall.Parameters.AddWithValue("$mileage", newMileage);
            updHall.Parameters.AddWithValue("$g", guildId);
            updHall.ExecuteNonQuery();
        }

        // Read member weekly/total contribution and weekly reward week
        long curWeekly = 0;
        long curTotal = 0;
        string savedWeek = "";
        string rewardWeek = "";
        using (SqliteCommand mCmd = db.CreateCommand())
        {
            mCmd.Transaction = tx;
            mCmd.CommandText = """
                SELECT COALESCE(weekly_contrib, 0), COALESCE(total_contrib, 0),
                       COALESCE(contrib_week, ''), COALESCE(weekly_reward_week, '')
                FROM cn110_guild_member_r28
                WHERE guild_id=$g AND character_id=$c
                """;
            mCmd.Parameters.AddWithValue("$g", guildId);
            mCmd.Parameters.AddWithValue("$c", characterId);
            using SqliteDataReader r = mCmd.ExecuteReader();
            if (r.Read())
            {
                curWeekly = r.GetInt64(0);
                curTotal = r.GetInt64(1);
                savedWeek = r.GetString(2);
                rewardWeek = r.GetString(3);
            }
        }

        long baseWeekly = string.IsNullOrEmpty(savedWeek) || string.Equals(savedWeek, currentWeek, StringComparison.Ordinal)
            ? curWeekly
            : 0L;
        long nextWeekly = Math.Min(Math.Max(baseWeekly, maxWeeklyContrib), baseWeekly + Math.Max(0, contribDelta));
        long nextTotal = Math.Min(uint.MaxValue, curTotal + Math.Max(0, contribDelta));

        bool rewardUnlocked = weeklyContribAim > 0 &&
            nextWeekly >= weeklyContribAim &&
            !string.Equals(rewardWeek, currentWeek, StringComparison.Ordinal);

        bool weeklyDeliveredInTx = false;
        bool weeklyDeliveredToBag = false;
        if (rewardUnlocked && weeklyRewardDelivery != null)
        {
            GuildItemDeliveryPlan scopedPlan = weeklyRewardDelivery with
            {
                DeterministicKey = $"{weeklyRewardDelivery.DeterministicKey}:{currentWeek}"
            };
            if (TryDeliverGuildItemInTx(db, tx, characterId, scopedPlan, nowUnix, out weeklyDeliveredToBag))
            {
                weeklyDeliveredInTx = true;
            }
            else
            {
                // Both bag and mailbox are full: keep weekly_reward_week unclaimed so the box is NOT lost!
                rewardUnlocked = false;
            }
        }

        using (SqliteCommand updMem = db.CreateCommand())
        {
            updMem.Transaction = tx;
            updMem.CommandText = """
                UPDATE cn110_guild_member_r28
                SET weekly_contrib = $wc,
                    total_contrib = $tc,
                    contrib_week = $week,
                    weekly_reward_week = CASE WHEN $unlock=1 THEN $week ELSE COALESCE(weekly_reward_week, '') END,
                    last_login = $now
                WHERE guild_id=$g AND character_id=$c
                """;
            updMem.Parameters.AddWithValue("$wc", nextWeekly);
            updMem.Parameters.AddWithValue("$tc", nextTotal);
            updMem.Parameters.AddWithValue("$week", currentWeek);
            updMem.Parameters.AddWithValue("$unlock", rewardUnlocked ? 1 : 0);
            updMem.Parameters.AddWithValue("$now", nowUnix);
            updMem.Parameters.AddWithValue("$g", guildId);
            updMem.Parameters.AddWithValue("$c", characterId);
            updMem.ExecuteNonQuery();
        }

        if (contribDelta > 0 || mileageDelta > 0)
        {
            InsertMileageLogInTx(db, tx, guildId, characterId, actionCode, Math.Max(contribDelta, mileageDelta), newMileage, nowUnix);
        }

        return new NativeGuildActivityGrantResult(
            Applied: true,
            GuildId: guildId,
            StoneLevel: stoneLevel,
            OldExp: oldExp,
            NewExp: newExp,
            NewFunds: newFunds,
            NewCrystal: newCrystal,
            NewMileage: checked((uint)Math.Max(0, newMileage)),
            NewWeeklyContrib: checked((uint)Math.Min(nextWeekly, uint.MaxValue)),
            NewTotalContrib: checked((uint)Math.Min(nextTotal, uint.MaxValue)),
            CoinsToDeliver: coinsDelta,
            WeeklyRewardUnlocked: rewardUnlocked,
            AnyNpcUpgradeFinished: false,
            WeeklyRewardDeliveredInTx: weeklyDeliveredInTx,
            WeeklyRewardDeliveredToBag: weeklyDeliveredToBag);
    }

    // ==================== FLAG/AURA (C826), JOIN INFO (C365/N308), SEARCH/RECOMMEND/HISTORY ====================

    public NativeGuildOpResult SetGuildFlagAura(long actorCharacterId, uint flagId, uint auraId)
    {
        using SqliteConnection db = factory.Open();
        EnsureTables(db);
        using SqliteTransaction tx = db.BeginTransaction(deferred: false);
        long? guildId = GetGuildIdInTx(db, tx, actorCharacterId);
        if (!guildId.HasValue) return new(false, 0x22);
        if (!HasGuildOfficerPermission(db, tx, guildId.Value, actorCharacterId)) return new(false, 0x24);

        using (SqliteCommand upd = db.CreateCommand())
        {
            upd.Transaction = tx;
            upd.CommandText = "UPDATE cn110_guild_r28 SET flag_id=$f, aura_id=$a WHERE guild_id=$g";
            upd.Parameters.AddWithValue("$f", (long)flagId);
            upd.Parameters.AddWithValue("$a", (long)auraId);
            upd.Parameters.AddWithValue("$g", guildId.Value);
            upd.ExecuteNonQuery();
        }
        tx.Commit();
        return new(true, 0, guildId.Value);
    }

    public NativeGuildPendingApplication? ReadPendingJoinApplication(long characterId)
    {
        if (characterId <= 0) return null;
        using SqliteConnection db = factory.Open();
        EnsureTables(db);
        using SqliteCommand cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT g.guild_id, g.name, COALESCE(rm.message, ''),
                   (SELECT COUNT(*) FROM cn110_guild_member_r28 m WHERE m.guild_id=g.guild_id),
                   COALESCE(h.exp, 0),
                   COALESCE(g.join_type, CASE WHEN g.open=1 THEN 0 ELSE 1 END),
                   lc.name
            FROM cn110_guild_request_r28 r
            JOIN cn110_guild_r28 g ON g.guild_id = r.guild_id
            JOIN character lc ON lc.character_id = g.leader
            LEFT JOIN cn110_guild_hall_r30 h ON h.guild_id = g.guild_id
            LEFT JOIN cn110_guild_request_msg_r30 rm ON rm.guild_id=r.guild_id AND rm.character_id=r.character_id
            WHERE r.character_id=$c AND r.invite=0
            ORDER BY COALESCE(rm.created_at, 0) DESC
            LIMIT 1
            """;
        cmd.Parameters.AddWithValue("$c", characterId);
        using SqliteDataReader reader = cmd.ExecuteReader();
        if (!reader.Read()) return null;
        return new NativeGuildPendingApplication(
            GuildId: reader.GetInt64(0),
            GuildName: reader.GetString(1),
            ApplyMessage: reader.GetString(2),
            MemberCount: checked((uint)Math.Max(0, reader.GetInt64(3))),
            GuildExp: checked((uint)Math.Max(0, reader.GetInt64(4))),
            JoinType: (byte)Math.Clamp(reader.GetInt32(5), 0, 2),
            LeaderName: reader.GetString(6));
    }

    public List<NativeAccountCharGuildEntry> ReadAccountCharacterGuilds(long accountId)
    {
        var list = new List<NativeAccountCharGuildEntry>();
        using SqliteConnection db = factory.Open();
        EnsureTables(db);
        using SqliteCommand cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT c.name, COALESCE(g.name, ''), COALESCE(m.representative, 0)
            FROM character c
            LEFT JOIN cn110_guild_member_r28 m ON m.character_id = c.character_id
            LEFT JOIN cn110_guild_r28 g ON g.guild_id = m.guild_id
            WHERE c.account_id = $a
            ORDER BY c.character_id
            """;
        cmd.Parameters.AddWithValue("$a", accountId);
        using SqliteDataReader r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new NativeAccountCharGuildEntry(r.GetString(0), r.GetString(1), r.GetInt32(2) != 0));
        }
        return list;
    }

    public NativeGuildDetailForJoin? ReadGuildDetailForJoin(long guildId, string? guildName)
    {
        using SqliteConnection db = factory.Open();
        EnsureTables(db);
        using SqliteCommand cmd = db.CreateCommand();
        if (guildId > 0)
        {
            cmd.CommandText = """
                SELECT g.guild_id, g.name,
                       (SELECT COUNT(*) FROM cn110_guild_member_r28 m WHERE m.guild_id=g.guild_id),
                       lc.name, COALESCE(h.exp, 0),
                       COALESCE((SELECT level FROM cn110_guild_npc_r30 n WHERE n.guild_id=g.guild_id AND n.npc='stone'), 1),
                       g.about,
                       COALESCE(g.join_type, CASE WHEN g.open=1 THEN 0 ELSE 1 END),
                       COALESCE(g.mark, 0), COALESCE(g.tags, 0), g.open
                FROM cn110_guild_r28 g
                JOIN character lc ON lc.character_id = g.leader
                LEFT JOIN cn110_guild_hall_r30 h ON h.guild_id = g.guild_id
                WHERE g.guild_id=$g
                LIMIT 1
                """;
            cmd.Parameters.AddWithValue("$g", guildId);
        }
        else if (!string.IsNullOrWhiteSpace(guildName))
        {
            cmd.CommandText = """
                SELECT g.guild_id, g.name,
                       (SELECT COUNT(*) FROM cn110_guild_member_r28 m WHERE m.guild_id=g.guild_id),
                       lc.name, COALESCE(h.exp, 0),
                       COALESCE((SELECT level FROM cn110_guild_npc_r30 n WHERE n.guild_id=g.guild_id AND n.npc='stone'), 1),
                       g.about,
                       COALESCE(g.join_type, CASE WHEN g.open=1 THEN 0 ELSE 1 END),
                       COALESCE(g.mark, 0), COALESCE(g.tags, 0), g.open
                FROM cn110_guild_r28 g
                JOIN character lc ON lc.character_id = g.leader
                LEFT JOIN cn110_guild_hall_r30 h ON h.guild_id = g.guild_id
                WHERE g.name=$n COLLATE NOCASE
                LIMIT 1
                """;
            cmd.Parameters.AddWithValue("$n", guildName.Trim());
        }
        else
        {
            return null;
        }

        using SqliteDataReader r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        return new NativeGuildDetailForJoin(
            GuildId: r.GetInt64(0),
            GuildName: r.GetString(1),
            MemberCount: checked((ushort)Math.Clamp(r.GetInt32(2), 0, ushort.MaxValue)),
            LeaderName: r.GetString(3),
            Exp: checked((uint)Math.Max(0, r.GetInt64(4))),
            HallRank: (byte)Math.Clamp(r.GetInt32(5), 1, 5),
            PromoteMessage: r.GetString(6),
            JoinType: (byte)Math.Clamp(r.GetInt32(7), 0, 2),
            Mark: unchecked((uint)r.GetInt64(8)),
            Tags: unchecked((uint)r.GetInt64(9)),
            Open: r.GetInt32(10) != 0);
    }

    public List<NativeGuildMileageLogEntry> ReadGuildMileageHistory(long guildId, int limit = 50)
    {
        var list = new List<NativeGuildMileageLogEntry>();
        using SqliteConnection db = factory.Open();
        EnsureTables(db);
        using SqliteCommand cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT log_id, character_id, char_name, action, delta, balance, at
            FROM cn110_guild_mileage_log_r30
            WHERE guild_id=$g
            ORDER BY log_id DESC
            LIMIT $lim
            """;
        cmd.Parameters.AddWithValue("$g", guildId);
        cmd.Parameters.AddWithValue("$lim", Math.Clamp(limit, 1, 100));
        using SqliteDataReader r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new NativeGuildMileageLogEntry(
                LogId: r.GetInt64(0),
                CharacterId: r.GetInt64(1),
                CharName: r.GetString(2),
                Action: (byte)Math.Clamp(r.GetInt32(3), 0, 255),
                Delta: r.GetInt32(4),
                Balance: r.GetInt32(5),
                At: r.GetInt64(6)));
        }
        return list;
    }

    public List<NativeGuildRecommendEntry> ReadRecommendedGuilds(int limit = 10)
    {
        var list = new List<NativeGuildRecommendEntry>();
        using SqliteConnection db = factory.Open();
        EnsureTables(db);
        using SqliteCommand cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT g.guild_id, g.name, lc.name
            FROM cn110_guild_r28 g
            JOIN character lc ON lc.character_id = g.leader
            LEFT JOIN cn110_guild_hall_r30 h ON h.guild_id = g.guild_id
            WHERE COALESCE(g.join_type, CASE WHEN g.open=1 THEN 0 ELSE 1 END) <> 2
            ORDER BY COALESCE(h.exp, 0) DESC, g.guild_id
            LIMIT $lim
            """;
        cmd.Parameters.AddWithValue("$lim", Math.Clamp(limit, 1, 20));
        using SqliteDataReader r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new NativeGuildRecommendEntry(r.GetInt64(0), r.GetString(1), r.GetString(2)));
        }
        return list;
    }

    public NativeGuildSpecEventState ReadGuildSpecEventState(long characterId)
    {
        using SqliteConnection db = factory.Open();
        EnsureTables(db);
        long? guildId = GetGuildIdForCharacter(characterId);
        if (!guildId.HasValue)
        {
            return new NativeGuildSpecEventState(false, Array.Empty<(byte, ushort, bool)>());
        }

        uint totalContrib = 0;
        using (SqliteCommand cmd = db.CreateCommand())
        {
            cmd.CommandText = "SELECT COALESCE(total_contrib, 0) FROM cn110_guild_member_r28 WHERE guild_id=$g AND character_id=$c";
            cmd.Parameters.AddWithValue("$g", guildId.Value);
            cmd.Parameters.AddWithValue("$c", characterId);
            totalContrib = checked((uint)Math.Max(0, Convert.ToInt64(cmd.ExecuteScalar() ?? 0, CultureInfo.InvariantCulture)));
        }

        var claimed = new HashSet<int>();
        using (SqliteCommand cmd = db.CreateCommand())
        {
            cmd.CommandText = "SELECT step_id FROM cn110_guild_spec_event_r30 WHERE guild_id=$g AND character_id=$c AND claimed=1";
            cmd.Parameters.AddWithValue("$g", guildId.Value);
            cmd.Parameters.AddWithValue("$c", characterId);
            using SqliteDataReader r = cmd.ExecuteReader();
            while (r.Read()) claimed.Add(r.GetInt32(0));
        }

        // Steps 1..3: Join guild (1), Reach 100 contrib (2), Reach 500 contrib (3)
        var steps = new List<(byte StepId, ushort Progress, bool Claimed)>
        {
            (1, 1, claimed.Contains(1)),
            (2, (ushort)Math.Min(100u, totalContrib), claimed.Contains(2)),
            (3, (ushort)Math.Min(500u, totalContrib), claimed.Contains(3))
        };
        return new NativeGuildSpecEventState(true, steps);
    }

    public NativeGuildOpResult ClaimGuildSpecEventReward(long characterId, byte stepId, out uint coinsReward, GuildItemDeliveryPlan? itemDelivery = null)
    {
        coinsReward = 0;
        if (stepId is < 1 or > 3) return new(false, 7);
        if (itemDelivery == null) return new(false, 0x43);
        long nowUnix = Math.Max(1, clock.GetUtcNow().ToUnixTimeSeconds());
        using SqliteConnection db = factory.Open();
        EnsureTables(db);
        using SqliteTransaction tx = db.BeginTransaction(deferred: false);
        long? guildId = GetGuildIdInTx(db, tx, characterId);
        if (!guildId.HasValue) return new(false, 0x12);

        uint totalContrib = 0;
        using (SqliteCommand cmd = db.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT COALESCE(total_contrib, 0) FROM cn110_guild_member_r28 WHERE guild_id=$g AND character_id=$c";
            cmd.Parameters.AddWithValue("$g", guildId.Value);
            cmd.Parameters.AddWithValue("$c", characterId);
            totalContrib = checked((uint)Math.Max(0, Convert.ToInt64(cmd.ExecuteScalar() ?? 0, CultureInfo.InvariantCulture)));
        }

        uint reqContrib = stepId switch { 1 => 0u, 2 => 100u, _ => 500u };
        if (totalContrib < reqContrib) return new(false, 0x13, guildId.Value);

        using (SqliteCommand ins = db.CreateCommand())
        {
            ins.Transaction = tx;
            ins.CommandText = """
                INSERT OR IGNORE INTO cn110_guild_spec_event_r30(guild_id, character_id, step_id, claimed, claimed_at)
                VALUES($g, $c, $s, 1, $now)
                """;
            ins.Parameters.AddWithValue("$g", guildId.Value);
            ins.Parameters.AddWithValue("$c", characterId);
            ins.Parameters.AddWithValue("$s", (int)stepId);
            ins.Parameters.AddWithValue("$now", nowUnix);
            if (ins.ExecuteNonQuery() != 1) return new(false, 0x12, guildId.Value);
        }

        coinsReward = stepId switch { 1 => 100u, 2 => 200u, _ => 300u };
        bool bagChanged = false;
        if (itemDelivery != null && coinsReward > 0)
        {
            GuildItemDeliveryPlan effectivePlan = itemDelivery with
            {
                Count = coinsReward,
                DeterministicKey = $"guild-spec:{guildId.Value}:{characterId}:{stepId}"
            };
            if (!TryDeliverGuildItemInTx(db, tx, characterId, effectivePlan, nowUnix, out bagChanged))
            {
                return new(false, 0x43, guildId.Value);
            }
        }
        tx.Commit();
        return new(true, 0, guildId.Value, 0L, "", bagChanged);
    }

    public void AppendGuildChatLog(long guildId, string author, string body)
    {
        if (guildId <= 0 || string.IsNullOrWhiteSpace(body)) return;
        try
        {
            using SqliteConnection db = factory.Open();
            EnsureTables(db);
            using SqliteCommand cmd = db.CreateCommand();
            cmd.CommandText = """
                INSERT INTO cn110_guild_chat_r28(guild_id, author, body) VALUES($g, $a, $b);
                DELETE FROM cn110_guild_chat_r28
                WHERE guild_id=$g AND message_id NOT IN (
                    SELECT message_id FROM cn110_guild_chat_r28 WHERE guild_id=$g ORDER BY message_id DESC LIMIT 20
                );
                """;
            cmd.Parameters.AddWithValue("$g", guildId);
            cmd.Parameters.AddWithValue("$a", author ?? string.Empty);
            cmd.Parameters.AddWithValue("$b", body);
            cmd.ExecuteNonQuery();
        }
        catch (SqliteException)
        {
        }
    }

    // ==================== ACTIVE HALL FACILITY GAMEPLAY EFFECTS ====================

    /// <summary>
    /// Returns active Guild Hall enhancement/amplification probability bonus percent:
    /// - mode 0 (Reinforcement): Reinforcer NPC (400001062, benefits 3001..3010), +1%..+5% up to +11 (currentReinforcement &lt; 11)
    /// - mode 1 (Amplification): Engineer NPC (400001067, benefits 8001..8008), +2%..+5% up to +8 (currentReinforcement &lt; 8)
    /// </summary>
    public int ActiveEnhanceBonusPercent(long characterId, byte mode, byte currentReinforcement)
    {
        if (characterId <= 0) return 0;
        if (mode == 0 && currentReinforcement >= 11) return 0;
        if (mode == 1 && currentReinforcement >= 8) return 0;
        if (mode > 1) return 0;

        long nowUnix = clock.GetUtcNow().ToUnixTimeSeconds();
        try
        {
            using SqliteConnection db = factory.Open();
            if (!TableExists(db, null, "cn110_guild_benefit_r30")) return 0;
            int minId = mode == 0 ? 3001 : 8001;
            int maxId = mode == 0 ? 3010 : 8008;

            using SqliteCommand cmd = db.CreateCommand();
            cmd.CommandText = """
                SELECT b.benefit_id
                FROM cn110_guild_member_r28 m
                JOIN cn110_guild_benefit_r30 b ON b.guild_id = m.guild_id
                WHERE m.character_id = $c
                  AND (b.character_id = 0 OR b.character_id = $c)
                  AND b.benefit_id BETWEEN $min AND $max
                  AND (b.expire_at = 0 OR b.expire_at > $now)
                """;
            cmd.Parameters.AddWithValue("$c", characterId);
            cmd.Parameters.AddWithValue("$min", minId);
            cmd.Parameters.AddWithValue("$max", maxId);
            cmd.Parameters.AddWithValue("$now", nowUnix);

            int best = 0;
            using SqliteDataReader r = cmd.ExecuteReader();
            while (r.Read())
            {
                int bid = r.GetInt32(0);
                int lv = ((bid - minId) / 2) + 1; // 1..5 for reinforce, 1..4 for amplify
                int pct = mode == 0 ? lv : lv + 1; // reinforce: +1..+5%, amplify: +2..+5%
                if (pct > best) best = pct;
            }
            return best;
        }
        catch (SqliteException)
        {
            return 0;
        }
    }

    /// <summary>
    /// Returns active Forging Furnace (NPC 400001063, benefits 4001..4010) bonus percent (+1%..+5% up to forging +6).
    /// </summary>
    public int ActiveForgingBonusPercent(long characterId, byte currentForging)
    {
        if (characterId <= 0 || currentForging >= 6) return 0;
        long nowUnix = clock.GetUtcNow().ToUnixTimeSeconds();
        try
        {
            using SqliteConnection db = factory.Open();
            if (!TableExists(db, null, "cn110_guild_benefit_r30")) return 0;
            using SqliteCommand cmd = db.CreateCommand();
            cmd.CommandText = """
                SELECT b.benefit_id
                FROM cn110_guild_member_r28 m
                JOIN cn110_guild_benefit_r30 b ON b.guild_id = m.guild_id
                WHERE m.character_id = $c
                  AND (b.character_id = 0 OR b.character_id = $c)
                  AND b.benefit_id BETWEEN 4001 AND 4010
                  AND (b.expire_at = 0 OR b.expire_at > $now)
                """;
            cmd.Parameters.AddWithValue("$c", characterId);
            cmd.Parameters.AddWithValue("$now", nowUnix);

            int best = 0;
            using SqliteDataReader r = cmd.ExecuteReader();
            while (r.Read())
            {
                int bid = r.GetInt32(0);
                int pct = ((bid - 4001) / 2) + 1; // +1%..+5%
                if (pct > best) best = pct;
            }
            return best;
        }
        catch (SqliteException)
        {
            return 0;
        }
    }

    /// <summary>
    /// Returns active Guild Witch (NPC 400001066, benefits 6001..6008) emblem compound/upgrade bonus percent (+1%..+4%).
    /// </summary>
    public int ActiveEmblemCompoundBonusPercent(long characterId)
    {
        if (characterId <= 0) return 0;
        long nowUnix = clock.GetUtcNow().ToUnixTimeSeconds();
        try
        {
            using SqliteConnection db = factory.Open();
            if (!TableExists(db, null, "cn110_guild_benefit_r30")) return 0;
            using SqliteCommand cmd = db.CreateCommand();
            cmd.CommandText = """
                SELECT b.benefit_id
                FROM cn110_guild_member_r28 m
                JOIN cn110_guild_benefit_r30 b ON b.guild_id = m.guild_id
                WHERE m.character_id = $c
                  AND (b.character_id = 0 OR b.character_id = $c)
                  AND b.benefit_id BETWEEN 6001 AND 6008
                  AND (b.expire_at = 0 OR b.expire_at > $now)
                """;
            cmd.Parameters.AddWithValue("$c", characterId);
            cmd.Parameters.AddWithValue("$now", nowUnix);

            int best = 0;
            using SqliteDataReader r = cmd.ExecuteReader();
            while (r.Read())
            {
                int bid = r.GetInt32(0);
                int pct = ((bid - 6001) / 2) + 1; // +1%..+4%
                if (pct > best) best = pct;
            }
            return best;
        }
        catch (SqliteException)
        {
            return 0;
        }
    }

    /// <summary>
    /// Returns total guild dungeon clear EXP bonus percent:
    /// Guardian Spirit passive (+10%) + active Guild EXP Buff from C753 kind=1 (+10%).
    /// </summary>
    public int ActiveDungeonExpBonusPercent(long characterId)
    {
        if (characterId <= 0) return 0;
        long nowUnix = clock.GetUtcNow().ToUnixTimeSeconds();
        try
        {
            using SqliteConnection db = factory.Open();
            if (!TableExists(db, null, "cn110_guild_member_r28")) return 0;
            if (!TableExists(db, null, "cn110_guild_buff_r30")) EnsureTables(db);
            using SqliteCommand cmd = db.CreateCommand();
            cmd.CommandText = """
                SELECT m.guild_id, COALESCE(b.exp_until, 0)
                FROM cn110_guild_member_r28 m
                LEFT JOIN cn110_guild_buff_r30 b ON b.guild_id = m.guild_id
                WHERE m.character_id = $c
                """;
            cmd.Parameters.AddWithValue("$c", characterId);
            using SqliteDataReader r = cmd.ExecuteReader();
            if (!r.Read()) return 0;
            long expUntil = r.GetInt64(1);
            int total = 10; // Guardian Spirit (400001061) passive Lv1..5: +10% dungeon clear EXP
            if (expUntil > nowUnix)
            {
                total += 10; // Guild EXP Buff (C753 kind=1, items 3/6/9): +10%
            }
            return total;
        }
        catch (SqliteException)
        {
            return 0;
        }
    }

    // ==================== NATIVE GUILD WAREHOUSE (C247 / C248 / C249 / C265) ====================

    private static bool HasCargoWithdrawPermission(SqliteConnection db, SqliteTransaction tx, long guildId, long characterId)
    {
        if (HasGuildOfficerPermission(db, tx, guildId, characterId)) return true;
        // Check custom rank mask bit if leader granted warehouse withdrawal to lower rank
        using SqliteCommand cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT COALESCE(rk.mask, 0)
            FROM cn110_guild_member_r28 m
            LEFT JOIN cn110_guild_rank_r300 rk ON rk.guild_id=m.guild_id AND rk.rank=COALESCE(m.rank, 5)
            WHERE m.guild_id=$g AND m.character_id=$c
            """;
        cmd.Parameters.AddWithValue("$g", guildId);
        cmd.Parameters.AddWithValue("$c", characterId);
        long mask = Convert.ToInt64(cmd.ExecuteScalar() ?? 0, CultureInfo.InvariantCulture);
        // Bit 3 (0x08) / Bit 9 (0x200) are warehouse permission bits in CN115 default rank masks
        return (mask & 0x208L) != 0;
    }

    private static void AddGuildCargoLogInTx(SqliteConnection db, SqliteTransaction tx, long guildId, long characterId, int action, uint itemId, uint count, long nowUnix)
    {
        using SqliteCommand cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO cn110_guild_storage_log_r152(guild_id, at, action, character_id, name, item_id, count)
            SELECT $g, $at, $act, $c, COALESCE(name, ''), $item, $cnt
            FROM character WHERE character_id=$c
            """;
        cmd.Parameters.AddWithValue("$g", guildId);
        cmd.Parameters.AddWithValue("$at", nowUnix);
        cmd.Parameters.AddWithValue("$act", action);
        cmd.Parameters.AddWithValue("$c", characterId);
        cmd.Parameters.AddWithValue("$item", (long)itemId);
        cmd.Parameters.AddWithValue("$cnt", (long)Math.Max(1u, count));
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Native C247 (GUILD_CARGO_PUSH_ITEM): pushes a full or partial item from character inventory into guild cargo.
    /// Supports both empty cargo slot placement and merging into an existing identical stackable item.
    /// </summary>
    public NativeGuildCargoPushResult PushGuildCargoItem(
        long characterId,
        byte invSpace,
        ushort invSlot,
        uint expectedItemId,
        uint count,
        ushort cargoSlot,
        Func<uint, uint>? stackLimitResolver = null,
        Func<uint, byte[], bool>? canDepositCheck = null)
    {
        if (characterId <= 0 || count == 0)
        {
            return new(false, 0x24, 0, invSpace, invSlot, 0, cargoSlot);
        }

        long nowUnix = Math.Max(1, clock.GetUtcNow().ToUnixTimeSeconds());
        using SqliteConnection db = factory.Open();
        EnsureTables(db);
        using SqliteTransaction tx = db.BeginTransaction(deferred: false);

        long? guildId = GetGuildIdInTx(db, tx, characterId);
        if (!guildId.HasValue)
        {
            return new(false, 0x24, 0, invSpace, invSlot, 0, cargoSlot);
        }

        ushort cap = 56;
        using (SqliteCommand capCmd = db.CreateCommand())
        {
            capCmd.Transaction = tx;
            capCmd.CommandText = "SELECT COALESCE(cargo_slots, 56) FROM cn110_guild_r28 WHERE guild_id=$g";
            capCmd.Parameters.AddWithValue("$g", guildId.Value);
            cap = checked((ushort)Math.Clamp(Convert.ToInt32(capCmd.ExecuteScalar() ?? 56, CultureInfo.InvariantCulture), 8, 128));
        }
        if (cargoSlot >= cap)
        {
            return new(false, 0xc6, guildId.Value, invSpace, invSlot, 0, cargoSlot);
        }
        if (invSpace != 0 || invSlot < 9)
        {
            return new(false, 0xc9, guildId.Value, invSpace, invSlot, 0, cargoSlot);
        }

        // Load source inventory item
        long srcInstance;
        uint srcItemId;
        byte[] srcState;
        byte[] srcSockets;
        byte[] srcAux;
        byte[] srcFusion;
        uint srcSuffix;
        using (SqliteCommand srcCmd = db.CreateCommand())
        {
            srcCmd.Transaction = tx;
            srcCmd.CommandText = """
                SELECT instance_id, item_id, state, sockets, auxiliary, fusion, avatar_suffix
                FROM character_item
                WHERE character_id=$c AND space=$sp AND slot=$sl
                """;
            srcCmd.Parameters.AddWithValue("$c", characterId);
            srcCmd.Parameters.AddWithValue("$sp", (int)invSpace);
            srcCmd.Parameters.AddWithValue("$sl", (int)invSlot);
            using SqliteDataReader r = srcCmd.ExecuteReader();
            if (!r.Read())
            {
                return new(false, 0xc4, guildId.Value, invSpace, invSlot, 0, cargoSlot);
            }
            srcInstance = r.GetInt64(0);
            srcItemId = checked((uint)r.GetInt64(1));
            srcState = (byte[])r[2];
            srcSockets = (byte[])r[3];
            srcAux = (byte[])r[4];
            srcFusion = (byte[])r[5];
            srcSuffix = checked((uint)r.GetInt64(6));
        }

        if (srcState.Length != 212 || (expectedItemId != 0 && srcItemId != expectedItemId))
        {
            return new(false, 0xc4, guildId.Value, invSpace, invSlot, 0, cargoSlot);
        }
        // Reject blue-locked or sealed/non-depositable items
        if (srcState[96] != 0 || (canDepositCheck != null && !canDepositCheck(srcItemId, srcState)))
        {
            return new(false, 0xc9, guildId.Value, invSpace, invSlot, 0, cargoSlot);
        }

        uint stackLimit = stackLimitResolver?.Invoke(srcItemId) ?? 0u;
        bool isStackable = stackLimit == 0u
            ? (srcSockets.Length == 0 && srcAux.Length == 0 && srcFusion.Length == 0 && srcSuffix == 0 && BinaryPrimitives.ReadUInt32LittleEndian(srcState.AsSpan(6, 4)) > 1)
            : stackLimit > 1u;
        uint ownedCount = isStackable ? Math.Max(1u, BinaryPrimitives.ReadUInt32LittleEndian(srcState.AsSpan(6, 4))) : 1u;
        uint moveCount = isStackable ? Math.Min(count, ownedCount) : 1u;
        if (moveCount == 0 || moveCount > ownedCount)
        {
            return new(false, 0xc5, guildId.Value, invSpace, invSlot, 0, cargoSlot);
        }

        // Check destination cargo slot
        long dstInstance = 0;
        uint dstItemId = 0;
        byte[]? dstState = null;
        using (SqliteCommand dstCmd = db.CreateCommand())
        {
            dstCmd.Transaction = tx;
            dstCmd.CommandText = "SELECT instance_id, item_id, state FROM cn110_guild_storage_item_r152 WHERE guild_id=$g AND slot=$sl";
            dstCmd.Parameters.AddWithValue("$g", guildId.Value);
            dstCmd.Parameters.AddWithValue("$sl", (int)cargoSlot);
            using SqliteDataReader r = dstCmd.ExecuteReader();
            if (r.Read())
            {
                dstInstance = r.GetInt64(0);
                dstItemId = checked((uint)r.GetInt64(1));
                dstState = (byte[])r[2];
            }
        }

        if (dstState != null)
        {
            if (!isStackable || dstItemId != srcItemId || dstState.Length != 212)
            {
                return new(false, 0xc6, guildId.Value, invSpace, invSlot, 0, cargoSlot);
            }
            uint existingDstCount = BinaryPrimitives.ReadUInt32LittleEndian(dstState.AsSpan(6, 4));
            uint maxStack = stackLimit > 0 ? stackLimit : 1_000_000u;
            if ((ulong)existingDstCount + moveCount > maxStack)
            {
                return new(false, 0xc6, guildId.Value, invSpace, invSlot, 0, cargoSlot);
            }

            byte[] mergedState = (byte[])dstState.Clone();
            BinaryPrimitives.WriteInt16LittleEndian(mergedState.AsSpan(0, 2), (short)cargoSlot);
            BinaryPrimitives.WriteUInt32LittleEndian(mergedState.AsSpan(6, 4), existingDstCount + moveCount);

            using SqliteCommand updDst = db.CreateCommand();
            updDst.Transaction = tx;
            updDst.CommandText = "UPDATE cn110_guild_storage_item_r152 SET state=$st WHERE guild_id=$g AND slot=$sl AND instance_id=$id";
            updDst.Parameters.AddWithValue("$st", mergedState);
            updDst.Parameters.AddWithValue("$g", guildId.Value);
            updDst.Parameters.AddWithValue("$sl", (int)cargoSlot);
            updDst.Parameters.AddWithValue("$id", dstInstance);
            if (updDst.ExecuteNonQuery() != 1) return new(false, 0xcd, guildId.Value, invSpace, invSlot, 0, cargoSlot);
        }
        else
        {
            byte[] cargoState = (byte[])srcState.Clone();
            BinaryPrimitives.WriteInt16LittleEndian(cargoState.AsSpan(0, 2), (short)cargoSlot);
            if (isStackable)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(cargoState.AsSpan(6, 4), moveCount);
            }

            // Generate a unique instance_id when splitting a stack so PRIMARY KEY never collides
            long targetInst = moveCount == ownedCount ? srcInstance : NextGuildStorageInstanceIdInTx(db, tx);

            using SqliteCommand ins = db.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = """
                INSERT INTO cn110_guild_storage_item_r152
                    (instance_id, guild_id, item_id, slot, state, sockets, auxiliary, fusion, avatar_suffix)
                VALUES($id, $g, $item, $sl, $st, $so, $au, $fu, $su)
                """;
            ins.Parameters.AddWithValue("$id", targetInst);
            ins.Parameters.AddWithValue("$g", guildId.Value);
            ins.Parameters.AddWithValue("$item", (long)srcItemId);
            ins.Parameters.AddWithValue("$sl", (int)cargoSlot);
            ins.Parameters.AddWithValue("$st", cargoState);
            ins.Parameters.AddWithValue("$so", srcSockets);
            ins.Parameters.AddWithValue("$au", srcAux);
            ins.Parameters.AddWithValue("$fu", srcFusion);
            ins.Parameters.AddWithValue("$su", (long)srcSuffix);
            ins.ExecuteNonQuery();
        }

        // Deduct or remove from character_item
        if (moveCount >= ownedCount)
        {
            using SqliteCommand del = db.CreateCommand();
            del.Transaction = tx;
            del.CommandText = "DELETE FROM character_item WHERE character_id=$c AND instance_id=$id AND space=$sp AND slot=$sl";
            del.Parameters.AddWithValue("$c", characterId);
            del.Parameters.AddWithValue("$id", srcInstance);
            del.Parameters.AddWithValue("$sp", (int)invSpace);
            del.Parameters.AddWithValue("$sl", (int)invSlot);
            if (del.ExecuteNonQuery() != 1) throw new System.Data.DBConcurrencyException("Guild cargo push source changed");
        }
        else
        {
            byte[] remainState = (byte[])srcState.Clone();
            BinaryPrimitives.WriteUInt32LittleEndian(remainState.AsSpan(6, 4), ownedCount - moveCount);
            using SqliteCommand upd = db.CreateCommand();
            upd.Transaction = tx;
            upd.CommandText = "UPDATE character_item SET state=$st WHERE character_id=$c AND instance_id=$id AND space=$sp AND slot=$sl";
            upd.Parameters.AddWithValue("$st", remainState);
            upd.Parameters.AddWithValue("$c", characterId);
            upd.Parameters.AddWithValue("$id", srcInstance);
            upd.Parameters.AddWithValue("$sp", (int)invSpace);
            upd.Parameters.AddWithValue("$sl", (int)invSlot);
            if (upd.ExecuteNonQuery() != 1) throw new System.Data.DBConcurrencyException("Guild cargo push source changed");
        }

        AddGuildCargoLogInTx(db, tx, guildId.Value, characterId, 1, srcItemId, moveCount, nowUnix);
        tx.Commit();
        return new(true, 0, guildId.Value, invSpace, invSlot, moveCount, cargoSlot);
    }

    /// <summary>
    /// Native C248 (GUILD_CARGO_POP_ITEM): withdraws an item from guild cargo into character inventory.
    /// </summary>
    public NativeGuildCargoPopResult PopGuildCargoItem(
        long characterId,
        ushort cargoSlot,
        uint expectedItemId,
        uint count,
        byte destInvSpace,
        Func<uint, (short First, short Last, uint StackLimit)>? bagPlacementResolver = null)
    {
        if (characterId <= 0 || count == 0)
        {
            return new(false, 0x24, 0, cargoSlot, destInvSpace, 0, 0);
        }

        long nowUnix = Math.Max(1, clock.GetUtcNow().ToUnixTimeSeconds());
        using SqliteConnection db = factory.Open();
        EnsureTables(db);
        using SqliteTransaction tx = db.BeginTransaction(deferred: false);

        long? guildId = GetGuildIdInTx(db, tx, characterId);
        if (!guildId.HasValue)
        {
            return new(false, 0x24, 0, cargoSlot, destInvSpace, 0, 0);
        }
        if (!HasCargoWithdrawPermission(db, tx, guildId.Value, characterId))
        {
            return new(false, 0xcb, guildId.Value, cargoSlot, destInvSpace, 0, 0);
        }

        long cargoInst;
        uint cargoItemId;
        byte[] cargoState;
        byte[] cargoSockets;
        byte[] cargoAux;
        byte[] cargoFusion;
        uint cargoSuffix;
        using (SqliteCommand srcCmd = db.CreateCommand())
        {
            srcCmd.Transaction = tx;
            srcCmd.CommandText = """
                SELECT instance_id, item_id, state, sockets, auxiliary, fusion, avatar_suffix
                FROM cn110_guild_storage_item_r152
                WHERE guild_id=$g AND slot=$sl
                """;
            srcCmd.Parameters.AddWithValue("$g", guildId.Value);
            srcCmd.Parameters.AddWithValue("$sl", (int)cargoSlot);
            using SqliteDataReader r = srcCmd.ExecuteReader();
            if (!r.Read())
            {
                return new(false, 0xc4, guildId.Value, cargoSlot, destInvSpace, 0, 0);
            }
            cargoInst = r.GetInt64(0);
            cargoItemId = checked((uint)r.GetInt64(1));
            cargoState = (byte[])r[2];
            cargoSockets = (byte[])r[3];
            cargoAux = (byte[])r[4];
            cargoFusion = (byte[])r[5];
            cargoSuffix = checked((uint)r.GetInt64(6));
        }

        if (cargoState.Length != 212 || (expectedItemId != 0 && cargoItemId != expectedItemId))
        {
            return new(false, 0xc4, guildId.Value, cargoSlot, destInvSpace, 0, 0);
        }

        var placement = bagPlacementResolver?.Invoke(cargoItemId) ?? ((short)9, (short)264, 0u);
        short firstSlot = placement.First;
        short lastSlot = placement.Last;
        uint stackLimit = placement.StackLimit;
        bool isStackable = stackLimit == 0u
            ? (cargoSockets.Length == 0 && cargoAux.Length == 0 && cargoFusion.Length == 0 && cargoSuffix == 0 && BinaryPrimitives.ReadUInt32LittleEndian(cargoState.AsSpan(6, 4)) > 1)
            : stackLimit > 1u;
        uint ownedCount = isStackable ? Math.Max(1u, BinaryPrimitives.ReadUInt32LittleEndian(cargoState.AsSpan(6, 4))) : 1u;
        uint takeCount = isStackable ? Math.Min(count, ownedCount) : 1u;
        if (takeCount == 0 || takeCount > ownedCount)
        {
            return new(false, 0xc5, guildId.Value, cargoSlot, destInvSpace, 0, 0);
        }

        // Try merging into an existing stack in destInvSpace first
        short chosenSlot = -1;
        long mergeTargetInstance = 0;
        byte[]? mergeTargetState = null;
        var occupiedSlots = new HashSet<int>();
        using (SqliteCommand bagCmd = db.CreateCommand())
        {
            bagCmd.Transaction = tx;
            bagCmd.CommandText = "SELECT instance_id, item_id, slot, state FROM character_item WHERE character_id=$c AND space=$sp ORDER BY slot";
            bagCmd.Parameters.AddWithValue("$c", characterId);
            bagCmd.Parameters.AddWithValue("$sp", (int)destInvSpace);
            using SqliteDataReader r = bagCmd.ExecuteReader();
            while (r.Read())
            {
                int sl = r.GetInt32(2);
                occupiedSlots.Add(sl);
                if (isStackable && mergeTargetState == null && sl >= firstSlot && sl <= lastSlot && (uint)r.GetInt64(1) == cargoItemId)
                {
                    byte[] st = (byte[])r[3];
                    if (st.Length == 212)
                    {
                        uint existingCnt = BinaryPrimitives.ReadUInt32LittleEndian(st.AsSpan(6, 4));
                        uint capStack = stackLimit > 0 ? stackLimit : 1_000_000u;
                        if ((ulong)existingCnt + takeCount <= capStack)
                        {
                            mergeTargetInstance = r.GetInt64(0);
                            mergeTargetState = st;
                            chosenSlot = checked((short)sl);
                        }
                    }
                }
            }
        }

        if (mergeTargetState != null)
        {
            byte[] nextBag = (byte[])mergeTargetState.Clone();
            uint existingCnt = BinaryPrimitives.ReadUInt32LittleEndian(nextBag.AsSpan(6, 4));
            BinaryPrimitives.WriteUInt32LittleEndian(nextBag.AsSpan(6, 4), existingCnt + takeCount);
            using SqliteCommand upd = db.CreateCommand();
            upd.Transaction = tx;
            upd.CommandText = "UPDATE character_item SET state=$st WHERE character_id=$c AND instance_id=$id";
            upd.Parameters.AddWithValue("$st", nextBag);
            upd.Parameters.AddWithValue("$c", characterId);
            upd.Parameters.AddWithValue("$id", mergeTargetInstance);
            upd.ExecuteNonQuery();
        }
        else
        {
            for (int sl = firstSlot; sl <= lastSlot; sl++)
            {
                if (!occupiedSlots.Contains(sl))
                {
                    chosenSlot = checked((short)sl);
                    break;
                }
            }
            if (chosenSlot < 0)
            {
                return new(false, 0xcc, guildId.Value, cargoSlot, destInvSpace, 0, 0);
            }

            byte[] bagState = (byte[])cargoState.Clone();
            BinaryPrimitives.WriteInt16LittleEndian(bagState.AsSpan(0, 2), chosenSlot);
            if (isStackable)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(bagState.AsSpan(6, 4), takeCount);
            }

            string grantKey = $"guild-pop:{guildId.Value}:{cargoInst}:{nowUnix}:{Guid.NewGuid():N}";
            using SqliteCommand ins = db.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = """
                INSERT INTO character_item
                    (character_id, grant_key, item_id, space, slot, state, sockets, auxiliary, fusion, avatar_suffix)
                VALUES($c, $gk, $item, $sp, $sl, $st, $so, $au, $fu, $su)
                """;
            ins.Parameters.AddWithValue("$c", characterId);
            ins.Parameters.AddWithValue("$gk", grantKey);
            ins.Parameters.AddWithValue("$item", (long)cargoItemId);
            ins.Parameters.AddWithValue("$sp", (int)destInvSpace);
            ins.Parameters.AddWithValue("$sl", (int)chosenSlot);
            ins.Parameters.AddWithValue("$st", bagState);
            ins.Parameters.AddWithValue("$so", cargoSockets);
            ins.Parameters.AddWithValue("$au", cargoAux);
            ins.Parameters.AddWithValue("$fu", cargoFusion);
            ins.Parameters.AddWithValue("$su", (long)cargoSuffix);
            ins.ExecuteNonQuery();
        }

        // Update or delete cargo row
        if (takeCount >= ownedCount)
        {
            using SqliteCommand del = db.CreateCommand();
            del.Transaction = tx;
            del.CommandText = "DELETE FROM cn110_guild_storage_item_r152 WHERE guild_id=$g AND slot=$sl AND instance_id=$id";
            del.Parameters.AddWithValue("$g", guildId.Value);
            del.Parameters.AddWithValue("$sl", (int)cargoSlot);
            del.Parameters.AddWithValue("$id", cargoInst);
            if (del.ExecuteNonQuery() != 1) throw new System.Data.DBConcurrencyException("Guild cargo pop source changed");
        }
        else
        {
            byte[] remState = (byte[])cargoState.Clone();
            BinaryPrimitives.WriteUInt32LittleEndian(remState.AsSpan(6, 4), ownedCount - takeCount);
            using SqliteCommand upd = db.CreateCommand();
            upd.Transaction = tx;
            upd.CommandText = "UPDATE cn110_guild_storage_item_r152 SET state=$st WHERE guild_id=$g AND slot=$sl AND instance_id=$id";
            upd.Parameters.AddWithValue("$st", remState);
            upd.Parameters.AddWithValue("$g", guildId.Value);
            upd.Parameters.AddWithValue("$sl", (int)cargoSlot);
            upd.Parameters.AddWithValue("$id", cargoInst);
            if (upd.ExecuteNonQuery() != 1) throw new System.Data.DBConcurrencyException("Guild cargo pop source changed");
        }

        AddGuildCargoLogInTx(db, tx, guildId.Value, characterId, 2, cargoItemId, takeCount, nowUnix);
        tx.Commit();
        return new(true, 0, guildId.Value, cargoSlot, destInvSpace, checked((ushort)chosenSlot), takeCount);
    }

    /// <summary>
    /// Native C249 (GUILD_CARGO_MOVE_ITEM): moves or swaps items inside the guild cargo.
    /// </summary>
    public NativeGuildCargoMoveResult MoveGuildCargoItem(long characterId, ushort fromSlot, ushort toSlot)
    {
        if (characterId <= 0 || fromSlot == toSlot)
        {
            return new(false, 0x24, 0, fromSlot, toSlot);
        }

        using SqliteConnection db = factory.Open();
        EnsureTables(db);
        using SqliteTransaction tx = db.BeginTransaction(deferred: false);
        long? guildId = GetGuildIdInTx(db, tx, characterId);
        if (!guildId.HasValue) return new(false, 0x24, 0, fromSlot, toSlot);
        if (!HasCargoWithdrawPermission(db, tx, guildId.Value, characterId)) return new(false, 0xcb, guildId.Value, fromSlot, toSlot);

        ushort cap = 56;
        using (SqliteCommand capCmd = db.CreateCommand())
        {
            capCmd.Transaction = tx;
            capCmd.CommandText = "SELECT COALESCE(cargo_slots, 56) FROM cn110_guild_r28 WHERE guild_id=$g";
            capCmd.Parameters.AddWithValue("$g", guildId.Value);
            cap = checked((ushort)Math.Clamp(Convert.ToInt32(capCmd.ExecuteScalar() ?? 56, CultureInfo.InvariantCulture), 8, 128));
        }
        if (fromSlot >= cap || toSlot >= cap) return new(false, 0xc4, guildId.Value, fromSlot, toSlot);

        long fromInst = 0;
        byte[]? fromState = null;
        long toInst = 0;
        byte[]? toState = null;
        using (SqliteCommand q = db.CreateCommand())
        {
            q.Transaction = tx;
            q.CommandText = "SELECT slot, instance_id, state FROM cn110_guild_storage_item_r152 WHERE guild_id=$g AND slot IN ($f, $t)";
            q.Parameters.AddWithValue("$g", guildId.Value);
            q.Parameters.AddWithValue("$f", (int)fromSlot);
            q.Parameters.AddWithValue("$t", (int)toSlot);
            using SqliteDataReader r = q.ExecuteReader();
            while (r.Read())
            {
                int sl = r.GetInt32(0);
                if (sl == fromSlot) { fromInst = r.GetInt64(1); fromState = (byte[])r[2]; }
                else if (sl == toSlot) { toInst = r.GetInt64(1); toState = (byte[])r[2]; }
            }
        }
        if (fromState == null || fromState.Length != 212)
        {
            return new(false, 0xc4, guildId.Value, fromSlot, toSlot);
        }

        if (toState == null)
        {
            byte[] nextFrom = (byte[])fromState.Clone();
            BinaryPrimitives.WriteInt16LittleEndian(nextFrom.AsSpan(0, 2), (short)toSlot);
            using SqliteCommand upd = db.CreateCommand();
            upd.Transaction = tx;
            upd.CommandText = "UPDATE cn110_guild_storage_item_r152 SET slot=$t, state=$st WHERE guild_id=$g AND instance_id=$id";
            upd.Parameters.AddWithValue("$t", (int)toSlot);
            upd.Parameters.AddWithValue("$st", nextFrom);
            upd.Parameters.AddWithValue("$g", guildId.Value);
            upd.Parameters.AddWithValue("$id", fromInst);
            upd.ExecuteNonQuery();
        }
        else
        {
            // Two-step swap via temporary slot 32767 to satisfy UNIQUE(guild_id, slot)
            byte[] nextFrom = (byte[])fromState.Clone();
            BinaryPrimitives.WriteInt16LittleEndian(nextFrom.AsSpan(0, 2), (short)toSlot);
            byte[] nextTo = (byte[])toState.Clone();
            BinaryPrimitives.WriteInt16LittleEndian(nextTo.AsSpan(0, 2), (short)fromSlot);

            using (SqliteCommand s1 = db.CreateCommand())
            {
                s1.Transaction = tx;
                s1.CommandText = "UPDATE cn110_guild_storage_item_r152 SET slot=32767 WHERE guild_id=$g AND instance_id=$id";
                s1.Parameters.AddWithValue("$g", guildId.Value);
                s1.Parameters.AddWithValue("$id", fromInst);
                s1.ExecuteNonQuery();
            }
            using (SqliteCommand s2 = db.CreateCommand())
            {
                s2.Transaction = tx;
                s2.CommandText = "UPDATE cn110_guild_storage_item_r152 SET slot=$f, state=$st WHERE guild_id=$g AND instance_id=$id";
                s2.Parameters.AddWithValue("$f", (int)fromSlot);
                s2.Parameters.AddWithValue("$st", nextTo);
                s2.Parameters.AddWithValue("$g", guildId.Value);
                s2.Parameters.AddWithValue("$id", toInst);
                s2.ExecuteNonQuery();
            }
            using (SqliteCommand s3 = db.CreateCommand())
            {
                s3.Transaction = tx;
                s3.CommandText = "UPDATE cn110_guild_storage_item_r152 SET slot=$t, state=$st WHERE guild_id=$g AND instance_id=$id";
                s3.Parameters.AddWithValue("$t", (int)toSlot);
                s3.Parameters.AddWithValue("$st", nextFrom);
                s3.Parameters.AddWithValue("$g", guildId.Value);
                s3.Parameters.AddWithValue("$id", fromInst);
                s3.ExecuteNonQuery();
            }
        }

        tx.Commit();
        return new(true, 0, guildId.Value, fromSlot, toSlot);
    }

    /// <summary>
    /// Native C265 (UPGRADE_GUILD_CARGO): upgrades guild cargo slots according to etc/guild.etc [guild storage upgrade info].
    /// </summary>
    public NativeGuildCargoUpgradeResult UpgradeGuildCargo(
        long characterId,
        Func<int, (int GoldCost, int MileageCost, int ClearCubeCost, int AddSlots)?> tierResolver,
        int sizeLimit = 56)
    {
        if (characterId <= 0) return new(false, 0x24, 0, 0, false);

        using SqliteConnection db = factory.Open();
        EnsureTables(db);
        using SqliteTransaction tx = db.BeginTransaction(deferred: false);
        long? guildId = GetGuildIdInTx(db, tx, characterId);
        if (!guildId.HasValue) return new(false, 0x24, 0, 0, false);
        if (!HasGuildOfficerPermission(db, tx, guildId.Value, characterId)) return new(false, 0x24, guildId.Value, 0, false);

        int currentSlots = 56;
        using (SqliteCommand cCmd = db.CreateCommand())
        {
            cCmd.Transaction = tx;
            cCmd.CommandText = "SELECT COALESCE(cargo_slots, 56) FROM cn110_guild_r28 WHERE guild_id=$g";
            cCmd.Parameters.AddWithValue("$g", guildId.Value);
            currentSlots = Convert.ToInt32(cCmd.ExecuteScalar() ?? 56, CultureInfo.InvariantCulture);
        }
        if (currentSlots >= sizeLimit)
        {
            return new(false, 1, guildId.Value, checked((ushort)currentSlots), false);
        }

        var tier = tierResolver(currentSlots);
        if (!tier.HasValue || tier.Value.AddSlots <= 0)
        {
            // Fallback upgrade step if currentSlots is between standard tiers (e.g. 48 -> 56)
            int nextCap = Math.Min(sizeLimit, currentSlots + 8);
            tier = (1_000_000, 1000, 1000, nextCap - currentSlots);
        }

        var (goldCost, mileageCost, clearCubeCost, addSlots) = tier.Value;

        if (mileageCost > 0)
        {
            using SqliteCommand payMil = db.CreateCommand();
            payMil.Transaction = tx;
            payMil.CommandText = "UPDATE cn110_guild_hall_ext_r30 SET mileage=mileage-$m WHERE guild_id=$g AND COALESCE(mileage, 0)>=$m";
            payMil.Parameters.AddWithValue("$m", mileageCost);
            payMil.Parameters.AddWithValue("$g", guildId.Value);
            if (payMil.ExecuteNonQuery() != 1)
            {
                return new(false, 0xb4, guildId.Value, checked((ushort)currentSlots), false);
            }
        }

        bool bagOrGoldChanged = false;
        if (clearCubeCost > 0)
        {
            if (!TryConsumeCharacterInventoryItem(db, tx, characterId, ClearCubeFragmentItemId, (uint)clearCubeCost))
            {
                return new(false, 0xba, guildId.Value, checked((ushort)currentSlots), false);
            }
            bagOrGoldChanged = true;
        }
        if (goldCost > 0)
        {
            using SqliteCommand payGold = db.CreateCommand();
            payGold.Transaction = tx;
            payGold.CommandText = "UPDATE character_wallet SET gold=gold-$gold WHERE character_id=$c AND gold>=$gold";
            payGold.Parameters.AddWithValue("$gold", goldCost);
            payGold.Parameters.AddWithValue("$c", characterId);
            if (payGold.ExecuteNonQuery() != 1)
            {
                return new(false, 0xbb, guildId.Value, checked((ushort)currentSlots), false);
            }
            bagOrGoldChanged = true;
        }

        int newSlots = Math.Min(sizeLimit, currentSlots + addSlots);
        using (SqliteCommand upd = db.CreateCommand())
        {
            upd.Transaction = tx;
            upd.CommandText = "UPDATE cn110_guild_r28 SET cargo_slots=$ns WHERE guild_id=$g";
            upd.Parameters.AddWithValue("$ns", newSlots);
            upd.Parameters.AddWithValue("$g", guildId.Value);
            upd.ExecuteNonQuery();
        }
        tx.Commit();
        return new(true, 0, guildId.Value, checked((ushort)newSlots), bagOrGoldChanged);
    }

    public uint CountCharacterItem(long characterId, uint itemId)
    {
        if (characterId <= 0 || itemId == 0) return 0u;
        using SqliteConnection db = factory.Open();
        return CountCharacterInventoryItem(db, null, characterId, itemId);
    }

    /// <summary>
    /// Atomically delivers a stackable item into character_item (merging into existing stacks first,
    /// then allocating free slots in [firstSlot..lastSlot] of the target bag space).
    /// Returns false if bag space is insufficient so caller can fall back to mail delivery.
    /// </summary>
    internal static bool TryDeliverGuildItemInTx(
        SqliteConnection db,
        SqliteTransaction tx,
        long characterId,
        GuildItemDeliveryPlan plan,
        long nowUnix,
        out bool deliveredToBag)
    {
        deliveredToBag = false;
        if (characterId <= 0 || plan.ItemId == 0 || plan.Count == 0)
        {
            return false;
        }
        if (TryGrantStackableItemInTx(db, tx, characterId, plan.ItemId, plan.Count, plan.Space, plan.FirstSlot, plan.LastSlot, plan.StackLimit, plan.DeterministicKey, nowUnix))
        {
            deliveredToBag = true;
            return true;
        }
        if (plan.AccountId <= 0)
        {
            return false;
        }
        byte[] state = new byte[212];
        BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(2, 4), plan.ItemId);
        BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(6, 4), plan.Count);
        MailAttachment att = new(plan.ItemId, plan.Count, state, Array.Empty<byte>(), Array.Empty<byte>());
        Guid mailReq = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"guild:{plan.DeterministicKey}:{plan.AccountId}:{characterId}:{plan.ItemId}:{plan.Count}")).AsSpan(0, 16));
        string sender = string.IsNullOrWhiteSpace(plan.MailSender) ? "公会奖励" : plan.MailSender;
        try
        {
            return SqliteInventoryStore.QueueMail(db, tx, plan.AccountId, characterId, mailReq, sender, [att], nowUnix, checked(nowUnix + 30L * 86400));
        }
        catch (InvalidDataException ex) when (ex.Message == "Mailbox is full")
        {
            return false;
        }
    }

    private static bool TryGrantStackableItemInTx(
        SqliteConnection db,
        SqliteTransaction tx,
        long characterId,
        uint itemId,
        uint count,
        byte space,
        short firstSlot,
        short lastSlot,
        uint stackLimit,
        string grantKeyPrefix,
        long nowUnix)
    {
        if (characterId <= 0 || itemId == 0 || count == 0) return false;
        uint cap = Math.Max(1u, stackLimit);

        var existingStacks = new List<(long InstanceId, short Slot, byte[] State, uint Count)>();
        var occupied = new HashSet<short>();
        using (SqliteCommand q = db.CreateCommand())
        {
            q.Transaction = tx;
            q.CommandText = "SELECT instance_id, item_id, slot, state FROM character_item WHERE character_id=$c AND space=$sp ORDER BY slot";
            q.Parameters.AddWithValue("$c", characterId);
            q.Parameters.AddWithValue("$sp", (int)space);
            using SqliteDataReader r = q.ExecuteReader();
            while (r.Read())
            {
                short sl = checked((short)r.GetInt32(2));
                occupied.Add(sl);
                if (sl >= firstSlot && sl <= lastSlot && (uint)r.GetInt64(1) == itemId)
                {
                    byte[] st = (byte[])r[3];
                    if (st.Length == 212)
                    {
                        uint cnt = BinaryPrimitives.ReadUInt32LittleEndian(st.AsSpan(6, 4));
                        if (cnt < cap)
                        {
                            existingStacks.Add((r.GetInt64(0), sl, st, cnt));
                        }
                    }
                }
            }
        }

        ulong avail = 0;
        foreach (var stack in existingStacks) avail += cap - stack.Count;
        var freeSlots = new List<short>();
        for (short sl = firstSlot; sl <= lastSlot && avail < count; sl++)
        {
            if (!occupied.Contains(sl))
            {
                freeSlots.Add(sl);
                avail += cap;
            }
        }
        if (avail < count)
        {
            return false;
        }

        uint remaining = count;
        foreach (var stack in existingStacks)
        {
            if (remaining == 0) break;
            uint add = Math.Min(remaining, cap - stack.Count);
            byte[] next = (byte[])stack.State.Clone();
            BinaryPrimitives.WriteUInt32LittleEndian(next.AsSpan(6, 4), stack.Count + add);
            using SqliteCommand upd = db.CreateCommand();
            upd.Transaction = tx;
            upd.CommandText = "UPDATE character_item SET state=$st WHERE character_id=$c AND instance_id=$id";
            upd.Parameters.AddWithValue("$st", next);
            upd.Parameters.AddWithValue("$c", characterId);
            upd.Parameters.AddWithValue("$id", stack.InstanceId);
            upd.ExecuteNonQuery();
            remaining -= add;
        }

        int slotIdx = 0;
        foreach (short sl in freeSlots)
        {
            if (remaining == 0) break;
            uint put = Math.Min(remaining, cap);
            byte[] state = new byte[212];
            BinaryPrimitives.WriteInt16LittleEndian(state.AsSpan(0, 2), sl);
            BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(2, 4), itemId);
            BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(6, 4), put);
            string grantKey = $"{grantKeyPrefix}:{itemId}:{sl}:{slotIdx++}:{nowUnix}:{Guid.NewGuid():N}";
            using SqliteCommand ins = db.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = """
                INSERT INTO character_item
                    (character_id, grant_key, item_id, space, slot, state, sockets, auxiliary, fusion, avatar_suffix)
                VALUES($c, $gk, $item, $sp, $sl, $st, X'', X'', X'', 0)
                """;
            ins.Parameters.AddWithValue("$c", characterId);
            ins.Parameters.AddWithValue("$gk", grantKey);
            ins.Parameters.AddWithValue("$item", (long)itemId);
            ins.Parameters.AddWithValue("$sp", (int)space);
            ins.Parameters.AddWithValue("$sl", (int)sl);
            ins.Parameters.AddWithValue("$st", state);
            ins.ExecuteNonQuery();
            remaining -= put;
        }
        return remaining == 0;
    }

    public bool TryGrantStackableItemToInventory(
        long characterId,
        uint itemId,
        uint count,
        byte space = 0,
        short firstSlot = 121,
        short lastSlot = 176,
        uint stackLimit = 1_000_000u,
        string grantKeyPrefix = "guild-grant")
    {
        if (characterId <= 0 || itemId == 0 || count == 0) return false;
        long nowUnix = Math.Max(1, clock.GetUtcNow().ToUnixTimeSeconds());
        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction(deferred: false);
        if (!TryGrantStackableItemInTx(db, tx, characterId, itemId, count, space, firstSlot, lastSlot, stackLimit, grantKeyPrefix, nowUnix))
        {
            return false;
        }
        tx.Commit();
        return true;
    }

    private static long NextGuildStorageInstanceIdInTx(SqliteConnection db, SqliteTransaction tx)
    {
        using SqliteCommand cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT MAX(id) FROM (
                SELECT COALESCE(MAX(instance_id), 0) AS id FROM cn110_guild_storage_item_r152
                UNION ALL
                SELECT COALESCE(MAX(instance_id), 0) AS id FROM character_item
            )
            """;
        long maxId = Convert.ToInt64(cmd.ExecuteScalar() ?? 0, CultureInfo.InvariantCulture);
        return Math.Max(1_000_000L, maxId + 1L);
    }
}
