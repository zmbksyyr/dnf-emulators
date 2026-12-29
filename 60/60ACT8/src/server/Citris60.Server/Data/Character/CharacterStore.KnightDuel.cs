using SQLitePCL;

namespace Citris60.Server;

/// <summary>s209：骑士源助力活动主状态（dnf_knight_duel id=1 + dnf_knight_duel_channels 16 个据点频道）。</summary>
public sealed class KnightDuelState
{
    public bool Enabled { get; set; }
    public long StartTime { get; set; }
    public long EndTime { get; set; }
    /// <summary>当前轮次 ID：= 本轮 start_time（秒）；0 = 尚未初始化。</summary>
    public long RoundId { get; set; }
    /// <summary>快照时间（= 实际执行快照的 unix 秒；0 = 未快照）。</summary>
    public long SnapshotAt { get; set; }
    /// <summary>最近一次排行播报的 unix 秒（0 = 尚未播报）。</summary>
    public long LastBroadcastAt { get; set; }
    /// <summary>获胜骑士序号 0..7；-1 = 未开奖。</summary>
    public int Winner { get; set; } = -1;
    /// <summary>开奖时间（0 = 未开奖）。</summary>
    public long DrawnAt { get; set; }
    public int PayoutDone { get; set; }
    public long UpdatedAt { get; set; }

    /// <summary>16 个据点频道：索引 = knightIdx * 2 + slot，值 = 频道号（1..255；0 = 未配置）。</summary>
    public int[] Channels { get; } = new int[KnightDuelRules.KnightCount * 2];

    public bool WindowValid =>
        KnightDuelRules.ValidWindow(StartTime, EndTime) && KnightDuelRules.ChannelsValid(Channels);

    public bool ActiveAt(long now) => Enabled && WindowValid && now >= StartTime && now < EndTime;
}

/// <summary>s209：一次开奖的结果汇总（含被删除的骑士币槽位，用于通知在线角色刷新背包）。</summary>
public sealed class KnightDuelDrawResult
{
    public int Winner { get; set; } = -1;
    public int PaidHolders { get; set; }
    public int PaidCoins { get; set; }
    public long GoldPaid { get; set; }
    public List<(long CharacterId, int Space, int Slot)> RemovedSlots { get; } = [];
}

