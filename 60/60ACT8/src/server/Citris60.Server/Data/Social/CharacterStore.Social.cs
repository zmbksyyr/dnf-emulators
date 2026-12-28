using System.Runtime.CompilerServices;
using SQLitePCL;

namespace Citris60.Server;

/// <summary>
/// 好友列表、账号黑名单与声望衰减、私聊屏蔽检查及组队带刷 COF 指数持久化
/// （对应 data/friend_store.cpp、data/blacklist_store.cpp、data/cof_store.cpp）。
/// </summary>
public sealed partial class CharacterStore
{
    public byte ChangeFriend(long account, long character, string name, bool remove, out FriendEntry entry)
    {
        entry = new FriendEntry();
        if (!TryNormalizeClientName(name, 30, out string decoded))
            return 1;

        lock (_mutex)
        {
            if (_db is null)
                return 21;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return 21;

            using var query = Prepare(
                "SELECT t.character_id,t.level,t.job,t.grow_type,t.awakening_type," +
                "a.gm_enabled,owner.gm_enabled,EXISTS(SELECT 1 FROM character_friends WHERE character_id=?2 AND friend_id=t.character_id)," +
                "(SELECT count(*) FROM character_friends WHERE character_id=?2) FROM characters t " +
                "JOIN accounts a ON a.account_id=t.account_id JOIN characters c ON c.character_id=?2 AND c.account_id=?3 " +
                "JOIN accounts owner ON owner.account_id=c.account_id WHERE t.name=?1;");
            if (!query.IsValid)
                return 21;

            query.BindText(1, decoded);
            query.BindInt64(2, character);
            query.BindInt64(3, account);
            if (!query.StepRow())
                return 1;

            long targetId = query.ColInt64(0);
            if (targetId == character || targetId <= 0 || targetId > uint.MaxValue)
                return 1;

            var candidate = new FriendEntry
            {
                CharacterId = targetId,
                Name = decoded,
                Level = query.ColUShort(1),
                Job = query.ColByte(2),
                Grow = (byte)(query.ColInt(3) | (query.ColInt(4) << 4)),
            };

            if (!remove && query.ColInt(5) != 0 && query.ColInt(6) == 0)
                return 90;

            bool exists = query.ColInt(7) != 0;
            if (remove && !exists)
                return 21;
            if (!remove && exists)
                return 18;
            if (!remove && query.ColInt(8) >= 32)
                return 4;
            query.Reset();

            using var change = Prepare(remove
                ? "DELETE FROM character_friends WHERE character_id=?1 AND friend_id=?2;"
                : "INSERT INTO character_friends(character_id,friend_id) VALUES(?1,?2);");
            if (!change.IsValid)
                return 21;

            change.BindInt64(1, character);
            change.BindInt64(2, candidate.CharacterId);
            if (!change.StepDone() || Changes() != 1)
                return 21;

            if (!remove)
            {
                using var unblock = Prepare("DELETE FROM account_blacklist WHERE account_id=?1 AND target_character=?2;");
                if (!unblock.IsValid)
                    return 21;
                unblock.BindInt64(1, account);
                unblock.BindInt64(2, candidate.CharacterId);
                if (!unblock.StepDone())
                    return 21;

                if (Changes() != 0)
                {
                    if (!ReadBlacklistPointsLocked(candidate.CharacterId, out _))
                        return 21;

                    using var reputation = Prepare(
                        "UPDATE character_blacklist_reputation SET black_point=black_point-1 WHERE character_id=?1 AND black_point>offset_point;");
                    if (!reputation.IsValid)
                        return 21;
                    reputation.BindInt64(1, candidate.CharacterId);
                    if (!reputation.StepDone())
                        return 21;
                }
            }

            if (!tx.Commit())
                return 21;

            entry = candidate;
            return 0;
        }
    }

    public byte ChangeFriend(long account, long character, string name, bool remove, FriendEntry entry)
    {
        if (entry is null)
            return 21;

        byte err = ChangeFriend(account, character, name, remove, out FriendEntry parsed);
        entry.CharacterId = parsed.CharacterId;
        entry.Name = parsed.Name;
        entry.Level = parsed.Level;
        entry.Job = parsed.Job;
        entry.Grow = parsed.Grow;
        entry.BlocksOwner = parsed.BlocksOwner;
        return err;
    }

