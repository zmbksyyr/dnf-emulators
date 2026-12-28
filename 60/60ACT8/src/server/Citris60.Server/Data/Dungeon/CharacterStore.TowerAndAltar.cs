using System.Runtime.CompilerServices;
using SQLitePCL;

namespace Citris60.Server;

/// <summary>
/// 死亡之塔/迷妄之塔排行与奖励事务、极限祭坛准入次数与奖励结算持久化分片
/// （对应 C++ data/tower_reward_store.cpp 与 data/altar_reward_store.cpp）。
/// </summary>
public sealed partial class CharacterStore
{
    // ---------------- data/tower_reward_store.cpp ----------------

    internal bool EnsureTowerSchemaLocked()
    {
        if (_schemasReady)
            return _db is not null;

        return _db is not null && Exec(
            "CREATE TABLE IF NOT EXISTS tower_records(" +
            "character_id INTEGER NOT NULL REFERENCES characters(character_id) ON DELETE CASCADE,dungeon INTEGER NOT NULL," +
            "floor INTEGER NOT NULL,milliseconds INTEGER NOT NULL,PRIMARY KEY(character_id,dungeon));" +
            "CREATE TABLE IF NOT EXISTS tower_reward_runs(" +
            "run INTEGER PRIMARY KEY AUTOINCREMENT,character_id INTEGER NOT NULL REFERENCES characters(character_id) ON DELETE CASCADE," +
            "dungeon INTEGER NOT NULL,awarded INTEGER NOT NULL DEFAULT 0 CHECK(awarded IN(0,1))); ");
    }

    /// <summary>
    /// 分配单次高塔通关奖励运行单号（防止重放领奖）。
    /// </summary>
    public bool AllocateTowerReward(long characterId, ushort dungeon, out long run)
    {
        run = 0;
        lock (_mutex)
        {
            if (!EnsureTowerSchemaLocked() || characterId <= 0 || dungeon == 0)
                return false;

            using var insert = Prepare("INSERT INTO tower_reward_runs(character_id,dungeon) VALUES(?1,?2);");
            if (!insert.IsValid)
                return false;

            insert.BindInt64(1, characterId);
            insert.BindInt(2, dungeon);
            if (!insert.StepDone())
                return false;

            run = LastInsertRowId();
            return run > 0;
        }
    }

    /// <summary>
    /// 读取指定高塔地下城的前 5 名榜单、当前角色历史最佳纪录并计算本次成绩排名。
    /// </summary>
    public bool ReadTowerRecords(ushort dungeon, TowerRecord current, out TowerRecord best, List<TowerRecord> top)
    {
        best = new TowerRecord();
        if (current is null || top is null)
            return false;

        lock (_mutex)
        {
            if (!EnsureTowerSchemaLocked())
                return false;

            top.Clear();
            using var rows = Prepare(
                "SELECT c.character_id,c.name,c.job,c.grow_type,r.floor,r.milliseconds " +
                "FROM tower_records r JOIN characters c ON c.character_id=r.character_id WHERE r.dungeon=?1 " +
                "ORDER BY r.floor DESC,r.milliseconds,c.character_id;");
            if (!rows.IsValid)
                return false;

            rows.BindInt(1, dungeon);
            uint rank = 0;
            uint better = 0;
            int status;
            while ((status = rows.Step()) == raw.SQLITE_ROW)
            {
                string name = rows.ColText(1);
                if (string.IsNullOrEmpty(name) || !ClientText.EncodeClientText(name, 30, out byte[] encodedName))
                    return false;

                var row = new TowerRecord
                {
                    CharacterId = rows.ColInt64(0),
                    Name = name,
                    EncodedName = encodedName,
                    Job = rows.ColByte(2),
                    Grow = rows.ColByte(3),
                    Floor = rows.ColUShort(4),
                    Milliseconds = rows.ColUInt(5),
                    Rank = ++rank,
                };

                if (row.CharacterId == current.CharacterId)
                    best = row;
                else if (TowerRewardHelper.BetterTowerRecord(row, current))
                    better++;

                if (top.Count < 5)
                    top.Add(row);
            }

            current.Rank = better + 1;
            return status == raw.SQLITE_DONE;
        }
    }

