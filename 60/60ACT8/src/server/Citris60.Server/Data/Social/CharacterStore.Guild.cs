using System.Text;
using SQLitePCL;

namespace Citris60.Server;

/// <summary>
/// 公会创建、成员管理与禅让、名册查询、等级升级、公会技能学习与疲劳经验结算持久化
/// （对应 data/guild_store.cpp、data/guild_membership.cpp、data/guild_progress_store.cpp、data/guild_skill_store.cpp、data/guild_experience_store.cpp）。
/// </summary>
public sealed partial class CharacterStore
{
    private static readonly (int Count, float Weight)[] GuildMemberCountWeights =
    [
        (5, 1.99f), (20, 1.94f), (40, 1.87f), (60, 1.80f),
        (80, 1.74f), (100, 1.67f), (120, 1.60f), (140, 1.54f),
        (160, 1.47f), (180, 1.40f), (200, 1.33f), (220, 1.27f),
        (240, 1.20f), (260, 1.13f), (280, 1.07f), (300, 1.0f),
    ];

    public bool GuildIdentityAvailable(string value, bool address, out bool available)
    {
        available = false;
        lock (_mutex)
        {
            if (_db is null || string.IsNullOrEmpty(value) || value.Contains('\0'))
                return false;

            using var query = Prepare(address
                ? "SELECT 1 FROM guilds WHERE address=?1 COLLATE NOCASE LIMIT 1;"
                : "SELECT 1 FROM guilds WHERE name=?1 LIMIT 1;");
            if (!query.IsValid)
                return false;

            query.BindText(1, value);
            int status = query.Step();
            if (status != raw.SQLITE_ROW && status != raw.SQLITE_DONE)
                return false;

            available = status == raw.SQLITE_DONE;
            return true;
        }
    }

    public byte CreateGuild(
        long account,
        long character,
        string name,
        string address,
        uint cost,
        out uint guild,
        out uint gold)
    {
        guild = 0;
        gold = 0;

        lock (_mutex)
        {
            if (_db is null ||
                account <= 0 ||
                character <= 0 ||
                !IsValidUtf8Field(name, 88, allowEmpty: false) ||
                !IsValidUtf8Field(address, 12, allowEmpty: false) ||
                cost > int.MaxValue)
            {
                return 3;
            }

            using var tx = BeginWrite();
            if (!tx.Ok)
                return 3;

            using var owner = Prepare(
                "SELECT c.gold,EXISTS(SELECT 1 FROM guild_members m WHERE m.character_id=c.character_id) " +
                "FROM characters c WHERE c.account_id=?1 AND c.character_id=?2;");
            if (!owner.IsValid)
                return 3;

            owner.BindInt64(1, account);
            owner.BindInt64(2, character);
            if (!owner.StepRow())
                return 3;
            if (owner.ColInt(1) != 0)
                return 32;

            long balance = owner.ColInt64(0);
            if (balance < cost || balance > int.MaxValue)
                return 31;
            owner.Reset();

            using var identity = Prepare("INSERT INTO guilds(name,address) VALUES(?1,?2);");
            if (!identity.IsValid)
                return 3;
            identity.BindText(1, name);
            identity.BindText(2, address);
            if (!identity.StepDone())
                return (raw.sqlite3_errcode(_db!) & 0xFF) == raw.SQLITE_CONSTRAINT ? (byte)33 : (byte)3;

            long id = LastInsertRowId();
            if (id <= 0 || id > int.MaxValue)
                return 3;

            using var state = Prepare("INSERT INTO guild_state(guild_id,master) VALUES(?1,?2);");
            using var member = Prepare("INSERT INTO guild_members(character_id,guild_id,grade) VALUES(?2,?1,1);");
            using var debit = Prepare("UPDATE characters SET gold=gold-?3 WHERE account_id=?1 AND character_id=?2 AND gold>=?3;");
            if (!state.IsValid || !member.IsValid || !debit.IsValid)
                return 3;

            state.BindInt64(1, id);
            state.BindInt64(2, character);
            if (!state.StepDone())
                return 3;

            member.BindInt64(1, id);
            member.BindInt64(2, character);
            if (!member.StepDone())
                return 3;

            debit.BindInt64(1, account);
            debit.BindInt64(2, character);
            debit.BindInt64(3, cost);
            if (!debit.StepDone() || Changes() != 1 || !tx.Commit())
                return 3;

            guild = (uint)id;
            gold = (uint)(balance - cost);
            return 0;
        }
    }

