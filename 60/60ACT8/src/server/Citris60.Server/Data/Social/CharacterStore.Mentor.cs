using System.Runtime.CompilerServices;
using SQLitePCL;

namespace Citris60.Server;

/// <summary>
/// 师徒系统拜师防环、名册读取、断绝冷却、亲密度推进、师徒加成经验与疲劳金币返还结算持久化
/// （对应 data/mentor_store.cpp、data/mentor_progress_store.cpp、data/mentor_reward_store.cpp）。
/// </summary>
public sealed partial class CharacterStore
{
    public byte JoinMentors(
        long firstAccount,
        long first,
        long secondAccount,
        long second,
        MentorRules rules,
        bool commit,
        out long upper)
    {
        upper = 0;
        lock (_mutex)
        {
            if (_db is null || rules is null || !rules.Valid || first <= 0 || second <= 0 || first == second)
                return 49;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return 3;

            Span<int> levels = stackalloc int[2];
            ReadOnlySpan<long> ids = [first, second];
            ReadOnlySpan<long> accounts = [firstAccount, secondAccount];

            for (int i = 0; i < 2; i++)
            {
                using var query = Prepare(
                    "SELECT c.level,a.gm_enabled FROM characters c JOIN accounts a ON a.account_id=c.account_id " +
                    "WHERE c.character_id=?1 AND c.account_id=?2;");
                if (!query.IsValid)
                    return 3;

                query.BindInt64(1, ids[i]);
                query.BindInt64(2, accounts[i]);
                if (!query.StepRow())
                    return 49;

                levels[i] = query.ColInt(0);
                if (i == 1 && query.ColInt(1) != 0)
                    return 90;
            }

            if (levels[0] == levels[1])
                return 44;

            int master = levels[0] > levels[1] ? 0 : 1;
            if (levels[master] < 18)
                return 46;
            if (levels[master] >= rules.Capacity.Length)
                return 3;

            long parent = ids[master];
            long child = ids[1 - master];
            long boundary = ExperienceAndFatigueRules.CurrentGameDay() * 86400L - 7200L;

            for (int i = 0; i < 2; i++)
            {
                using var activity = Prepare("SELECT registered_at,deleted_at FROM mentor_activity WHERE character_id=?1;");
                if (!activity.IsValid)
                    return 3;
                activity.BindInt64(1, ids[i]);
                int status = activity.Step();
                if (status == raw.SQLITE_ROW &&
                    (activity.ColInt64(0) >= boundary || activity.ColInt64(1) >= boundary - 2L * 86400L))
                {
                    return 55;
                }
                if (status != raw.SQLITE_ROW && status != raw.SQLITE_DONE)
                    return 3;
            }

            using var existing = Prepare("SELECT mentor_id FROM mentor_relations WHERE student_id=?1;");
            if (!existing.IsValid)
                return 3;
            existing.BindInt64(1, child);
            int state = existing.Step();
            if (state == raw.SQLITE_ROW)
                return master == 0 ? (byte)43 : (byte)53;
            if (state != raw.SQLITE_DONE)
                return 3;

            using var count = Prepare("SELECT count(*) FROM mentor_relations WHERE mentor_id=?1;");
            if (!count.IsValid)
                return 3;
            count.BindInt64(1, parent);
            if (!count.StepRow())
                return 3;
            if (count.ColInt64(0) >= rules.Capacity[levels[master]])
                return master == 0 ? (byte)52 : (byte)42;

            using var cycle = Prepare(
                "WITH RECURSIVE parents(id) AS (SELECT ?1 UNION SELECT mentor_id " +
                "FROM mentor_relations JOIN parents ON student_id=parents.id) SELECT 1 FROM parents WHERE id=?2;");
            if (!cycle.IsValid)
                return 3;
            cycle.BindInt64(1, parent);
            cycle.BindInt64(2, child);
            int cyclic = cycle.Step();
            if (cyclic == raw.SQLITE_ROW)
                return 50;
            if (cyclic != raw.SQLITE_DONE)
                return 3;

            if (commit)
            {
                using var insert = Prepare("INSERT INTO mentor_relations(student_id,mentor_id) VALUES(?1,?2);");
                if (!insert.IsValid)
                    return 3;
                insert.BindInt64(1, child);
                insert.BindInt64(2, parent);
                if (!insert.StepDone())
                    return 3;

                for (int i = 0; i < 2; i++)
                {
                    using var registered = Prepare(
                        "INSERT INTO mentor_activity(character_id,registered_at) VALUES(?1,CAST(strftime('%s','now') AS INTEGER)) " +
                        "ON CONFLICT(character_id) DO UPDATE SET registered_at=excluded.registered_at;");
                    if (!registered.IsValid)
                        return 3;
                    registered.BindInt64(1, ids[i]);
                    if (!registered.StepDone())
                        return 3;
                }

                if (!tx.Commit())
                    return 3;
            }
            else
            {
                tx.Rollback();
            }

            upper = parent;
            return 0;
        }
    }