    public bool ListFriends(long character, List<FriendEntry> entries)
    {
        if (entries is null)
            return false;

        lock (_mutex)
        {
            entries.Clear();
            if (_db is null || character <= 0)
                return false;

            using var query = Prepare(
                "SELECT c.character_id,c.name,c.level,c.job,c.grow_type,c.awakening_type, " +
                "EXISTS(SELECT 1 FROM account_blacklist b WHERE b.account_id=c.account_id AND b.target_character=?1) " +
                "FROM character_friends f JOIN characters c ON c.character_id=f.friend_id WHERE f.character_id=?1 ORDER BY c.character_id;");
            if (!query.IsValid)
                return false;

            query.BindInt64(1, character);
            int result;
            while ((result = query.Step()) == raw.SQLITE_ROW)
            {
                long friendId = query.ColInt64(0);
                if (query.ColIsNull(1) ||
                    friendId <= 0 ||
                    friendId > uint.MaxValue ||
                    entries.Count >= 32 ||
                    !TryValidateDbClientText(query.ColText(1), 29, allowEmpty: false, out string friendName))
                {
                    entries.Clear();
                    return false;
                }

                entries.Add(new FriendEntry
                {
                    CharacterId = friendId,
                    Name = friendName,
                    Level = query.ColUShort(2),
                    Job = query.ColByte(3),
                    Grow = (byte)(query.ColInt(4) | (query.ColInt(5) << 4)),
                    BlocksOwner = query.ColInt(6) != 0,
                });
            }

            if (result != raw.SQLITE_DONE)
            {
                entries.Clear();
                return false;
            }
            return true;
        }
    }

    public bool PrivateChatBlocked(long sender, long recipient, out bool blocked)
    {
        blocked = true;
        lock (_mutex)
        {
            if (_db is null || sender <= 0 || recipient <= 0)
                return false;

            using var query = Prepare(
                "SELECT " +
                "(sa.gm_enabled=0 AND EXISTS(SELECT 1 FROM account_blacklist " +
                "WHERE account_id=r.account_id AND target_character=s.character_id)) OR " +
                "(ra.gm_enabled=0 AND EXISTS(SELECT 1 FROM account_blacklist " +
                "WHERE account_id=s.account_id AND target_character=r.character_id)) " +
                "FROM characters s JOIN accounts sa ON sa.account_id=s.account_id " +
                "JOIN characters r ON r.character_id=?2 JOIN accounts ra ON ra.account_id=r.account_id " +
                "WHERE s.character_id=?1;");
            if (!query.IsValid)
                return false;

            query.BindInt64(1, sender);
            query.BindInt64(2, recipient);
            if (!query.StepRow())
                return false;

            blocked = query.ColInt(0) != 0;
            return true;
        }
    }

    public byte UpdateBlacklist(long account, long character, string name, bool remove)
    {
        if (account <= 0 || character <= 0 || !TryNormalizeClientName(name, 30, out string stored))
            return 76;

        lock (_mutex)
        {
            if (_db is null)
                return 19;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return 19;

            using var target = Prepare(
                "SELECT c.character_id,a.gm_enabled FROM characters c JOIN accounts a " +
                "ON a.account_id=c.account_id WHERE c.name=?1 AND EXISTS(SELECT 1 FROM characters " +
                "WHERE character_id=?2 AND account_id=?3);");
            if (!target.IsValid)
                return 19;

            target.BindText(1, stored);
            target.BindInt64(2, character);
            target.BindInt64(3, account);
            int result = target.Step();
            if (result != raw.SQLITE_ROW)
                return result == raw.SQLITE_DONE ? (byte)76 : (byte)19;

            long id = target.ColInt64(0);
            bool gm = target.ColInt(1) != 0;
            target.Reset();

            if (id == character)
                return 76;
            if (!remove && gm)
                return 90;

            using var existing = Prepare(
                "SELECT EXISTS(SELECT 1 FROM account_blacklist WHERE account_id=?1 " +
                "AND target_character=?2),(SELECT COUNT(*) FROM account_blacklist WHERE account_id=?1);");
            if (!existing.IsValid)
                return 19;

            existing.BindInt64(1, account);
            existing.BindInt64(2, id);
            if (!existing.StepRow())
                return 19;

            bool present = existing.ColInt(0) != 0;
            int count = existing.ColInt(1);
            existing.Reset();

            if (remove && !present)
                return 75;
            if (!remove && present)
                return 74;
            if (!remove && count >= 10)
                return 78;

            using var change = Prepare(remove
                ? "DELETE FROM account_blacklist WHERE account_id=?1 AND target_character=?2;"
                : "INSERT INTO account_blacklist(account_id,target_character,created_at) VALUES(?1,?2,CAST(strftime('%s','now') AS INTEGER));");
            if (!change.IsValid)
                return 19;

            change.BindInt64(1, account);
            change.BindInt64(2, id);
            if (!change.StepDone() || Changes() != 1)
                return 19;

            if (!remove)
            {
                using var erase = Prepare(
                    "DELETE FROM character_friends WHERE friend_id=?2 AND character_id IN(SELECT character_id FROM characters WHERE account_id=?1);");
                if (!erase.IsValid)
                    return 19;
                erase.BindInt64(1, account);
                erase.BindInt64(2, id);
                if (!erase.StepDone())
                    return 19;
            }

            if (!ReadBlacklistPointsLocked(id, out _))
                return 19;

            using var reputation = Prepare(remove
                ? "UPDATE character_blacklist_reputation SET black_point=black_point-1 " +
                  "WHERE character_id=?1 AND black_point>offset_point;"
                : "INSERT INTO character_blacklist_reputation(character_id,black_point,total_point) VALUES(?1,1,1) " +
                  "ON CONFLICT(character_id) DO UPDATE SET black_point=black_point+1," +
                  "total_point=CASE WHEN total_point<2147483647 THEN total_point+1 ELSE total_point END;");
            if (!reputation.IsValid)
                return 19;
            reputation.BindInt64(1, id);
            if (!reputation.StepDone())
                return 19;

            using var start = Prepare(
                "UPDATE character_blacklist_reputation SET problem_child_time=CAST(strftime('%s','now') AS INTEGER) " +
                "WHERE character_id=?1 AND problem_child_time=0 AND black_point-offset_point>=100;");
            if (!start.IsValid)
                return 19;
            start.BindInt64(1, id);
            if (!start.StepDone() || !tx.Commit())
                return 19;

            return 0;
        }
    }