    public bool ReadGuild(long character, out GuildState guild)
    {
        guild = new GuildState();
        lock (_mutex)
        {
            if (_db is null || character <= 0)
                return false;

            using var readTx = BeginRead();
            if (!readTx.Ok)
                return false;

            using var query = Prepare(
                "SELECT g.guild_id,g.name,g.address,s.master,s.level,s.experience,s.funds,s.skill_points,s.message,m.grade," +
                "(SELECT count(*) FROM guild_members t WHERE t.guild_id=g.guild_id)," +
                "(SELECT count(*) FROM guild_members t WHERE t.guild_id=g.guild_id AND t.grade=2),s.points " +
                "FROM guild_members m JOIN guilds g ON g.guild_id=m.guild_id JOIN guild_state s ON s.guild_id=g.guild_id " +
                "WHERE m.character_id=?1;");
            if (!query.IsValid)
                return false;

            query.BindInt64(1, character);
            int status = query.Step();
            if (status == raw.SQLITE_DONE)
                return true;
            if (status != raw.SQLITE_ROW)
                return false;

            long members = query.ColInt64(10);
            long deputies = query.ColInt64(11);
            if (members > ushort.MaxValue || deputies > byte.MaxValue)
                return false;

            var parsed = new GuildState
            {
                Id = query.ColUInt(0),
                Name = query.ColText(1),
                Address = query.ColText(2),
                Master = query.ColInt64(3),
                Level = query.ColByte(4),
                Experience = query.ColUInt(5),
                Funds = query.ColUInt(6),
                SkillPoints = query.ColUShort(7),
                Message = query.ColText(8),
                MemberGrade = query.ColByte(9),
                Members = (ushort)members,
                ViceMasters = (byte)deputies,
                Points = query.ColUInt(12),
            };
            query.Reset();

            if (!ReadGuildSkillsLocked(parsed.Id, parsed.Skills))
                return false;

            guild = parsed;
            return true;
        }
    }

    public bool ReadGuild(long character, GuildState guild)
    {
        if (guild is null)
            return false;
        if (!ReadGuild(character, out GuildState parsed))
            return false;

        guild.Id = parsed.Id;
        guild.Name = parsed.Name;
        guild.Address = parsed.Address;
        guild.Master = parsed.Master;
        guild.Level = parsed.Level;
        guild.Experience = parsed.Experience;
        guild.Funds = parsed.Funds;
        guild.SkillPoints = parsed.SkillPoints;
        guild.Message = parsed.Message;
        guild.MemberGrade = parsed.MemberGrade;
        guild.Members = parsed.Members;
        guild.ViceMasters = parsed.ViceMasters;
        guild.Points = parsed.Points;
        guild.Rank = parsed.Rank;
        guild.Skills.Clear();
        guild.Skills.AddRange(parsed.Skills);
        return true;
    }

    public bool ReadGuildRoster(long account, long character, out GuildRoster roster)
    {
        roster = new GuildRoster();
        lock (_mutex)
        {
            if (_db is null || account <= 0 || character <= 0)
                return false;

            using var query = Prepare(
                "SELECT g.guild_id,g.name,s.points,c.character_id,c.name,c.level,c.job,c.grow_type," +
                "c.awakening_type,m.grade,m.memo FROM characters owner JOIN guild_members own ON own.character_id=owner.character_id " +
                "JOIN guilds g ON g.guild_id=own.guild_id JOIN guild_state s ON s.guild_id=g.guild_id " +
                "JOIN guild_members m ON m.guild_id=g.guild_id JOIN characters c ON c.character_id=m.character_id " +
                "WHERE owner.account_id=?1 AND owner.character_id=?2 ORDER BY m.grade,c.character_id;");
            if (!query.IsValid)
                return false;

            query.BindInt64(1, account);
            query.BindInt64(2, character);

            var parsed = new GuildRoster();
            int status;
            while ((status = query.Step()) == raw.SQLITE_ROW)
            {
                if (query.ColIsNull(1) || query.ColIsNull(4) || query.ColIsNull(10))
                    return false;

                if (!TryValidateDbClientText(query.ColText(1), 30, allowEmpty: false, out string guildName) ||
                    !TryValidateDbClientText(query.ColText(4), 30, allowEmpty: false, out string memberName) ||
                    !TryValidateDbClientText(query.ColText(10), 20, allowEmpty: true, out string memo))
                {
                    return false;
                }

                parsed.Id = query.ColUInt(0);
                parsed.Name = guildName;
                parsed.Points = query.ColUInt(2);

                byte job = query.ColByte(6);
                if (job >= 7 || parsed.Members.Count >= ushort.MaxValue)
                    return false;

                parsed.Members.Add(new GuildRosterMember
                {
                    CharacterId = query.ColInt64(3),
                    Name = memberName,
                    Memo = memo,
                    Level = query.ColUShort(5),
                    Job = job,
                    Grow = (byte)(query.ColInt(7) | (query.ColInt(8) << 4)),
                    Grade = query.ColByte(9),
                });
            }

            if (status != raw.SQLITE_DONE)
                return false;

            roster = parsed;
            return true;
        }
    }