/// <summary>
/// s209：66 号活动「骑士源助力活动」的持久化分片。
/// 表结构（首次 Open 时创建）：
/// · dnf_knight_duel          单行 id=1：enabled / start_time / end_time / round_id / snapshot_at / last_broadcast_at / winner / drawn_at / payout_done
/// · dnf_knight_duel_channels 16 个据点频道（knight_idx 0..7 × slot 0..1 → channel_id 1..255，互不重复）
/// · dnf_knight_duel_kills    本轮击杀统计（round_id, character_id, hour_bucket, knight_idx, kills）—— 每角色每小时上限 3600
/// · dnf_knight_duel_snapshot 结束前 60 秒的持币快照（round_id, character_id, knight_idx, coins）
/// · dnf_knight_duel_rounds   每轮历史（rates/kills/winner/snap_holders/snap_coins/holders/coins/gold_paid）
/// · dnf_knight_duel_payouts  已发奖记录（round_id, character_id → knight_idx/coins/gold/paid_at）
/// </summary>
public sealed partial class CharacterStore
{
    internal bool EnsureKnightDuelSchemaLocked()
    {
        if (_schemasReady)
            return _db is not null;

        if (_db is null)
            return false;

        if (!Exec(
            "CREATE TABLE IF NOT EXISTS dnf_knight_duel(" +
            "id INTEGER PRIMARY KEY CHECK(id=1)," +
            "enabled INTEGER NOT NULL DEFAULT 0 CHECK(enabled IN(0,1))," +
            "start_time INTEGER NOT NULL DEFAULT 0 CHECK(start_time>=0)," +
            "end_time INTEGER NOT NULL DEFAULT 0 CHECK(end_time>=0)," +
            "round_id INTEGER NOT NULL DEFAULT 0 CHECK(round_id>=0)," +
            "snapshot_at INTEGER NOT NULL DEFAULT 0 CHECK(snapshot_at>=0)," +
            "last_broadcast_at INTEGER NOT NULL DEFAULT 0 CHECK(last_broadcast_at>=0)," +
            "winner INTEGER NOT NULL DEFAULT -1 CHECK(winner BETWEEN -1 AND 7)," +
            "drawn_at INTEGER NOT NULL DEFAULT 0 CHECK(drawn_at>=0)," +
            "payout_done INTEGER NOT NULL DEFAULT 0 CHECK(payout_done IN(0,1))," +
            "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0));" +
            "CREATE TABLE IF NOT EXISTS dnf_knight_duel_channels(" +
            "knight_idx INTEGER NOT NULL CHECK(knight_idx BETWEEN 0 AND 7)," +
            "slot INTEGER NOT NULL CHECK(slot BETWEEN 0 AND 1)," +
            "channel_id INTEGER NOT NULL CHECK(channel_id BETWEEN 1 AND 255)," +
            "PRIMARY KEY(knight_idx,slot));" +
            "CREATE TABLE IF NOT EXISTS dnf_knight_duel_kills(" +
            "round_id INTEGER NOT NULL,character_id INTEGER NOT NULL,hour_bucket INTEGER NOT NULL," +
            "knight_idx INTEGER NOT NULL CHECK(knight_idx BETWEEN 0 AND 7)," +
            "kills INTEGER NOT NULL DEFAULT 0 CHECK(kills>=0)," +
            "PRIMARY KEY(round_id,character_id,hour_bucket,knight_idx));" +
            "CREATE TABLE IF NOT EXISTS dnf_knight_duel_snapshot(" +
            "round_id INTEGER NOT NULL,character_id INTEGER NOT NULL," +
            "knight_idx INTEGER NOT NULL CHECK(knight_idx BETWEEN 0 AND 7)," +
            "coins INTEGER NOT NULL CHECK(coins>0)," +
            "PRIMARY KEY(round_id,character_id,knight_idx));" +
            "CREATE TABLE IF NOT EXISTS dnf_knight_duel_rounds(" +
            "id INTEGER PRIMARY KEY,start_time INTEGER NOT NULL,end_time INTEGER NOT NULL," +
            "snapshot_at INTEGER NOT NULL DEFAULT 0,snap_holders INTEGER NOT NULL DEFAULT 0,snap_coins INTEGER NOT NULL DEFAULT 0," +
            "winner INTEGER NOT NULL DEFAULT -1,drawn_at INTEGER NOT NULL DEFAULT 0," +
            "rates TEXT NOT NULL DEFAULT '',kills TEXT NOT NULL DEFAULT ''," +
            "holders INTEGER NOT NULL DEFAULT 0,coins INTEGER NOT NULL DEFAULT 0,gold_paid INTEGER NOT NULL DEFAULT 0," +
            "created_at INTEGER NOT NULL DEFAULT 0);" +
            "CREATE TABLE IF NOT EXISTS dnf_knight_duel_payouts(" +
            "round_id INTEGER NOT NULL,character_id INTEGER NOT NULL," +
            "knight_idx INTEGER NOT NULL,coins INTEGER NOT NULL,gold INTEGER NOT NULL," +
            "paid_at INTEGER NOT NULL DEFAULT 0,PRIMARY KEY(round_id,character_id));" +
            "INSERT OR IGNORE INTO dnf_knight_duel(id) VALUES(1);"))
        {
            return false;
        }

        return true;
    }

    /// <summary>读取骑士源助力主状态 + 16 个据点频道（表尚未建时返回默认未启用状态并返回 true）。</summary>
    public bool ReadKnightDuelState(out KnightDuelState state)
    {
        state = new KnightDuelState();
        lock (_mutex)
        {
            if (!EnsureKnightDuelSchemaLocked())
                return false;

            using (var row = Prepare(
                "SELECT enabled,start_time,end_time,round_id,snapshot_at,last_broadcast_at,winner,drawn_at,payout_done,updated_at " +
                "FROM dnf_knight_duel WHERE id=1;"))
            {
                if (!row.IsValid)
                    return false;
                if (row.StepRow())
                {
                    state.Enabled = row.ColInt64(0) != 0;
                    state.StartTime = row.ColInt64(1);
                    state.EndTime = row.ColInt64(2);
                    state.RoundId = row.ColInt64(3);
                    state.SnapshotAt = row.ColInt64(4);
                    state.LastBroadcastAt = row.ColInt64(5);
                    state.Winner = (int)row.ColInt64(6);
                    state.DrawnAt = row.ColInt64(7);
                    state.PayoutDone = (int)row.ColInt64(8);
                    state.UpdatedAt = row.ColInt64(9);
                }
                else if (row.Step() != raw.SQLITE_DONE)
                {
                    return false;
                }
            }

            using (var ch = Prepare("SELECT knight_idx,slot,channel_id FROM dnf_knight_duel_channels;"))
            {
                if (!ch.IsValid)
                    return false;
                int status;
                while ((status = ch.Step()) == raw.SQLITE_ROW)
                {
                    long knightIdx = ch.ColInt64(0);
                    long slot = ch.ColInt64(1);
                    long channel = ch.ColInt64(2);
                    if (knightIdx >= 0 && knightIdx < KnightDuelRules.KnightCount && slot >= 0 && slot <= 1)
                        state.Channels[(int)(knightIdx * 2 + slot)] = (int)channel;
                }
                if (status != raw.SQLITE_DONE)
                    return false;
            }
        }
        return true;
    }