    /// <summary>
    /// 读取指定高塔地下城榜单记录（out List 重载）。
    /// </summary>
    public bool ReadTowerRecords(ushort dungeon, TowerRecord current, out TowerRecord best, out List<TowerRecord> top)
    {
        top = [];
        return ReadTowerRecords(dungeon, current, out best, top);
    }

    internal bool CommitTowerRewardLocked(long characterId, TowerRewardCommit reward)
    {
        if (reward is null ||
            reward.Run == 0 ||
            reward.Dungeon == 0 ||
            reward.Record is null ||
            reward.Record.Floor == 0 ||
            reward.Record.CharacterId != characterId ||
            reward.Thresholds is null ||
            reward.Experience > 1_100_000u)
        {
            return false;
        }

        using var claim = Prepare(
            "UPDATE tower_reward_runs SET awarded=1 WHERE run=?1 AND character_id=?2 AND dungeon=?3 AND awarded=0;");
        if (!claim.IsValid)
            return false;

        claim.BindInt64(1, reward.Run);
        claim.BindInt64(2, characterId);
        claim.BindInt(3, reward.Dungeon);
        if (!claim.StepDone() || Changes() != 1)
            return false;

        if (reward.Experience != 0)
        {
            List<uint> thresholds = reward.Thresholds as List<uint> ?? [.. reward.Thresholds];
            if (!AddExperience(characterId, reward.Experience, out _, thresholds, out _))
                return false;
        }

        using var record = Prepare(
            "INSERT INTO tower_records(character_id,dungeon,floor,milliseconds) VALUES(?1,?2,?3,?4) " +
            "ON CONFLICT(character_id,dungeon) DO UPDATE SET floor=excluded.floor,milliseconds=excluded.milliseconds " +
            "WHERE excluded.floor>floor OR (excluded.floor=floor AND excluded.milliseconds<milliseconds);");
        if (!record.IsValid)
            return false;

        record.BindInt64(1, characterId);
        record.BindInt(2, reward.Dungeon);
        record.BindInt(3, reward.Record.Floor);
        record.BindInt64(4, reward.Record.Milliseconds);
        return record.StepDone();
    }

    // ---------------- data/altar_reward_store.cpp ----------------

    internal bool EnsureAltarRewardSchemaLocked()
    {
        if (_schemasReady)
            return _db is not null;

        return _db is not null && Exec(
            "CREATE TABLE IF NOT EXISTS altar_reward_runs(id INTEGER PRIMARY KEY AUTOINCREMENT);" +
            "CREATE TABLE IF NOT EXISTS altar_reward_members(" +
            "run_id INTEGER NOT NULL REFERENCES altar_reward_runs(id),seat INTEGER NOT NULL CHECK(seat BETWEEN 0 AND 3)," +
            "account_id INTEGER NOT NULL,character_id INTEGER NOT NULL REFERENCES characters(character_id) ON DELETE CASCADE," +
            "claimed INTEGER NOT NULL DEFAULT 0 CHECK(claimed IN(0,1))," +
            "PRIMARY KEY(run_id,seat),UNIQUE(run_id,character_id));" +
            "CREATE TABLE IF NOT EXISTS altar_entries(character_id INTEGER NOT NULL REFERENCES characters(character_id) ON DELETE CASCADE," +
            "day INTEGER NOT NULL,count INTEGER NOT NULL CHECK(count BETWEEN 1 AND 4294967295),PRIMARY KEY(character_id,day));" +
            "CREATE TABLE IF NOT EXISTS altar_records(character_id INTEGER PRIMARY KEY REFERENCES characters(character_id) ON DELETE CASCADE," +
            "round INTEGER NOT NULL,time INTEGER NOT NULL);");
    }