    public bool ReadGuildRoster(long account, long character, GuildRoster roster)
    {
        if (roster is null)
            return false;
        if (!ReadGuildRoster(account, character, out GuildRoster parsed))
            return false;

        roster.Id = parsed.Id;
        roster.Name = parsed.Name;
        roster.Points = parsed.Points;
        roster.Members.Clear();
        roster.Members.AddRange(parsed.Members);
        return true;
    }

    public bool GuildMembers(long character, List<long> members)
    {
        if (members is null)
            return false;

        lock (_mutex)
        {
            members.Clear();
            if (_db is null || character <= 0)
                return false;

            using var query = Prepare(
                "SELECT character_id FROM guild_members WHERE guild_id=(SELECT guild_id FROM guild_members WHERE character_id=?1);");
            if (!query.IsValid)
                return false;

            query.BindInt64(1, character);
            int status;
            while ((status = query.Step()) == raw.SQLITE_ROW)
                members.Add(query.ColInt64(0));

            if (status != raw.SQLITE_DONE)
            {
                members.Clear();
                return false;
            }
            return true;
        }
    }

    public byte SetGuildMessage(long account, long character, string message, List<long> recipients)
    {
        if (recipients is null)
            return 3;

        lock (_mutex)
        {
            recipients.Clear();
            message ??= string.Empty;
            if (_db is null || account <= 0 || character <= 0 || !IsValidUtf8Field(message, 400))
                return 108;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return 3;

            byte Fail(byte error)
            {
                recipients.Clear();
                return error;
            }

            using var member = Prepare(
                "SELECT m.guild_id,m.grade FROM guild_members m JOIN characters c " +
                "ON c.character_id=m.character_id WHERE c.character_id=?1 AND c.account_id=?2;");
            if (!member.IsValid)
                return Fail(3);

            member.BindInt64(1, character);
            member.BindInt64(2, account);
            int state = member.Step();
            if (state == raw.SQLITE_DONE)
                return Fail(34);
            if (state != raw.SQLITE_ROW)
                return Fail(3);

            long guild = member.ColInt64(0);
            int grade = member.ColInt(1);
            member.Reset();
            if (grade != 1 && grade != 2)
                return Fail(36);

            using var update = Prepare("UPDATE guild_state SET message=?2 WHERE guild_id=?1;");
            using var members = Prepare("SELECT character_id FROM guild_members WHERE guild_id=?1;");
            if (!update.IsValid || !members.IsValid)
                return Fail(3);

            update.BindInt64(1, guild);
            update.BindText(2, message);
            if (!update.StepDone() || Changes() != 1)
                return Fail(3);

            members.BindInt64(1, guild);
            int status;
            while ((status = members.Step()) == raw.SQLITE_ROW)
                recipients.Add(members.ColInt64(0));

            if (status != raw.SQLITE_DONE || !tx.Commit())
                return Fail(3);

            return 0;
        }
    }

    public byte InviteGuildMember(
        long inviterAccount,
        long inviter,
        long targetAccount,
        long target,
        uint expectedGuild,
        bool commit,
        out uint guild)
    {
        guild = 0;
        lock (_mutex)
        {
            if (_db is null || inviter <= 0 || target <= 0 || inviter == target)
                return 3;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return 3;

            using var query = Prepare(
                "SELECT m.guild_id,m.grade," +
                "(SELECT count(*) FROM guild_members WHERE guild_id=m.guild_id)," +
                "EXISTS(SELECT 1 FROM guild_members WHERE character_id=?3)," +
                "EXISTS(SELECT 1 FROM account_blacklist WHERE (account_id=?2 AND target_character=?3) " +
                "OR (account_id=?4 AND target_character=?1)) " +
                "FROM characters c LEFT JOIN guild_members m ON m.character_id=c.character_id " +
                "WHERE c.character_id=?1 AND c.account_id=?2 AND EXISTS(SELECT 1 FROM characters " +
                "WHERE character_id=?3 AND account_id=?4);");
            if (!query.IsValid)
                return 3;

            query.BindInt64(1, inviter);
            query.BindInt64(2, inviterAccount);
            query.BindInt64(3, target);
            query.BindInt64(4, targetAccount);
            if (!query.StepRow())
                return 3;

            long id = query.ColInt64(0);
            if (id <= 0 || id > uint.MaxValue || (expectedGuild != 0 && id != expectedGuild))
                return 34;

            int grade = query.ColInt(1);
            if (grade < 1 || grade > 3)
                return 36;
            if (query.ColInt(2) >= 300)
                return 38;
            if (query.ColInt(3) != 0)
                return 39;
            if (query.ColInt(4) != 0)
                return 77;
            query.Reset();

            if (commit)
            {
                using var insert = Prepare("INSERT INTO guild_members(character_id,guild_id,grade) VALUES(?1,?2,0);");
                if (!insert.IsValid)
                    return 3;
                insert.BindInt64(1, target);
                insert.BindInt64(2, id);
                if (!insert.StepDone() || Changes() != 1)
                    return 3;
            }

            if (!tx.Commit())
                return 3;

            guild = (uint)id;
            return 0;
        }
    }