    public bool ListBlacklist(long account, List<BlacklistEntry> rows)
    {
        if (rows is null)
            return false;

        rows.Clear();
        lock (_mutex)
        {
            if (_db is null || account <= 0)
                return false;

            using var query = Prepare(
                "SELECT c.name,b.created_at FROM account_blacklist b JOIN characters c " +
                "ON c.character_id=b.target_character WHERE b.account_id=?1 ORDER BY b.created_at,b.target_character;");
            if (!query.IsValid)
                return false;

            query.BindInt64(1, account);
            int status;
            while ((status = query.Step()) == raw.SQLITE_ROW)
            {
                if (rows.Count >= 10 || !TryValidateDbClientText(query.ColText(0), 30, allowEmpty: false, out string targetName))
                {
                    rows.Clear();
                    return false;
                }

                rows.Add(new BlacklistEntry
                {
                    Name = targetName,
                    CreatedAt = query.ColInt64(1),
                });
            }

            if (status != raw.SQLITE_DONE)
            {
                rows.Clear();
                return false;
            }
            return true;
        }
    }

    internal bool ReadBlacklistPointsLocked(long character, out uint points, bool persistDecay = true)
    {
        points = 0;
        using var query = Prepare(
            "SELECT black_point,offset_point,problem_child_time FROM character_blacklist_reputation WHERE character_id=?1;");
        if (!query.IsValid)
            return false;

        query.BindInt64(1, character);
        int result = query.Step();
        if (result == raw.SQLITE_DONE)
            return true;
        if (result != raw.SQLITE_ROW)
            return false;

        long black = query.ColInt64(0);
        long offset = query.ColInt64(1);
        long since = query.ColInt64(2);
        query.Reset();

        long period = (long)_blacklistDecayDays * 86400L;
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (since != 0 && period != 0 && now > since && now - since > period && black > offset)
        {
            long cycles = (now - since) / period;
            long remaining = black - offset;
            long reduction = _blacklistDecayPoints != 0 &&
                             cycles >= (remaining + _blacklistDecayPoints - 1L) / _blacklistDecayPoints
                ? remaining
                : cycles * _blacklistDecayPoints;

            offset += reduction;
            since = offset == black ? 0L : since + cycles * period;

            if (persistDecay)
            {
                using var update = Prepare(
                    "UPDATE character_blacklist_reputation SET offset_point=?2,problem_child_time=?3 WHERE character_id=?1;");
                if (!update.IsValid)
                    return false;

                update.BindInt64(1, character);
                update.BindInt64(2, offset);
                update.BindInt64(3, since);
                if (!update.StepDone())
                    return false;
            }
        }

        points = (uint)(black - offset);
        return true;
    }