    /// <summary>
    /// 读取角色极限祭坛当日与本周（周一凌晨 06:00 重置）入场次数。
    /// </summary>
    public bool ReadAltarEntryCounts(long character, out uint daily, out uint weekly)
    {
        daily = 0;
        weekly = 0;
        lock (_mutex)
        {
            if (_db is null || character <= 0 || !EnsureAltarRewardSchemaLocked())
                return false;

            long day = ExperienceAndFatigueRules.CurrentGameDay();
            // A66 CCharacBloodDungeon::ResetDaily 每周一重置周计数
            long weekday = ((day + 3) % 7 + 7) % 7;
            long monday = day - weekday;

            using var read = Prepare(
                "SELECT COALESCE(SUM(CASE WHEN day=?2 THEN count ELSE 0 END),0),COALESCE(SUM(count),0) " +
                "FROM altar_entries WHERE character_id=?1 AND day BETWEEN ?3 AND ?2;");
            if (!read.IsValid)
                return false;

            read.BindInt64(1, character);
            read.BindInt64(2, day);
            read.BindInt64(3, monday);
            if (!read.StepRow())
                return false;

            long d = read.ColInt64(0);
            long w = read.ColInt64(1);
            if (d < 0 || d > uint.MaxValue || w < 0 || w > uint.MaxValue)
                return false;

            daily = (uint)d;
            weekly = (uint)w;
            return true;
        }
    }

    /// <summary>
    /// 分配极限祭坛对局实例并可选扣除阶梯入场费与累加当日入场计数。
    /// </summary>
    [OverloadResolutionPriority(1)]
    public bool AllocateAltarRewardRun(
        ReadOnlySpan<(long AccountId, long CharacterId)> members,
        out long run,
        AltarAdmissionRules? admission = null,
        Span<uint> entries = default)
    {
        run = 0;
        if (!entries.IsEmpty)
        {
            if (entries.Length < 4)
                return false;
            entries[..4].Clear();
        }

        if (members.Length != 4)
            return false;

        Span<uint> pendingEntries = stackalloc uint[4];
        lock (_mutex)
        {
            if (_db is null || !EnsureAltarRewardSchemaLocked())
                return false;

            using var sp = Savepoint("altar_run");
            if (!sp.Ok)
                return false;

            if (!Exec("INSERT INTO altar_reward_runs DEFAULT VALUES;"))
                return false;

            long pending = LastInsertRowId();
            long entryDay = ExperienceAndFatigueRules.CurrentGameDay();
            uint count = 0;

            for (int seat = 0; seat < 4; seat++)
            {
                (long account, long character) = members[seat];
                if (account == 0 && character == 0)
                    continue;
                if (account <= 0 || character <= 0)
                    return false;

                using (var insert = Prepare(
                    "INSERT INTO altar_reward_members(run_id,seat,account_id,character_id) " +
                    "SELECT ?1,?2,?3,character_id FROM characters WHERE account_id=?3 AND character_id=?4;"))
                {
                    if (!insert.IsValid)
                        return false;
                    insert.BindInt64(1, pending);
                    insert.BindInt(2, seat);
                    insert.BindInt64(3, account);
                    insert.BindInt64(4, character);
                    if (!insert.StepDone() || Changes() != 1)
                        return false;
                }

                if (admission is not null)
                {
                    byte level;
                    uint used;
                    using (var current = Prepare(
                        "SELECT c.level,COALESCE(e.count,0) FROM characters c LEFT JOIN altar_entries e " +
                        "ON e.character_id=c.character_id AND e.day=?2 WHERE c.character_id=?1;"))
                    {
                        if (!current.IsValid)
                            return false;
                        current.BindInt64(1, character);
                        current.BindInt64(2, entryDay);
                        if (!current.StepRow())
                            return false;
                        level = current.ColByte(0);
                        used = current.ColUInt(1);
                    }

                    if (used >= AltarAdmissionRules.DailyEntryLimit ||
                        used == uint.MaxValue ||
                        !admission.Fee(level, used, out uint fee) ||
                        AdjustGoldInStoreItemSavepointLocked(character, 0, fee, out _) != StoreItemResult.Ok)
                    {
                        return false;
                    }

                    using (var counter = Prepare(
                        "INSERT INTO altar_entries(character_id,day,count) VALUES(?1,?2,1) " +
                        "ON CONFLICT(character_id,day) DO UPDATE SET count=count+1;"))
                    {
                        if (!counter.IsValid)
                            return false;
                        counter.BindInt64(1, character);
                        counter.BindInt64(2, entryDay);
                        if (!counter.StepDone())
                            return false;
                    }

                    pendingEntries[seat] = used + 1;
                }

                count++;
            }

            if (count == 0 || !sp.Release())
                return false;

            run = pending;
            if (!entries.IsEmpty)
                pendingEntries.CopyTo(entries[..4]);
            return true;
        }
    }