    internal bool UpgradeGuildMemberSchema()
    {
        using var query = Prepare("SELECT sql FROM sqlite_master WHERE type='table' AND name='guild_members';");
        if (!query.IsValid || !query.StepRow())
            return false;

        string sql = query.ColText(0);
        query.Reset();
        if (!sql.Contains("grade BETWEEN 1 AND 5", StringComparison.Ordinal))
            return true;

        using var tx = BeginWrite();
        if (!tx.Ok)
            return false;

        return Exec("CREATE TABLE guild_members_updated(" +
                    "character_id INTEGER PRIMARY KEY REFERENCES characters(character_id) ON DELETE CASCADE," +
                    "guild_id INTEGER NOT NULL REFERENCES guilds(guild_id) ON DELETE CASCADE," +
                    "grade INTEGER NOT NULL CHECK(grade BETWEEN 0 AND 4)," +
                    "joined_at INTEGER NOT NULL DEFAULT (CAST(strftime('%s','now') AS INTEGER)),memo TEXT NOT NULL DEFAULT '');") &&
               Exec("INSERT INTO guild_members_updated SELECT character_id,guild_id,CASE WHEN grade=5 THEN 0 ELSE grade END,joined_at,memo FROM guild_members;") &&
               Exec("DROP TABLE guild_members;") &&
               Exec("ALTER TABLE guild_members_updated RENAME TO guild_members;") &&
               Exec("CREATE INDEX guild_members_by_guild ON guild_members(guild_id);") &&
               tx.Commit();
    }

    /// <summary>
    /// 解散指定会长所属的公会：在单个写事务内校验会长身份、收集全体原成员 ID 并清理公会相关记录。
    /// </summary>
    public bool DisbandGuild(long masterCharacterId, out uint guildId, out string guildName, out List<long> formerMembers)
    {
        guildId = 0;
        guildName = string.Empty;
        formerMembers = [];

        lock (_mutex)
        {
            if (_db is null || masterCharacterId <= 0)
                return false;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            using var verify = Prepare(
                "SELECT g.guild_id,g.name FROM guild_members m " +
                "JOIN guild_state s ON s.guild_id=m.guild_id " +
                "JOIN guilds g ON g.guild_id=m.guild_id " +
                "WHERE m.character_id=?1 AND m.grade=1 AND s.master=?1;");
            if (!verify.IsValid)
                return false;

            verify.BindInt64(1, masterCharacterId);
            if (!verify.StepRow())
                return false;

            long id = verify.ColInt64(0);
            if (id <= 0 || id > uint.MaxValue)
                return false;
            string rawGuildName = verify.ColText(1);
            verify.Reset();

            var members = new List<long>();
            using var roster = Prepare("SELECT character_id FROM guild_members WHERE guild_id=?1;");
            if (!roster.IsValid)
                return false;

            roster.BindInt64(1, id);
            int status;
            while ((status = roster.Step()) == raw.SQLITE_ROW)
                members.Add(roster.ColInt64(0));
            if (status != raw.SQLITE_DONE)
                return false;
            roster.Reset();

            if (!DeleteGuildRecordsLocked(id) || !tx.Commit())
                return false;

            guildId = (uint)id;
            guildName = rawGuildName;
            formerMembers = members;
            return true;
        }
    }

    /// <summary>
    /// 在已开启的写事务内彻底删除指定公会的疲劳缓存、技能、成员、状态与主表记录。
    /// </summary>
    private bool DeleteGuildRecordsLocked(long guildId)
    {
        ReadOnlySpan<string> statements =
        [
            "DELETE FROM character_guild_run WHERE guild_id=?1;",
            "DELETE FROM guild_skills WHERE guild_id=?1;",
            "DELETE FROM guild_members WHERE guild_id=?1;",
            "DELETE FROM guild_state WHERE guild_id=?1;",
            "DELETE FROM guilds WHERE guild_id=?1;",
        ];

        foreach (string sql in statements)
        {
            using var stmt = Prepare(sql);
            if (!stmt.IsValid)
                return false;
            stmt.BindInt64(1, guildId);
            if (!stmt.StepDone())
                return false;
        }

        return Changes() == 1;
    }

    public byte ChangeGuildMember(
        long account,
        long requester,
        string name,
        GuildMemberAction action,
        byte grade,
        out GuildMemberChange change) =>
        ChangeGuildMember(account, requester, name, action, grade, out change, out _);