    public bool ReadMentors(long character, List<MentorMember> members)
    {
        if (members is null)
            return false;

        lock (_mutex)
        {
            members.Clear();
            if (_db is null || character <= 0)
                return false;

            using var query = Prepare(
                "SELECT c.character_id,c.name,c.level,r.student_id=?1,r.experience " +
                "FROM mentor_relations r JOIN characters c ON c.character_id=CASE WHEN r.student_id=?1 " +
                "THEN r.mentor_id ELSE r.student_id END WHERE r.student_id=?1 OR r.mentor_id=?1 ORDER BY r.student_id=?1 DESC,c.character_id;");
            if (!query.IsValid)
                return false;

            query.BindInt64(1, character);
            int status;
            while ((status = query.Step()) == raw.SQLITE_ROW)
            {
                if (query.ColIsNull(1) || !TryValidateDbClientText(query.ColText(1), 30, allowEmpty: false, out string memberName))
                {
                    members.Clear();
                    return false;
                }

                members.Add(new MentorMember
                {
                    CharacterId = query.ColInt64(0),
                    Name = memberName,
                    Level = query.ColByte(2),
                    Upper = query.ColInt(3) != 0,
                    Experience = query.ColUInt(4),
                });
            }

            if (status != raw.SQLITE_DONE)
            {
                members.Clear();
                return false;
            }
            return true;
        }
    }

    public bool RemoveMentor(long account, long character, string name, out long peer, uint eventGoldFee = 0)
    {
        peer = 0;
        if (string.IsNullOrEmpty(name) || name.Contains('\0'))
            return false;

        string targetName = TryNormalizeClientName(name, 30, out string normalized) ? normalized : StripLeadingBom(name);
        if (string.IsNullOrEmpty(targetName))
            return false;

        lock (_mutex)
        {
            if (_db is null)
                return false;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            using var find = Prepare(
                "SELECT p.character_id FROM characters c JOIN characters p ON p.name=?3 " +
                "JOIN mentor_relations r ON (r.student_id=c.character_id AND r.mentor_id=p.character_id) OR " +
                "(r.mentor_id=c.character_id AND r.student_id=p.character_id) WHERE c.account_id=?1 AND c.character_id=?2;");
            if (!find.IsValid)
                return false;

            find.BindInt64(1, account);
            find.BindInt64(2, character);
            find.BindText(3, targetName);
            if (!find.StepRow())
                return false;
            long target = find.ColInt64(0);
            if (!find.StepDone())
                return false;
            find.Reset();

            // s257：活动 24「师徒情深与恩断义绝」—— 活动生效期间解除师徒关系，师徒双方各自向系统（神明）支付金币；
            // 两笔扣款与删除关系在同一事务里：任一方金币不足或扣款失败都直接返回 false（不删关系，回复 removed=0）。
            if (eventGoldFee > 0)
            {
                using var pay = Prepare("UPDATE characters SET gold=gold-?1 WHERE character_id=?2 AND gold>=?1;");
                if (!pay.IsValid)
                    return false;
                for (int i = 0; i < 2; i++)
                {
                    long payer = i == 0 ? character : target;
                    pay.Reset();
                    pay.BindInt64(1, eventGoldFee);
                    pay.BindInt64(2, payer);
                    if (!pay.StepDone() || Changes() != 1)
                    {
                        DnfLog.Info("event", $"mentor24 dissolve fee failed payer={payer} fee={eventGoldFee} (gold insufficient), relation kept");
                        return false;
                    }
                }
            }

            using var remove = Prepare("DELETE FROM mentor_relations WHERE (student_id=?1 AND mentor_id=?2) OR (student_id=?2 AND mentor_id=?1);");
            using var cooldown = Prepare(
                "INSERT INTO mentor_activity(character_id,deleted_at) VALUES(?1,CAST(strftime('%s','now') AS INTEGER)) " +
                "ON CONFLICT(character_id) DO UPDATE SET deleted_at=excluded.deleted_at;");
            if (!remove.IsValid || !cooldown.IsValid)
                return false;

            remove.BindInt64(1, character);
            remove.BindInt64(2, target);
            if (!remove.StepDone() || Changes() != 1)
                return false;

            cooldown.BindInt64(1, character);
            if (!cooldown.StepDone() || !tx.Commit())
                return false;

            peer = target;
            return true;
        }
    }