    /// <summary>
    /// 分配极限祭坛对局实例（列表与可选数组输出重载）。
    /// </summary>
    public bool AllocateAltarRewardRun(
        IReadOnlyList<(long AccountId, long CharacterId)> members,
        out long run,
        AltarAdmissionRules? admission = null,
        uint[]? entries = null)
    {
        run = 0;
        if (members is null || members.Count != 4 || (entries is not null && entries.Length < 4))
            return false;

        Span<(long AccountId, long CharacterId)> span = [members[0], members[1], members[2], members[3]];
        return entries is null
            ? AllocateAltarRewardRun(span, out run, admission, Span<uint>.Empty)
            : AllocateAltarRewardRun(span, out run, admission, entries.AsSpan(0, 4));
    }

    /// <summary>
    /// 更新角色极限祭坛最高通关回合与最短耗时纪录并返回个人最佳纪录。
    /// </summary>
    public bool UpdateAltarRecord(long account, long character, byte round, uint time, out uint bestRound, out uint bestTime)
    {
        bestRound = 0;
        bestTime = 0;
        lock (_mutex)
        {
            if (_db is null || !EnsureAltarRewardSchemaLocked())
                return false;

            using var sp = Savepoint("altar_record");
            if (!sp.Ok)
                return false;

            using (var update = Prepare(
                "INSERT INTO altar_records(character_id,round,time) SELECT character_id,?3,?4 FROM characters " +
                "WHERE character_id=?1 AND account_id=?2 ON CONFLICT(character_id) DO UPDATE SET round=excluded.round,time=excluded.time " +
                "WHERE excluded.round>round OR (excluded.round=round AND excluded.time<time);"))
            {
                if (!update.IsValid)
                    return false;
                update.BindInt64(1, character);
                update.BindInt64(2, account);
                update.BindInt(3, round);
                update.BindInt64(4, time);
                if (!update.StepDone())
                    return false;
            }

            uint rounds;
            uint milliseconds;
            using (var read = Prepare(
                "SELECT r.round,r.time FROM altar_records r JOIN characters c USING(character_id) WHERE r.character_id=?1 AND c.account_id=?2;"))
            {
                if (!read.IsValid)
                    return false;
                read.BindInt64(1, character);
                read.BindInt64(2, account);
                if (!read.StepRow())
                    return false;
                rounds = (uint)read.ColInt(0);
                milliseconds = read.ColUInt(1);
            }

            if (!sp.Release())
                return false;

            bestRound = rounds;
            bestTime = milliseconds;
            return true;
        }
    }