    public byte ChangeGuildMember(
        long account,
        long requester,
        string name,
        GuildMemberAction action,
        byte grade,
        out GuildMemberChange change,
        out bool disbanded)
    {
        change = new GuildMemberChange();
        disbanded = false;
        string decoded = string.Empty;
        if (action != GuildMemberAction.Leave && !TryNormalizeClientName(name, 30, out decoded))
            return 3;

        lock (_mutex)
        {
            if (_db is null)
                return 3;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return 3;

            var working = new GuildMemberChange();
            using var owner = Prepare(
                "SELECT m.guild_id,m.grade,g.name,s.master FROM characters c JOIN guild_members m " +
                "ON m.character_id=c.character_id JOIN guilds g ON g.guild_id=m.guild_id " +
                "JOIN guild_state s ON s.guild_id=m.guild_id " +
                "WHERE c.character_id=?1 AND c.account_id=?2;");
            if (!owner.IsValid)
                return 3;

            owner.BindInt64(1, requester);
            owner.BindInt64(2, account);
            if (!owner.StepRow())
                return 34;

            working.Guild = owner.ColUInt(0);
            int ownGrade = owner.ColInt(1);
            if (!TryValidateDbClientText(owner.ColText(2), 29, allowEmpty: false, out string guildName))
                return 3;
            working.GuildName = guildName;
            long masterId = owner.ColInt64(3);
            owner.Reset();

            if (action != GuildMemberAction.Leave && ownGrade != 1 && ownGrade != 2)
                return 36;

            using var target = Prepare(action == GuildMemberAction.Leave
                ? "SELECT c.character_id,c.name,m.grade FROM characters c JOIN guild_members m ON m.character_id=c.character_id WHERE c.character_id=?1 AND m.guild_id=?2;"
                : "SELECT c.character_id,c.name,m.grade FROM characters c JOIN guild_members m ON m.character_id=c.character_id WHERE c.name=?1 AND m.guild_id=?2;");
            if (!target.IsValid)
                return 3;

            if (action == GuildMemberAction.Leave)
                target.BindInt64(1, requester);
            else
                target.BindText(1, decoded);
            target.BindInt64(2, working.Guild);
            if (!target.StepRow())
                return 3;

            working.Target = target.ColInt64(0);
            if (!TryValidateDbClientText(target.ColText(1), 29, allowEmpty: false, out string targetName))
                return 3;
            working.TargetName = targetName;
            int oldGrade = target.ColInt(2);
            target.Reset();

            using var members = Prepare("SELECT character_id FROM guild_members WHERE guild_id=?1;");
            if (!members.IsValid)
                return 3;
            members.BindInt64(1, working.Guild);
            int status;
            while ((status = members.Step()) == raw.SQLITE_ROW)
                working.Members.Add(members.ColInt64(0));
            if (status != raw.SQLITE_DONE)
                return 3;
            members.Reset();

            if (oldGrade == 1)
            {
                // 单人公会会长主动退会时直接执行解散公会，不再报 error = 87 拒绝
                if (action == GuildMemberAction.Leave &&
                    working.Target == requester &&
                    masterId == requester &&
                    working.Members.Count == 1)
                {
                    if (!DeleteGuildRecordsLocked(working.Guild) || !tx.Commit())
                        return 3;

                    working.Grade = 5;
                    change = working;
                    disbanded = true;
                    return 0;
                }

                return 87;
            }
            if (action != GuildMemberAction.Leave && working.Target == requester)
                return 85;

            if (action == GuildMemberAction.Grade)
            {
                if (grade > 4 || grade == 1)
                    return 88;
                if (oldGrade == grade)
                    return 101;
                if ((oldGrade == 2 || grade == 2) && ownGrade != 1)
                    return 102;
                if (grade == 2)
                {
                    using var count = Prepare("SELECT count(*) FROM guild_members WHERE guild_id=?1 AND grade=2;");
                    if (!count.IsValid)
                        return 3;
                    count.BindInt64(1, working.Guild);
                    if (!count.StepRow())
                        return 3;
                    if (count.ColInt(0) >= 5)
                        return 89;
                }
            }
            else if (action == GuildMemberAction.Delegate)
            {
                if (ownGrade != 1)
                    return 36;
                if (oldGrade != 2)
                    return 86;
                grade = 1;
            }
            else if (action == GuildMemberAction.Expel && oldGrade == 2 && ownGrade != 1)
            {
                return 36;
            }

            bool erase = action is GuildMemberAction.Leave or GuildMemberAction.Expel;
            using var update = Prepare(erase
                ? "DELETE FROM guild_members WHERE character_id=?1 AND guild_id=?2;"
                : "UPDATE guild_members SET grade=?3 WHERE character_id=?1 AND guild_id=?2;");
            if (!update.IsValid)
                return 3;

            update.BindInt64(1, working.Target);
            update.BindInt64(2, working.Guild);
            if (!erase)
                update.BindInt(3, grade);
            if (!update.StepDone() || Changes() != 1)
                return 3;

            if (action == GuildMemberAction.Delegate)
            {
                using var master = Prepare("UPDATE guild_state SET master=?3 WHERE guild_id=?1 AND master=?2;");
                using var demote = Prepare("UPDATE guild_members SET grade=3 WHERE guild_id=?1 AND character_id=?2 AND grade=1;");
                if (!master.IsValid || !demote.IsValid)
                    return 3;

                master.BindInt64(1, working.Guild);
                master.BindInt64(2, requester);
                master.BindInt64(3, working.Target);
                demote.BindInt64(1, working.Guild);
                demote.BindInt64(2, requester);
                if (!master.StepDone() || Changes() != 1 || !demote.StepDone() || Changes() != 1)
                    return 3;
            }

            if (!tx.Commit())
                return 3;

            working.Grade = erase ? (byte)5 : grade;
            change = working;
            return 0;
        }
    }