    /// <summary>活动 66 横幅是否生效：enabled + 合法时段 + 合法频道 + now ∈ [start, end)。（调用方须已持有 _mutex）</summary>
    internal bool ReadKnightDuelWindowActiveLocked(long now)
    {
        if (_db is null)
            return false;

        using var row = Prepare("SELECT enabled,start_time,end_time FROM dnf_knight_duel WHERE id=1;");
        if (!row.IsValid || !row.StepRow())
            return false;

        bool enabled = row.ColInt64(0) != 0;
        long start = row.ColInt64(1);
        long end = row.ColInt64(2);
        if (!enabled || !KnightDuelRules.ValidWindow(start, end) || now < start || now >= end)
            return false;

        using var ch = Prepare("SELECT COUNT(*) FROM dnf_knight_duel_channels;");
        if (!ch.IsValid || !ch.StepRow())
            return false;
        return ch.ColInt64(0) == KnightDuelRules.KnightCount * 2;
    }

    /// <summary>初始化新一轮（roundId = start_time）：清空本轮击杀/快照/发奖记录并重置主表轮次状态。</summary>
    public bool KnightDuelInitializeRound(long roundId, long startTime, long endTime, long now)
    {
        if (roundId <= 0 || startTime <= 0 || endTime <= startTime)
            return false;

        lock (_mutex)
        {
            if (!EnsureKnightDuelSchemaLocked())
                return false;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            string[] deletes =
            [
                "DELETE FROM dnf_knight_duel_kills WHERE round_id=?1;",
                "DELETE FROM dnf_knight_duel_snapshot WHERE round_id=?1;",
                "DELETE FROM dnf_knight_duel_payouts WHERE round_id=?1;",
            ];
            foreach (string sql in deletes)
            {
                using var del = Prepare(sql);
                if (!del.IsValid)
                    return false;
                del.BindInt64(1, roundId);
                if (!del.StepDone())
                    return false;
            }

            using (var upd = Prepare(
                "UPDATE dnf_knight_duel SET round_id=?2,snapshot_at=0,last_broadcast_at=0,winner=-1,drawn_at=0,payout_done=0,updated_at=?3 WHERE id=1;"))
            {
                if (!upd.IsValid)
                    return false;
                upd.BindInt64(1, 1);
                upd.BindInt64(2, roundId);
                upd.BindInt64(3, now);
                if (!upd.StepDone())
                    return false;
            }

            using (var ins = Prepare(
                "INSERT INTO dnf_knight_duel_rounds(id,start_time,end_time,snapshot_at,snap_holders,snap_coins,winner,drawn_at,rates,kills,holders,coins,gold_paid,created_at) " +
                "VALUES(?1,?2,?3,0,0,0,-1,0,'','',0,0,0,?4) " +
                "ON CONFLICT(id) DO UPDATE SET start_time=excluded.start_time,end_time=excluded.end_time,snapshot_at=0,snap_holders=0,snap_coins=0," +
                "winner=-1,drawn_at=0,rates='',kills='',holders=0,coins=0,gold_paid=0,created_at=excluded.created_at;"))
            {
                if (!ins.IsValid)
                    return false;
                ins.BindInt64(1, roundId);
                ins.BindInt64(2, startTime);
                ins.BindInt64(3, endTime);
                ins.BindInt64(4, now);
                if (!ins.StepDone())
                    return false;
            }

            return tx.Commit();
        }
    }