    public bool AdvanceMentorExperience(long character, IReadOnlyList<long> online, uint maximum)
    {
        if (online is null || maximum == 0 || maximum > int.MaxValue)
            return false;

        for (int i = 0; i < online.Count; i++)
        {
            long id = online[i];
            if (id == character)
                return false;
            for (int j = 0; j < i; j++)
            {
                if (online[j] == id)
                    return false;
            }
        }

        Func<long, bool>? onlineFn = CopyMentorOnlineCallback();
        bool selfOnline = onlineFn is not null && onlineFn(character);
        var activePeers = new List<long>();
        if (selfOnline)
        {
            foreach (long peerId in online)
            {
                if (onlineFn!(peerId))
                    activePeers.Add(peerId);
            }
        }

        lock (_mutex)
        {
            if (_db is null)
                return false;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            foreach (long peerId in activePeers)
            {
                using var update = Prepare(
                    "UPDATE mentor_relations SET experience=MIN(experience+1,?3) " +
                    "WHERE (student_id=?1 AND mentor_id=?2) OR (student_id=?2 AND mentor_id=?1);");
                if (!update.IsValid)
                    return false;

                update.BindInt64(1, character);
                update.BindInt64(2, peerId);
                update.BindInt64(3, maximum);
                if (!update.StepDone())
                    return false;
            }

            return tx.Commit();
        }
    }

    public bool AddExperienceWithMentor(
        long character,
        long upper,
        uint baseExp,
        uint mentorBase,
        MentorRules rules,
        bool minimumBonus,
        out uint bonus,
        out uint total,
        IReadOnlyList<uint> thresholds,
        out byte level)
    {
        bonus = 0;
        total = 0;
        level = 0;
        if (thresholds is null)
            return false;

        Func<long, bool>? onlineFn = CopyMentorOnlineCallback();
        bool upperOnline = upper > 0 && onlineFn is not null && onlineFn(upper);

        lock (_mutex)
        {
            if (_db is null)
                return false;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            uint calcBonus = 0;
            if (upperOnline)
            {
                if (rules is null || !rules.Valid)
                    return false;

                using var relation = Prepare("SELECT experience FROM mentor_relations WHERE student_id=?1 AND mentor_id=?2;");
                if (!relation.IsValid)
                    return false;

                relation.BindInt64(1, character);
                relation.BindInt64(2, upper);
                int status = relation.Step();
                if (status == raw.SQLITE_ROW)
                {
                    byte grade = SocialAndGuildRules.MentorExperienceLevel(rules, relation.ColUInt(0));
                    calcBonus = (uint)((ulong)mentorBase * grade / 100UL);
                    if (minimumBonus && grade != 0 && calcBonus == 0)
                        calcBonus = 1;
                }
                else if (status != raw.SQLITE_DONE)
                {
                    return false;
                }
            }

            var thresholdsList = thresholds as List<uint> ?? [.. thresholds];
            if ((ulong)baseExp + calcBonus > uint.MaxValue ||
                !AddExperienceLocked(character, baseExp + calcBonus, out uint updatedTotal, thresholdsList, out byte updatedLevel) ||
                !tx.Commit())
            {
                return false;
            }

            bonus = calcBonus;
            total = updatedTotal;
            level = updatedLevel;
            return true;
        }
    }

    internal Func<long, bool>? CopyMentorOnlineCallback()
    {
        lock (_mutex)
            return _mentorOnline;
    }

    internal MentorOnlineHint ProbeMentorOnlineUnlocked(long character)
    {
        if (character <= 0)
            return default;

        long mentorId;
        Func<long, bool>? online;
        lock (_mutex)
        {
            if (_db is null || !_mentorRules.Valid || _mentorOnline is null)
                return default;

            using var relation = Prepare("SELECT mentor_id FROM mentor_relations WHERE student_id=?1;");
            if (!relation.IsValid)
                return default;
            relation.BindInt64(1, character);
            if (!relation.StepRow())
                return default;

            mentorId = relation.ColInt64(0);
            online = _mentorOnline;
        }

        bool isOnline = mentorId > 0 && online is not null && online(mentorId);
        return new MentorOnlineHint(mentorId, isOnline);
    }