    public byte ChangeGuildMember(
        long account,
        long requester,
        string name,
        GuildMemberAction action,
        byte grade,
        GuildMemberChange change)
    {
        if (change is null)
            return 3;

        byte err = ChangeGuildMember(account, requester, name, action, grade, out GuildMemberChange parsed);
        change.Guild = parsed.Guild;
        change.Target = parsed.Target;
        change.Grade = parsed.Grade;
        change.TargetName = parsed.TargetName;
        change.GuildName = parsed.GuildName;
        change.Members.Clear();
        change.Members.AddRange(parsed.Members);
        return err;
    }

    public byte UpgradeGuild(long account, long character, IReadOnlyList<GuildLevelCost> costs, List<long> members)
    {
        if (members is null)
            return 3;

        lock (_mutex)
        {
            members.Clear();
            if (_db is null || account <= 0 || character <= 0 || costs is null || costs.Count == 0 || costs.Count > byte.MaxValue)
                return 3;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return 3;

            byte Fail(byte error)
            {
                members.Clear();
                return error;
            }

            using var query = Prepare(
                "SELECT s.guild_id,m.grade,s.level,s.experience,leader.gold,s.skill_points,s.master " +
                "FROM characters c JOIN guild_members m ON m.character_id=c.character_id " +
                "JOIN guild_state s ON s.guild_id=m.guild_id JOIN characters leader ON leader.character_id=s.master WHERE c.account_id=?1 AND c.character_id=?2;");
            if (!query.IsValid)
                return Fail(3);

            query.BindInt64(1, account);
            query.BindInt64(2, character);
            int status = query.Step();
            if (status == raw.SQLITE_DONE)
                return Fail(34);
            if (status != raw.SQLITE_ROW)
                return Fail(3);

            long guild = query.ColInt64(0);
            int grade = query.ColInt(1);
            int level = query.ColInt(2);
            if (grade != 1 && grade != 2)
                return Fail(36);
            if (level < 0 || level + 1 >= costs.Count)
                return Fail(37);

            GuildLevelCost cost = costs[level];
            if (cost.Experience > int.MaxValue || cost.Gold > int.MaxValue)
                return Fail(3);
            if (query.ColInt64(4) < cost.Gold)
                return Fail(35);
            if (query.ColInt64(3) < cost.Experience)
                return Fail(84);
            if (query.ColInt(5) >= ushort.MaxValue)
                return Fail(3);

            long master = query.ColInt64(6);
            query.Reset();

            using var debit = Prepare("UPDATE characters SET gold=gold-?2 WHERE character_id=?1 AND gold BETWEEN ?2 AND 2147483647;");
            if (!debit.IsValid)
                return Fail(3);
            debit.BindInt64(1, master);
            debit.BindInt64(2, cost.Gold);
            if (!debit.StepDone() || Changes() != 1)
                return Fail(35);

            using var update = Prepare(
                "UPDATE guild_state SET level=level+1,skill_points=skill_points+1 " +
                "WHERE guild_id=?1 AND level=?2 AND experience>=?3 AND skill_points<65535;");
            using var roster = Prepare("SELECT character_id FROM guild_members WHERE guild_id=?1;");
            if (!update.IsValid || !roster.IsValid)
                return Fail(3);

            update.BindInt64(1, guild);
            update.BindInt(2, level);
            update.BindInt64(3, cost.Experience);
            if (!update.StepDone() || Changes() != 1)
                return Fail(3);

            roster.BindInt64(1, guild);
            int row;
            while ((row = roster.Step()) == raw.SQLITE_ROW)
                members.Add(roster.ColInt64(0));

            if (row != raw.SQLITE_DONE || !tx.Commit())
                return Fail(3);

            return 0;
        }
    }