    /// <summary>s258b：读取角色累计被拉黑次数（total_point，只增不减；解除拉黑 / 黑名单衰减都不扣）。</summary>
    public uint GetBlacklistPoints(long character)
    {
        lock (_mutex)
        {
            if (_db is null || character <= 0)
                return 0;
            using var query = Prepare(
                "SELECT total_point FROM character_blacklist_reputation WHERE character_id=?1;");
            if (!query.IsValid)
                return 0;
            query.BindInt64(1, character);
            int result = query.Step();
            if (result == raw.SQLITE_DONE)
                return 0;
            if (result != raw.SQLITE_ROW)
                return 0;
            long total = query.ColInt64(0);
            return total <= 0 ? 0u : (uint)Math.Min(total, 2147483647L);
        }
    }

    internal bool ReadCofPointsLocked(long character, out uint points)
    {
        points = 0;
        using var query = Prepare(
            "SELECT COALESCE(p.points,0) FROM characters c LEFT JOIN character_cof p " +
            "ON p.character_id=c.character_id WHERE c.character_id=?1;");
        if (!query.IsValid)
            return false;

        query.BindInt64(1, character);
        if (!query.StepRow())
            return false;

        points = query.ColUInt(0);
        return true;
    }

    public bool ReadCofPoints(long character, out uint points)
    {
        points = 0;
        lock (_mutex)
            return _db is not null && ReadCofPointsLocked(character, out points);
    }

    public bool AdvanceCofRoom(long[] characters, uint[] points, out bool carrying)
    {
        carrying = false;
        if (characters is null || points is null || characters.Length != 4 || points.Length != 4)
            return false;
        return AdvanceCofRoom(characters.AsSpan(), points.AsSpan(), out carrying);
    }

    [OverloadResolutionPriority(1)]
    public bool AdvanceCofRoom(ReadOnlySpan<long> characters, Span<uint> points, out bool carrying)
    {
        carrying = false;
        if (characters.Length != 4 || points.Length != 4)
            return false;

        lock (_mutex)
        {
            if (_db is null)
                return false;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            Span<uint> levels = stackalloc uint[4];
            Span<long> guilds = stackalloc long[4];
            Span<long> mentors = stackalloc long[4];
            int count = 0;

            for (int i = 0; i < 4; i++)
            {
                long id = characters[i];
                if (id == 0)
                    continue;
                if (id < 0)
                    return false;

                for (int k = 0; k < i; k++)
                {
                    if (characters[k] == id)
                        return false;
                }

                using var level = Prepare(
                    "SELECT c.level,COALESCE(g.guild_id,0),COALESCE(m.mentor_id,0) " +
                    "FROM characters c LEFT JOIN guild_members g ON g.character_id=c.character_id " +
                    "LEFT JOIN mentor_relations m ON m.student_id=c.character_id WHERE c.character_id=?1;");
                if (!level.IsValid)
                    return false;

                level.BindInt64(1, id);
                if (!level.StepRow())
                    return false;

                levels[i] = (uint)level.ColInt(0);
                guilds[i] = level.ColInt64(1);
                mentors[i] = level.ColInt64(2);
                count++;
            }

            if (count == 0)
                return false;

            bool anyCarrying = false;
            Span<uint> updated = stackalloc uint[4];

            for (int i = 0; i < 4; i++)
            {
                if (characters[i] == 0)
                    continue;

                bool carried = false;
                for (int j = 0; j < 4; j++)
                {
                    if (characters[j] == 0 || levels[j] <= levels[i] || levels[j] - levels[i] <= CofRules.LevelGap)
                        continue;
                    if ((guilds[i] != 0 && guilds[i] == guilds[j]) ||
                        mentors[i] == characters[j] ||
                        mentors[j] == characters[i])
                    {
                        continue;
                    }
                    carried = true;
                    break;
                }

                anyCarrying |= carried;
                if (!ReadCofPointsLocked(characters[i], out uint previous))
                    return false;

                updated[i] = carried
                    ? (uint)Math.Min((ulong)uint.MaxValue, (ulong)previous + CofRules.Increase)
                    : previous > CofRules.Decrease
                        ? previous - CofRules.Decrease
                        : 0u;

                using var save = Prepare(
                    "INSERT INTO character_cof(character_id,points) VALUES(?1,?2) " +
                    "ON CONFLICT(character_id) DO UPDATE SET points=excluded.points;");
                if (!save.IsValid)
                    return false;

                save.BindInt64(1, characters[i]);
                save.BindInt64(2, updated[i]);
                if (!save.StepDone())
                    return false;
            }

            if (!tx.Commit())
                return false;

            updated.CopyTo(points);
            carrying = anyCarrying;
            return true;
        }
    }
}