    [OverloadResolutionPriority(1)]
    internal MentorOnlineHint[] ProbePartyMentorsOnlineUnlocked(ReadOnlySpan<long> members)
    {
        var hints = new MentorOnlineHint[members.Length];
        for (int i = 0; i < members.Length; i++)
        {
            if (members[i] > 0)
                hints[i] = ProbeMentorOnlineUnlocked(members[i]);
        }
        return hints;
    }

    internal MentorOnlineHint[] ProbePartyMentorsOnlineUnlocked(long[] members)
        => members is null ? [] : ProbePartyMentorsOnlineUnlocked(members.AsSpan());

    internal bool RecordMentorContributionLocked(long character, uint gold, uint fatigue, MentorOnlineHint hint)
    {
        if ((gold == 0 && fatigue == 0) || !_mentorRules.Valid || _mentorOnline is null)
            return true;

        using var relation = Prepare("SELECT mentor_id FROM mentor_relations WHERE student_id=?1;");
        if (!relation.IsValid)
            return false;
        relation.BindInt64(1, character);
        int status = relation.Step();
        if (status == raw.SQLITE_DONE)
            return true;
        if (status != raw.SQLITE_ROW)
            return false;

        long upper = relation.ColInt64(0);
        relation.Reset();
        if (!hint.Online || hint.MentorId != upper)
            return true;

        using var record = Prepare(
            "INSERT INTO mentor_contributions(student_id,mentor_id,gold,fatigue) VALUES(?1,?2,?3,?4) " +
            "ON CONFLICT(student_id) DO UPDATE SET gold=gold+excluded.gold,fatigue=fatigue+excluded.fatigue " +
            "WHERE mentor_id=excluded.mentor_id;");
        if (!record.IsValid)
            return false;

        record.BindInt64(1, character);
        record.BindInt64(2, upper);
        record.BindInt64(3, gold);
        record.BindInt64(4, fatigue);
        return record.StepDone() && Changes() == 1;
    }