    internal bool ReadGuildSkillsLocked(uint guild, List<GuildSkillLevel> skills)
    {
        if (skills is null)
            return false;

        skills.Clear();
        if (guild == 0)
            return true;

        using var query = Prepare("SELECT skill_id,skill_level FROM guild_skills WHERE guild_id=?1 ORDER BY skill_id;");
        if (!query.IsValid)
            return false;

        query.BindInt64(1, guild);
        int row;
        while ((row = query.Step()) == raw.SQLITE_ROW)
        {
            int id = query.ColInt(0);
            int level = query.ColInt(1);
            if (id < 200 || id > 211 || level < 1 || level > byte.MaxValue)
                return false;
            skills.Add(new GuildSkillLevel((byte)id, (byte)level));
        }
        return row == raw.SQLITE_DONE;
    }

    public byte LearnGuildSkill(long account, long character, GuildSkillPurchase purchase, List<long> members)
    {
        if (members is null)
            return 0x15;

        lock (_mutex)
        {
            members.Clear();
            if (_db is null ||
                account <= 0 ||
                character <= 0 ||
                purchase.Id < 200 ||
                purchase.Id > 211 ||
                purchase.Maximum == 0 ||
                purchase.Previous >= purchase.Maximum ||
                purchase.RequiredLevel == 0 ||
                purchase.Gold > int.MaxValue)
            {
                return 0x15;
            }

            using var tx = BeginWrite();
            if (!tx.Ok)
                return 0x15;

            byte Fail(byte error)
            {
                members.Clear();
                return error;
            }

            using var query = Prepare(
                "SELECT s.guild_id,s.master,s.level,s.skill_points,m.grade,COALESCE(k.skill_level,0) " +
                "FROM characters c JOIN guild_members m ON m.character_id=c.character_id JOIN guild_state s ON s.guild_id=m.guild_id " +
                "LEFT JOIN guild_skills k ON k.guild_id=s.guild_id AND k.skill_id=?3 WHERE c.account_id=?1 AND c.character_id=?2;");
            if (!query.IsValid)
                return Fail(0x15);

            query.BindInt64(1, account);
            query.BindInt64(2, character);
            query.BindInt(3, purchase.Id);
            if (!query.StepRow())
                return Fail(0x15);

            long guild = query.ColInt64(0);
            long master = query.ColInt64(1);
            int level = query.ColInt(2);
            int points = query.ColInt(3);
            int grade = query.ColInt(4);
            if (grade != 1 && grade != 2)
                return Fail(0x15);
            if (query.ColInt(5) != purchase.Previous)
                return Fail(0x12);
            if (level + 1 < purchase.RequiredLevel)
                return Fail(0x5C);
            if (points < purchase.Points)
                return Fail(0x16);
            query.Reset();

            using var debit = Prepare("UPDATE characters SET gold=gold-?2 WHERE character_id=?1 AND gold>=?2;");
            using var gsp = Prepare("UPDATE guild_state SET skill_points=skill_points-?2 WHERE guild_id=?1 AND skill_points>=?2;");
            using var skill = Prepare(
                "INSERT INTO guild_skills(guild_id,skill_id,skill_level) VALUES(?1,?2,?3) " +
                "ON CONFLICT(guild_id,skill_id) DO UPDATE SET skill_level=excluded.skill_level WHERE skill_level=?4;");
            if (!debit.IsValid || !gsp.IsValid || !skill.IsValid)
                return Fail(0x15);

            debit.BindInt64(1, master);
            debit.BindInt64(2, purchase.Gold);
            if (!debit.StepDone() || Changes() != 1)
                return Fail(0x5B);

            gsp.BindInt64(1, guild);
            gsp.BindInt(2, purchase.Points);
            if (!gsp.StepDone() || Changes() != 1)
                return Fail(0x16);

            skill.BindInt64(1, guild);
            skill.BindInt(2, purchase.Id);
            skill.BindInt(3, purchase.Previous + 1);
            skill.BindInt(4, purchase.Previous);
            if (!skill.StepDone() || Changes() != 1)
                return Fail(0x15);

            using var roster = Prepare("SELECT character_id FROM guild_members WHERE guild_id=?1;");
            if (!roster.IsValid)
                return Fail(0x15);
            roster.BindInt64(1, guild);
            int row;
            while ((row = roster.Step()) == raw.SQLITE_ROW)
                members.Add(roster.ColInt64(0));

            if (row != raw.SQLITE_DONE || !tx.Commit())
                return Fail(0x15);

            return 0;
        }
    }