    /// <summary>
    /// 记录 1 次击杀（单条 SQL 原子计数）。每角色每小时（跨骑士汇总）达到 KillsPerCharacterHourCap 后不再计入。
    /// </summary>
    public bool KnightDuelAddKill(long roundId, long characterId, int knightIdx, long hourBucket)
    {
        if (roundId <= 0 || characterId <= 0 || hourBucket < 0 ||
            knightIdx < 0 || knightIdx >= KnightDuelRules.KnightCount)
        {
            return false;
        }

        lock (_mutex)
        {
            if (!EnsureKnightDuelSchemaLocked())
                return false;

            using var ins = Prepare(
                "INSERT INTO dnf_knight_duel_kills(round_id,character_id,hour_bucket,knight_idx,kills) " +
                "SELECT ?1,?2,?3,?4,1 WHERE " +
                "(SELECT COALESCE(SUM(kills),0) FROM dnf_knight_duel_kills " +
                "WHERE round_id=?1 AND character_id=?2 AND hour_bucket=?3) < ?5 " +
                "ON CONFLICT(round_id,character_id,hour_bucket,knight_idx) DO UPDATE SET kills=kills+1;");
            if (!ins.IsValid)
                return false;

            ins.BindInt64(1, roundId);
            ins.BindInt64(2, characterId);
            ins.BindInt64(3, hourBucket);
            ins.BindInt(4, knightIdx);
            ins.BindInt(5, KnightDuelRules.KillsPerCharacterHourCap);
            return ins.StepDone();
        }
    }

    /// <summary>读取本轮各骑士的累计击杀（8 项，按骑士序号）。</summary>
    public bool KnightDuelReadKills(long roundId, out int[] kills)
    {
        kills = new int[KnightDuelRules.KnightCount];
        lock (_mutex)
        {
            return KnightDuelReadKillsLocked(roundId, kills);
        }
    }

    private bool KnightDuelReadKillsLocked(long roundId, int[] kills)
    {
        if (!EnsureKnightDuelSchemaLocked())
            return false;

        using var rows = Prepare(
            "SELECT knight_idx,COALESCE(SUM(kills),0) FROM dnf_knight_duel_kills WHERE round_id=?1 GROUP BY knight_idx;");
        if (!rows.IsValid)
            return false;
        rows.BindInt64(1, roundId);
        int status;
        while ((status = rows.Step()) == raw.SQLITE_ROW)
        {
            long idx = rows.ColInt64(0);
            long total = rows.ColInt64(1);
            if (idx >= 0 && idx < kills.Length)
                kills[(int)idx] = (int)Math.Min(int.MaxValue, total);
        }
        return status == raw.SQLITE_DONE;
    }

    /// <summary>记录最近一次排行播报时间。</summary>
    public bool KnightDuelSetLastBroadcast(long roundId, long now)
    {
        lock (_mutex)
        {
            if (!EnsureKnightDuelSchemaLocked())
                return false;

            using var upd = Prepare(
                "UPDATE dnf_knight_duel SET last_broadcast_at=?2,updated_at=?2 WHERE id=1 AND round_id=?1;");
            if (!upd.IsValid)
                return false;
            upd.BindInt64(1, roundId);
            upd.BindInt64(2, now);
            return upd.StepDone();
        }
    }

    /// <summary>
    /// 结束前 60 秒快照：把当前全部骑士币持有量按 (角色, 骑士) 汇总写入 dnf_knight_duel_snapshot，
    /// 并回写 snapshot_at / 汇总数。可重复调用（幂等：先清本轮快照再重建）。
    /// </summary>
    public bool KnightDuelSnapshot(long roundId, long now, out int holders, out int coins, out int[] kills)
    {
        holders = 0;
        coins = 0;
        kills = new int[KnightDuelRules.KnightCount];
        if (roundId <= 0)
            return false;

        lock (_mutex)
        {
            if (!EnsureKnightDuelSchemaLocked())
                return false;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            using (var del = Prepare("DELETE FROM dnf_knight_duel_snapshot WHERE round_id=?1;"))
            {
                if (!del.IsValid)
                    return false;
                del.BindInt64(1, roundId);
                if (!del.StepDone())
                    return false;
            }

            using (var ins = Prepare(
                "INSERT INTO dnf_knight_duel_snapshot(round_id,character_id,knight_idx,coins) " +
                "SELECT ?1,character_id,item_key-?2,SUM(item_count) FROM character_items " +
                "WHERE item_key BETWEEN ?2 AND ?3 AND item_count>0 GROUP BY character_id,item_key;"))
            {
                if (!ins.IsValid)
                    return false;
                ins.BindInt64(1, roundId);
                ins.BindInt64(2, KnightDuelRules.FirstCoinItemId);
                ins.BindInt64(3, KnightDuelRules.LastCoinItemId);
                if (!ins.StepDone())
                    return false;
            }

            using (var sum = Prepare(
                "SELECT COUNT(DISTINCT character_id),COALESCE(SUM(coins),0) FROM dnf_knight_duel_snapshot WHERE round_id=?1;"))
            {
                if (!sum.IsValid)
                    return false;
                sum.BindInt64(1, roundId);
                if (!sum.StepRow())
                    return false;
                holders = (int)Math.Min(int.MaxValue, sum.ColInt64(0));
                coins = (int)Math.Min(int.MaxValue, sum.ColInt64(1));
            }

            if (!KnightDuelReadKillsLocked(roundId, kills))
                return false;

            using (var updRound = Prepare(
                "UPDATE dnf_knight_duel_rounds SET snapshot_at=?2,snap_holders=?3,snap_coins=?4 WHERE id=?1;"))
            {
                if (!updRound.IsValid)
                    return false;
                updRound.BindInt64(1, roundId);
                updRound.BindInt64(2, now);
                updRound.BindInt(3, holders);
                updRound.BindInt(4, coins);
                if (!updRound.StepDone())
                    return false;
            }

            using (var upd = Prepare("UPDATE dnf_knight_duel SET snapshot_at=?2,updated_at=?2 WHERE id=1 AND round_id=?1;"))
            {
                if (!upd.IsValid)
                    return false;
                upd.BindInt64(1, roundId);
                upd.BindInt64(2, now);
                if (!upd.StepDone())
                    return false;
            }

            return tx.Commit();
        }
    }