    /// <summary>
    /// 幂等发放极限祭坛通关金币、经验与道具奖励（背包满时自动转系统邮件）。
    /// </summary>
    public StoreItemResult StoreAltarReward(
        long account,
        long character,
        long run,
        IReadOnlyList<QuestItemGrant> grants,
        uint gold,
        uint experience,
        IReadOnlyList<uint> thresholds,
        List<CharacterItem> delivered,
        out uint balance)
    {
        balance = 0;
        if (delivered is null)
            return StoreItemResult.Invalid;
        delivered.Clear();

        if (account <= 0 || character <= 0 || run <= 0 || grants is null || grants.Count > 255 ||
            gold > int.MaxValue || experience > 1_000_000u)
        {
            return StoreItemResult.Invalid;
        }

        MentorOnlineHint mentorHint = gold != 0 ? ProbeMentorOnlineUnlocked(character) : default;

        lock (_mutex)
        {
            if (_db is null || !EnsureAltarRewardSchemaLocked())
                return StoreItemResult.DatabaseError;

            using var sp = Savepoint("altar_reward");
            if (!sp.Ok)
                return StoreItemResult.DatabaseError;

            uint seat;
            bool claimed;
            uint pendingBalance;
            using (var member = Prepare(
                "SELECT r.seat,r.claimed,c.gold FROM altar_reward_members r JOIN characters c " +
                "ON c.character_id=r.character_id AND c.account_id=r.account_id " +
                "WHERE r.run_id=?1 AND r.account_id=?2 AND r.character_id=?3;"))
            {
                if (!member.IsValid)
                    return StoreItemResult.DatabaseError;
                member.BindInt64(1, run);
                member.BindInt64(2, account);
                member.BindInt64(3, character);
                int stepStatus = member.Step();
                if (stepStatus != raw.SQLITE_ROW)
                    return stepStatus == raw.SQLITE_DONE ? StoreItemResult.Invalid : StoreItemResult.DatabaseError;

                seat = (uint)member.ColInt(0);
                claimed = member.ColInt(1) != 0;
                pendingBalance = member.ColUInt(2);
            }

            if (claimed)
            {
                if (!sp.Release())
                    return StoreItemResult.DatabaseError;
                balance = pendingBalance;
                return StoreItemResult.Ok;
            }

            StoreItemResult goldStatus = AdjustGoldInStoreItemSavepointLocked(character, gold, 0, out pendingBalance);
            if (goldStatus != StoreItemResult.Ok)
                return goldStatus;

            var pendingItems = new List<CharacterItem>();
            for (int index = 0; index < grants.Count; index++)
            {
                QuestItemGrant grant = grants[index];
                if (grant is null)
                    return StoreItemResult.Invalid;

                CharacterItem item = grant.Item.Clone();
                if (item.ItemKey == 0 || item.ItemCount == 0)
                    return StoreItemResult.Invalid;

                var itemStored = new List<CharacterItem>();
                StoreItemResult itemStatus = StoreItemSplitLocked(
                    character,
                    item,
                    grant.Begin,
                    grant.End,
                    grant.Stackable,
                    grant.StackLimit,
                    itemStored,
                    grant.ExtraStackBegin,
                    grant.ExtraStackEnd);

                if (itemStatus == StoreItemResult.Full)
                {
                    var mail = new MailAttachment
                    {
                        Item = item,
                        Sender = "Dungeon",
                        Subject = "Altar reward",
                    };
                    string key = $"altar:{run}:{seat}:{index}";
                    if (!CreateSystemMail(character, key, mail))
                        return StoreItemResult.DatabaseError;
                }
                else if (itemStatus != StoreItemResult.Ok)
                {
                    return itemStatus;
                }
                else
                {
                    pendingItems.AddRange(itemStored);
                }
            }

            if (experience != 0)
            {
                List<uint> thresholdList = thresholds as List<uint> ?? (thresholds is not null ? [.. thresholds] : []);
                if (!AddExperience(character, experience, out _, thresholdList, out _))
                    return StoreItemResult.DatabaseError;
            }

            if (gold != 0 && !RecordMentorContributionLocked(character, gold, 0, mentorHint))
                return StoreItemResult.DatabaseError;

            using (var claim = Prepare(
                "UPDATE altar_reward_members SET claimed=1 WHERE run_id=?1 AND character_id=?2 AND claimed=0;"))
            {
                if (!claim.IsValid)
                    return StoreItemResult.DatabaseError;
                claim.BindInt64(1, run);
                claim.BindInt64(2, character);
                if (!claim.StepDone() || Changes() != 1)
                    return StoreItemResult.DatabaseError;
            }

            if (!sp.Release())
                return StoreItemResult.DatabaseError;

            balance = pendingBalance;
            delivered.AddRange(pendingItems);
            return StoreItemResult.Ok;
        }
    }