    internal bool RecordGuildFatigueLocked(long character, uint amount, bool begin)
    {
        if (amount > short.MaxValue)
            return false;

        if (begin)
        {
            using var erase = Prepare("DELETE FROM character_guild_run WHERE character_id=?1;");
            if (!erase.IsValid)
                return false;
            erase.BindInt64(1, character);
            if (!erase.StepDone())
                return false;
        }

        if (amount == 0)
            return true;

        using var query = Prepare(
            "SELECT c.level,m.guild_id,s.level FROM characters c " +
            "JOIN guild_members m ON m.character_id=c.character_id JOIN guild_state s ON s.guild_id=m.guild_id WHERE c.character_id=?1;");
        if (!query.IsValid)
            return false;

        query.BindInt64(1, character);
        int status = query.Step();
        if (status == raw.SQLITE_DONE)
            return true;
        if (status != raw.SQLITE_ROW)
            return false;

        int level = query.ColInt(0);
        long guild = query.ColInt64(1);
        int guildLevel = query.ColInt(2);
        query.Reset();

        if (level <= 0 || level >= 256 || guildLevel >= 16)
            return true;

        ulong gain = (ulong)amount * _guildExperienceWeights[level] / 100UL;
        if (gain > int.MaxValue)
            return false;

        using var update = Prepare(
            "INSERT INTO character_guild_run(character_id,guild_id,experience) VALUES(?1,?2,?3) " +
            "ON CONFLICT(character_id) DO UPDATE SET guild_id=excluded.guild_id,experience=" +
            "CASE WHEN guild_id=excluded.guild_id THEN MIN(2147483647,experience+excluded.experience) ELSE excluded.experience END;");
        if (!update.IsValid)
            return false;

        update.BindInt64(1, character);
        update.BindInt64(2, guild);
        update.BindInt64(3, (long)gain);
        return update.StepDone();
    }

    public bool CompleteGuildExperience(
        long character,
        bool eligible,
        IReadOnlyList<GuildLevelCost> levels,
        List<long> members,
        out uint added,
        ushort expBonusPercent = 0)
    {
        added = 0;
        if (members is null)
            return false;

        lock (_mutex)
        {
            members.Clear();
            if (_db is null || character <= 0 || levels is null || levels.Count == 0)
                return false;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            bool Fail()
            {
                members.Clear();
                return false;
            }

            using var query = Prepare(
                "SELECT r.guild_id,r.experience,s.level,s.experience," +
                "(SELECT COUNT(*) FROM guild_members WHERE guild_id=r.guild_id) FROM character_guild_run r " +
                "JOIN guild_members m ON m.character_id=r.character_id AND m.guild_id=r.guild_id " +
                "JOIN guild_state s ON s.guild_id=r.guild_id WHERE r.character_id=?1;");
            if (!query.IsValid)
                return Fail();

            query.BindInt64(1, character);
            int status = query.Step();
            if (status != raw.SQLITE_DONE && status != raw.SQLITE_ROW)
                return Fail();

            uint expAdded = 0;
            if (status == raw.SQLITE_ROW && eligible)
            {
                long guild = query.ColInt64(0);
                long pending = query.ColInt64(1);
                int level = query.ColInt(2);
                long previous = query.ColInt64(3);
                int count = query.ColInt(4);
                query.Reset();

                if (level >= 0 && level < levels.Count)
                {
                    double weight = GuildMemberCountWeights[0].Weight;
                    foreach (var row in GuildMemberCountWeights)
                    {
                        if (count >= row.Count)
                            weight = row.Weight;
                    }

                    long gain = (long)(pending * weight);
                    // id=33「公会战活动」自定义模拟：公会经验按百分比加成。
                    if (expBonusPercent > 0)
                        gain = gain * (100 + expBonusPercent) / 100;
                    long cap = levels[level].Experience;
                    expAdded = (uint)Math.Max(0L, Math.Min(gain, cap - previous));
                    if (expAdded != 0)
                    {
                        using var update = Prepare("UPDATE guild_state SET experience=experience+?2 WHERE guild_id=?1 AND experience=?3;");
                        using var roster = Prepare("SELECT character_id FROM guild_members WHERE guild_id=?1;");
                        if (!update.IsValid || !roster.IsValid)
                            return Fail();

                        update.BindInt64(1, guild);
                        update.BindInt64(2, expAdded);
                        update.BindInt64(3, previous);
                        if (!update.StepDone() || Changes() != 1)
                            return Fail();

                        roster.BindInt64(1, guild);
                        int row;
                        while ((row = roster.Step()) == raw.SQLITE_ROW)
                            members.Add(roster.ColInt64(0));
                        if (row != raw.SQLITE_DONE)
                            return Fail();
                    }
                }
            }
            else
            {
                query.Reset();
            }

            using var erase = Prepare("DELETE FROM character_guild_run WHERE character_id=?1;");
            if (!erase.IsValid)
                return Fail();
            erase.BindInt64(1, character);
            if (!erase.StepDone() || !tx.Commit())
                return Fail();

            added = expAdded;
            return true;
        }
    }
}