    public bool SettleMentorContributions(long character, List<MentorReward> rewards)
    {
        if (rewards is null)
            return false;

        rewards.Clear();
        if (character <= 0)
            return false;

        // 第一阶段：只读探测师父与同门师兄弟列表，释放库锁后再调用外部在线回调，斩断锁序环路。
        long candidateMentor;
        var candidateStudents = new List<long>();
        Func<long, bool>? online;
        lock (_mutex)
        {
            if (_db is null)
                return false;
            online = _mentorOnline;

            using var peek = Prepare("SELECT mentor_id FROM mentor_contributions WHERE student_id=?1;");
            if (!peek.IsValid)
                return false;
            peek.BindInt64(1, character);
            int peekStatus = peek.Step();
            if (peekStatus == raw.SQLITE_DONE)
                return true;
            if (peekStatus != raw.SQLITE_ROW)
                return false;

            candidateMentor = peek.ColInt64(0);
            peek.Reset();

            using var children = Prepare("SELECT student_id FROM mentor_relations WHERE mentor_id=?1;");
            if (!children.IsValid)
                return false;
            children.BindInt64(1, candidateMentor);
            int childRow;
            while ((childRow = children.Step()) == raw.SQLITE_ROW)
                candidateStudents.Add(children.ColInt64(0));
            if (childRow != raw.SQLITE_DONE)
                return false;
        }

        bool mentorIsOnline = candidateMentor > 0 && online is not null && online(candidateMentor);
        uint onlineStudents = 0;
        if (mentorIsOnline)
        {
            foreach (long sid in candidateStudents)
            {
                if (online!(sid))
                    onlineStudents++;
            }
        }

        lock (_mutex)
        {
            if (_db is null)
                return false;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            using var query = Prepare(
                "SELECT p.mentor_id,p.gold,p.fatigue,r.experience,c.name,u.level,u.account_id,u.used_fatigue,u.gold " +
                "FROM mentor_contributions p JOIN mentor_relations r ON r.student_id=p.student_id AND r.mentor_id=p.mentor_id " +
                "JOIN characters c ON c.character_id=p.student_id JOIN characters u ON u.character_id=p.mentor_id WHERE p.student_id=?1;");
            if (!query.IsValid)
                return false;

            query.BindInt64(1, character);
            int status = query.Step();
            if (status == raw.SQLITE_DONE)
                return tx.Commit();
            if (status != raw.SQLITE_ROW || !_mentorRules.Valid || _mentorOnline is null)
                return false;

            var reward = new MentorReward
            {
                CharacterId = query.ColInt64(0),
            };
            uint money = query.ColUInt(1);
            uint fatigue = query.ColUInt(2);
            byte grade = SocialAndGuildRules.MentorExperienceLevel(_mentorRules, query.ColUInt(3));
            string rawName = query.ColText(4);
            int level = query.ColInt(5);
            long account = query.ColInt64(6);
            long used = query.ColInt64(7);
            long balance = query.ColInt64(8);
            if (!TryValidateDbClientText(rawName, 30, allowEmpty: false, out string sourceName))
                return false;
            reward.Source = sourceName;
            query.Reset();

            if (mentorIsOnline && reward.CharacterId == candidateMentor)
            {
                if (level < 0 || level >= _mentorRules.Capacity.Length || _mentorRules.Capacity[level] == 0)
                    return false;

                float ratio = grade * 0.01f + (float)onlineStudents / _mentorRules.Capacity[level] * 0.05f;
                ulong requestedGold = (ulong)((double)money * ratio);
                uint requestedFatigue = (uint)((double)fatigue * ratio);
                if (balance < 0 || balance > int.MaxValue)
                    return false;

                reward.Gold = (uint)Math.Min(requestedGold, (ulong)(int.MaxValue - balance));
                if (requestedFatigue != 0 && _mentorRules.CharacterFatigueLimit != 0 && _mentorRules.AccountFatigueLimit != 0)
                {
                    long gameDay = ExperienceAndFatigueRules.CurrentGameDay();
                    using var daily = Prepare(
                        "SELECT COALESCE((SELECT amount FROM mentor_daily_fatigue WHERE character_id=?1 AND day=?3),0)," +
                        "COALESCE((SELECT amount FROM mentor_account_fatigue WHERE account_id=?2 AND day=?3),0);");
                    if (!daily.IsValid)
                        return false;
                    daily.BindInt64(1, reward.CharacterId);
                    daily.BindInt64(2, account);
                    daily.BindInt64(3, gameDay);
                    if (!daily.StepRow())
                        return false;

                    long remaining = Math.Max(
                        0L,
                        Math.Min(
                            (long)_mentorRules.CharacterFatigueLimit - daily.ColInt64(0),
                            (long)_mentorRules.AccountFatigueLimit - daily.ColInt64(1)));
                    reward.Fatigue = (ushort)Math.Min(remaining, Math.Min((long)requestedFatigue, used));
                    daily.Reset();

                    using var save = Prepare(
                        "INSERT INTO mentor_daily_fatigue(character_id,day,amount) VALUES(?1,?2,?3) " +
                        "ON CONFLICT(character_id) DO UPDATE SET amount=CASE WHEN day=excluded.day THEN amount+excluded.amount " +
                        "ELSE excluded.amount END,day=excluded.day;");
                    if (!save.IsValid)
                        return false;
                    save.BindInt64(1, reward.CharacterId);
                    save.BindInt64(2, gameDay);
                    save.BindInt(3, reward.Fatigue);
                    if (!save.StepDone())
                        return false;

                    using var saveAccount = Prepare(
                        "INSERT INTO mentor_account_fatigue(account_id,day,amount) VALUES(?1,?2,?3) " +
                        "ON CONFLICT(account_id) DO UPDATE SET amount=CASE WHEN day=excluded.day THEN amount+excluded.amount " +
                        "ELSE excluded.amount END,day=excluded.day;");
                    if (!saveAccount.IsValid)
                        return false;
                    saveAccount.BindInt64(1, account);
                    saveAccount.BindInt64(2, gameDay);
                    saveAccount.BindInt(3, reward.Fatigue);
                    if (!saveAccount.StepDone())
                        return false;
                }

                using var grant = Prepare(
                    "UPDATE characters SET gold=gold+?2,used_fatigue=used_fatigue-?3 " +
                    "WHERE character_id=?1 AND gold BETWEEN 0 AND 2147483647-?2 AND used_fatigue>=?3;");
                if (!grant.IsValid)
                    return false;
                grant.BindInt64(1, reward.CharacterId);
                grant.BindInt64(2, reward.Gold);
                grant.BindInt64(3, reward.Fatigue);
                if (!grant.StepDone() || Changes() != 1)
                    return false;
            }

            using var consume = Prepare("DELETE FROM mentor_contributions WHERE student_id=?1;");
            if (!consume.IsValid)
                return false;
            consume.BindInt64(1, character);
            if (!consume.StepDone() || !tx.Commit())
                return false;

            if (reward.Gold != 0 || reward.Fatigue != 0)
                rewards.Add(reward);

            return true;
        }
    }
}