    /// <summary>
    /// 开奖（单事务）：按快照给持有获胜骑士币的角色发邮件（每枚 6×47,500 = 285,000 金币，
    /// source_key = knight_duel:{roundId}:{characterId} 幂等），随后删除全部骑士币，并回写 rounds / 主表。
    /// 任一邮件创建失败即整体回滚，下一次 tick 重试。removedSlots → 供在线背包同步。
    /// </summary>
    public bool KnightDuelDraw(long roundId, long now, int winner, IReadOnlyList<int> ratesTenths, IReadOnlyList<int> kills, out KnightDuelDrawResult result)
    {
        result = new KnightDuelDrawResult { Winner = winner };
        if (roundId <= 0 || winner < 0 || winner >= KnightDuelRules.KnightCount)
            return false;

        lock (_mutex)
        {
            if (!EnsureKnightDuelSchemaLocked())
                return false;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            // 1) 待删除的骑士币槽位（用于通知在线角色刷新背包）
            var removed = new List<(long CharacterId, int Space, int Slot)>();
            using (var rows = Prepare(
                "SELECT character_id,item_space,slot_index FROM character_items WHERE item_key BETWEEN ?1 AND ?2 ORDER BY character_id,item_space,slot_index;"))
            {
                if (!rows.IsValid)
                    return false;
                rows.BindInt64(1, KnightDuelRules.FirstCoinItemId);
                rows.BindInt64(2, KnightDuelRules.LastCoinItemId);
                int status;
                while ((status = rows.Step()) == raw.SQLITE_ROW)
                    removed.Add((rows.ColInt64(0), (int)rows.ColInt64(1), (int)rows.ColInt64(2)));
                if (status != raw.SQLITE_DONE)
                    return false;
            }

            // 2) 获胜骑士币持有者（快照口径）
            var winners = new List<(long CharacterId, int Coins)>();
            using (var rows = Prepare(
                "SELECT character_id,coins FROM dnf_knight_duel_snapshot WHERE round_id=?1 AND knight_idx=?2 AND coins>0 ORDER BY character_id;"))
            {
                if (!rows.IsValid)
                    return false;
                rows.BindInt64(1, roundId);
                rows.BindInt(2, winner);
                int status;
                while ((status = rows.Step()) == raw.SQLITE_ROW)
                {
                    long cid = rows.ColInt64(0);
                    long coinCount = rows.ColInt64(1);
                    if (cid > 0 && coinCount > 0)
                        winners.Add((cid, (int)Math.Min(int.MaxValue, coinCount)));
                }
                if (status != raw.SQLITE_DONE)
                    return false;
            }

            // 3) 记账 + 发邮件
            string sourcePrefix = $"knight_duel:{roundId}:";
            foreach (var (characterId, coinCount) in winners)
            {
                long gold = (long)coinCount * KnightDuelRules.RewardGoldPerCoin;
                if (gold <= 0 || gold > int.MaxValue)
                {
                    DnfLog.Warn("knight", $"payout skipped round={roundId} char={characterId} coins={coinCount} gold={gold}");
                    return false;
                }

                using (var pay = Prepare(
                    "INSERT OR IGNORE INTO dnf_knight_duel_payouts(round_id,character_id,knight_idx,coins,gold,paid_at) VALUES(?1,?2,?3,?4,?5,?6);"))
                {
                    if (!pay.IsValid)
                        return false;
                    pay.BindInt64(1, roundId);
                    pay.BindInt64(2, characterId);
                    pay.BindInt(3, winner);
                    pay.BindInt(4, coinCount);
                    pay.BindInt64(5, gold);
                    pay.BindInt64(6, now);
                    if (!pay.StepDone())
                        return false;
                    if (Changes() == 0)
                        continue; // 已记过账
                }

                var mail = new MailAttachment
                {
                    Sender = KnightDuelRules.MailSender,
                    Subject = KnightDuelRules.MailSubject,
                    Body = KnightDuelRules.MailBody,
                    Gold = (uint)gold,
                    Item = new CharacterItem(),
                    CreatedAt = now,
                };
                if (!CreateSystemMailLocked(characterId, sourcePrefix + characterId, mail))
                {
                    DnfLog.Warn("knight", $"payout mail failed round={roundId} char={characterId} coins={coinCount} gold={gold}; will retry next tick");
                    return false; // 整体回滚后下一 tick 重试
                }

                result.PaidHolders++;
                result.PaidCoins += coinCount;
                result.GoldPaid += gold;
            }

            // 4) 删除全部骑士币（8 种，所有背包位面）
            using (var del = Prepare("DELETE FROM character_items WHERE item_key BETWEEN ?1 AND ?2;"))
            {
                if (!del.IsValid)
                    return false;
                del.BindInt64(1, KnightDuelRules.FirstCoinItemId);
                del.BindInt64(2, KnightDuelRules.LastCoinItemId);
                if (!del.StepDone())
                    return false;
            }

            // 5) 回写 rounds / 主表
            string ratesJson = "[" + string.Join(",", ratesTenths ?? []) + "]";
            string killsJson = "[" + string.Join(",", kills ?? []) + "]";
            using (var updRound = Prepare(
                "UPDATE dnf_knight_duel_rounds SET winner=?2,drawn_at=?3,rates=?4,kills=?5," +
                "holders=(SELECT COUNT(*) FROM dnf_knight_duel_payouts WHERE round_id=?1)," +
                "coins=(SELECT COALESCE(SUM(coins),0) FROM dnf_knight_duel_payouts WHERE round_id=?1)," +
                "gold_paid=(SELECT COALESCE(SUM(gold),0) FROM dnf_knight_duel_payouts WHERE round_id=?1) WHERE id=?1;"))
            {
                if (!updRound.IsValid)
                    return false;
                updRound.BindInt64(1, roundId);
                updRound.BindInt(2, winner);
                updRound.BindInt64(3, now);
                updRound.BindText(4, ratesJson);
                updRound.BindText(5, killsJson);
                if (!updRound.StepDone())
                    return false;
            }

            using (var upd = Prepare(
                "UPDATE dnf_knight_duel SET winner=?2,drawn_at=?3,payout_done=1,updated_at=?3 WHERE id=1 AND round_id=?1;"))
            {
                if (!upd.IsValid)
                    return false;
                upd.BindInt64(1, roundId);
                upd.BindInt(2, winner);
                upd.BindInt64(3, now);
                if (!upd.StepDone())
                    return false;
            }

            if (!tx.Commit())
                return false;

            result.RemovedSlots.AddRange(removed);
            return true;
        }
    }

    /// <summary>某角色当前持有的骑士币总数（全部 8 种、所有背包位面合计；用于 999 持有限购校验）。</summary>
    public bool KnightDuelCoinCountForCharacter(long characterId, out int coins)
    {
        coins = 0;
        if (characterId <= 0)
            return false;

        lock (_mutex)
        {
            if (!EnsureKnightDuelSchemaLocked())
                return false;

            using var rows = Prepare(
                "SELECT COALESCE(SUM(item_count),0) FROM character_items WHERE character_id=?1 AND item_key BETWEEN ?2 AND ?3;");
            if (!rows.IsValid)
                return false;
            rows.BindInt64(1, characterId);
            rows.BindInt64(2, KnightDuelRules.FirstCoinItemId);
            rows.BindInt64(3, KnightDuelRules.LastCoinItemId);
            if (!rows.StepRow())
                return false;
            coins = (int)Math.Min(int.MaxValue, rows.ColInt64(0));
            return rows.StepDone();
        }
    }
}