    /// <summary>
    /// 幂等发放极限祭坛奖励（out List 重载）。
    /// </summary>
    public StoreItemResult StoreAltarReward(
        long account,
        long character,
        long run,
        IReadOnlyList<QuestItemGrant> grants,
        uint gold,
        uint experience,
        IReadOnlyList<uint> thresholds,
        out List<CharacterItem> delivered,
        out uint balance)
    {
        delivered = [];
        return StoreAltarReward(account, character, run, grants, gold, experience, thresholds, delivered, out balance);
    }

    /// <summary>
    /// 1:1 对应 C++ StoreItemLocked 在 itemKey == 0 且传入 balanceOut 指针时的纯金币增减子事务。
    /// </summary>
    private StoreItemResult AdjustGoldInStoreItemSavepointLocked(
        long characterId,
        uint goldCredit,
        uint goldCost,
        out uint balanceOut)
    {
        balanceOut = 0;
        if (_db is null)
            return StoreItemResult.DatabaseError;
        if (characterId <= 0)
            return StoreItemResult.Invalid;

        using var sp = Savepoint("store_item");
        if (!sp.Ok)
            return StoreItemResult.DatabaseError;

        using var updateGold = Prepare(
            "UPDATE characters SET gold=gold+?2-?3,updated_at=CURRENT_TIMESTAMP " +
            "WHERE character_id=?1 AND gold>=?3 AND gold+?2-?3 BETWEEN 0 AND 2147483647;");
        using var readGold = Prepare("SELECT gold FROM characters WHERE character_id=?1;");
        if (!updateGold.IsValid || !readGold.IsValid)
            return StoreItemResult.DatabaseError;

        updateGold.BindInt64(1, characterId);
        updateGold.BindInt64(2, goldCredit);
        updateGold.BindInt64(3, goldCost);
        if (!updateGold.StepDone() || Changes() != 1)
            return StoreItemResult.Invalid;

        readGold.BindInt64(1, characterId);
        if (!readGold.StepRow())
            return StoreItemResult.DatabaseError;

        uint balance = readGold.ColUInt(0);
        readGold.Reset();
        if (!sp.Release())
            return StoreItemResult.DatabaseError;

        balanceOut = balance;
        return StoreItemResult.Ok;
    }

    /// <summary>
    /// 核验账号在指定时刻是否拥有生效中的黑钻特权（对应 GameServices::RollClearCards 中的 LoadPremiums + PremiumActive）。
    /// </summary>
    internal bool TryCheckBlackDiamondActive(long accountId, long now, out bool active)
    {
        active = false;
        lock (_mutex)
        {
            if (_db is null || accountId <= 0)
                return false;

            using var query = Prepare(
                "SELECT service_id,expires_at FROM account_premiums WHERE account_id=?1 AND service_id<>44 " +
                "UNION ALL SELECT 44,9223372036854775807 FROM accounts WHERE account_id=?1 AND qq_pc_room=1 ORDER BY 1;");
            if (!query.IsValid)
                return false;

            query.BindInt64(1, accountId);
            var states = new List<PremiumState>();
            int status;
            while ((status = query.Step()) == raw.SQLITE_ROW)
                states.Add(new PremiumState(query.ColUShort(0), query.ColInt64(1)));

            if (status != raw.SQLITE_DONE)
                return false;

            active = PremiumRules.PremiumActive(states, PremiumKind.BlackDiamond, now);
            return true;
        }
    }
}
