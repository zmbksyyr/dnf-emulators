using System;
using System.Globalization;
using System.Linq;
using System.Text;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

// Short verbs fit the town's normal recruitment title. Text is decoded strictly as client GBK.
public sealed record Cn110ClubCommandR26(string Verb, string Text = "", long Number = 0)
{
    public static Cn110ClubCommandR26? Parse(byte[] title)
    {
        if (title.Length is < 5 or > 48 || !title.AsSpan(0, 5).SequenceEqual("#club"u8)) return null;
        if (title.Length == 5) return new("me");
        if (title[5] != (byte)' ') return null;
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        string tail;
        try { tail = Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback).GetString(title, 6, title.Length - 6); }
        catch (DecoderFallbackException) { return null; }
        var words = tail.Split(' ', 2);
        string verb = words[0];
        if (words.Length == 1)
            return verb is "list" or "match" or "leave" or "on" or "off" or "sign" or "inbox" or "members" ? new(verb) : null;
        var arg = words[1];
        if (verb is "new" or "sig")
            return arg.Length is > 0 and <= 16 && arg == arg.Trim() && arg.All(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_') ? new(verb, arg) : null;
        if (verb is "apply" or "ok" or "invite" or "accept" or "list" or "inbox" or "members" or "kick")
            return long.TryParse(arg, NumberStyles.None, CultureInfo.InvariantCulture, out long n) && n > 0 ? new(verb, Number:n) : null;
        return null;
    }
}

public sealed class Cn110PlayClubR26(SqliteConnectionFactory factory, TimeProvider clock, TimeSpan offset)
{
    public (int Normal,int Sprout)? MemberLimits { get; init; } = Cn110ClubQualificationR29.ConfiguredLimits();
    public Func<uint, bool>? RewardAvailable { get; set; }
    // Negative means online. An offline value is the last possible online timestamp.
    public Func<long,long>? Presence { get; set; }
    public Func<bool>? CanCheckRemoval { get; set; }

    public const string Schema = """
        CREATE TABLE IF NOT EXISTS cn110_club_r26(
            club_id INTEGER PRIMARY KEY AUTOINCREMENT, leader INTEGER NOT NULL UNIQUE REFERENCES account(account_id) ON DELETE CASCADE,
            name TEXT NOT NULL COLLATE NOCASE UNIQUE, signature TEXT NOT NULL DEFAULT '', fast INTEGER NOT NULL DEFAULT 0 CHECK(fast IN (0,1)));
        CREATE TABLE IF NOT EXISTS cn110_club_member_r26(
            account_id INTEGER PRIMARY KEY REFERENCES account(account_id) ON DELETE CASCADE,
            club_id INTEGER NOT NULL REFERENCES cn110_club_r26(club_id) ON DELETE CASCADE);
        CREATE TABLE IF NOT EXISTS cn110_club_request_r26(
            club_id INTEGER NOT NULL REFERENCES cn110_club_r26(club_id) ON DELETE CASCADE,
            account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
            invite INTEGER NOT NULL CHECK(invite IN (0,1)), expires INTEGER NOT NULL, PRIMARY KEY(club_id,account_id,invite));
        CREATE TABLE IF NOT EXISTS cn110_club_personal_r26(
            account_id INTEGER PRIMARY KEY REFERENCES account(account_id) ON DELETE CASCADE,
            last_day TEXT NOT NULL, honor INTEGER NOT NULL CHECK(honor>=0));
        """;

    public static void EnsureTables(SqliteConnection db)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = Schema + "\n" + Cn110ClubHonorR27.Ddl + "\n" + Cn110CommunityMailDeliveryR120.Ddl + "\n" + Cn110ClubQualificationR29.Ddl + "\n" + Cn110ClubAttendanceR52.Ddl + "\n" + Cn110ClubLeaveReplayR102.Ddl + "\n" + Cn110ClubReminderReplayR106.Ddl + "\n" + Cn110ClubMutationReplayR117.Ddl;
        cmd.ExecuteNonQuery();
    }

    // Selection/login is an independent retry point for the automatic honour
    // reward.  Keep the delivery and paid-rank marker in one transaction so a
    // disconnect, full mailbox or missing PVF item cannot consume the claim.
    public bool RetryPendingReward(long account, long character)
    {
        try
        {
            using var db = factory.Open();
            using var tx = db.BeginTransaction(deferred: false);
            long now = clock.GetUtcNow().ToUnixTimeSeconds();
            Cn110CommunityMailBatchR900 queuedBeforeR900 =
                Cn110CommunityMailProjectionR900.Capture(db, tx, account);
            Cn110CommunityMailProjectionR900.Confirm(db, tx, queuedBeforeR900, now);
            Cn110ClubBaselineRecoveryR110.EnsureForCurrentMember(db,tx,account);
            using var cmd = db.CreateCommand();
            cmd.Transaction = tx;
            cmd.Parameters.AddWithValue("$a", account);
            cmd.Parameters.AddWithValue("$c", character);
            cmd.CommandText = "SELECT honor FROM cn110_club_personal_r26 WHERE account_id=$a AND EXISTS(SELECT 1 FROM character WHERE account_id=$a AND character_id=$c)";
            var value = cmd.ExecuteScalar();
            if (value is null)
            {
                tx.Commit();
                return true;
            }

            long points = Convert.ToInt64(value, CultureInfo.InvariantCulture);
            string notice = Cn110ClubHonorR27.Deliver(db, tx, account, character, points,
                now, RewardAvailable);
            Cn110CommunityMailBatchR900 queuedAfterR900 =
                Cn110CommunityMailProjectionR900.Capture(db, tx, account);
            Cn110CommunityMailProjectionR900.Confirm(db, tx, queuedAfterR900, now);
            tx.Commit();
            return !notice.Contains("待补发", StringComparison.Ordinal) &&
                !notice.Contains("缺少档位奖励", StringComparison.Ordinal);
        }
        catch (SqliteException)
        {
            return false;
        }
    }

    public string Execute(long account, long character, Cn110ClubCommandR26 command)
    {
        try
        {
            using var db = factory.Open();
            using var tx = db.BeginTransaction(deferred: false);
            using var q = db.CreateCommand();
            q.Transaction = tx;
            q.Parameters.AddWithValue("$a", account);
            q.Parameters.AddWithValue("$c", character);
            q.Parameters.AddWithValue("$n", command.Number);
            q.Parameters.AddWithValue("$text", command.Text);
            DateTimeOffset now = clock.GetUtcNow();
            q.Parameters.AddWithValue("$now", now.ToUnixTimeSeconds());
            q.Parameters.AddWithValue("$day", (now.ToOffset(offset) - TimeSpan.FromHours(6)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

            long Num(string sql) { q.CommandText = sql; return Convert.ToInt64(q.ExecuteScalar() ?? 0, CultureInfo.InvariantCulture); }
            string Str(string sql) { q.CommandText = sql; return Convert.ToString(q.ExecuteScalar(), CultureInfo.InvariantCulture) ?? ""; }
            int Write(string sql) { q.CommandText = sql; return q.ExecuteNonQuery(); }
            if (Num("SELECT 1 FROM character WHERE account_id=$a AND character_id=$c") != 1)
                return "当前角色不可用。";
            long club = Num("SELECT club_id FROM cn110_club_member_r26 WHERE account_id=$a");
            q.Parameters.AddWithValue("$club", club);
            if (command.Verb == "leave" && club == 0 &&
                Cn110ClubLeaveReplayR102.TryReplay(db,tx,account,character,out string leaveReplay))
            {
                tx.Commit();
                return leaveReplay;
            }
            bool leader = club > 0 && Num("SELECT leader FROM cn110_club_r26 WHERE club_id=$club") == account;
            const string Personal = "SELECT honor FROM cn110_club_personal_r26 WHERE account_id=$a";
            q.Parameters.AddWithValue("$candidate", 0L);
            q.Parameters.AddWithValue("$candidateSprout", 0L);
            q.Parameters.AddWithValue("$limit", 0L);
            string SeatCheck(long candidate)
            {
                if (MemberLimits is not { } limits) return "1";
                q.Parameters["$candidate"].Value = candidate;
                long sprout = Num("SELECT EXISTS(SELECT 1 FROM cn110_club_qualification_r29 WHERE account_id=$candidate AND earned<=$now AND expires>$now)");
                q.Parameters["$candidateSprout"].Value = sprout;
                q.Parameters["$limit"].Value = sprout == 1 ? limits.Sprout : limits.Normal;
                return Cn110ClubQualificationR29.HasSeat;
            }
            string Join(long targetAccount, long targetClub, bool founding = false)
            {
                q.Parameters.AddWithValue("$join", targetAccount);
                q.Parameters.AddWithValue("$dest", targetClub);
                if (Num("SELECT 1 FROM cn110_club_member_r26 WHERE account_id=$join") != 0) return "该账号已有游乐会。";
                if (!founding && Num("SELECT 1 FROM cn110_club_r26 k WHERE k.club_id=$dest AND " + SeatCheck(targetAccount)) != 1)
                    return "该游乐会此类成员名额已满。";
                Write("INSERT INTO cn110_club_member_r26(account_id,club_id) VALUES($join,$dest)");
                Cn110ClubBaselineRewardR108.EnsurePersonal(db,tx,targetAccount);
                Cn110ClubLeaveReplayR102.Clear(db,tx,targetAccount);
                Cn110ClubReminderMembershipR107.ClearStale(db,tx,targetAccount);
                Write("DELETE FROM cn110_club_request_r26 WHERE account_id=$join");
                return $"已加入游乐会{targetClub}。";
            }

            long leftClub = 0;
            bool leftAsLeader = false;
            string Run()
            {
                switch (command.Verb)
                {
                    case "me":
                        var info = club == 0 ? "未入会" : Str("SELECT name||' #'||club_id||' 签名 '||signature FROM cn110_club_r26 WHERE club_id=$club");
                        var role = Str("SELECT CASE kind WHEN 'new' THEN '新晋' ELSE '回归' END FROM cn110_club_qualification_r29 WHERE account_id=$a AND earned<=$now AND expires>$now");
                        return $"{info}。角色号{character}，个人荣誉{Num(Personal)}，{(role.Length==0 ? "普通" : role+"嫩芽")}。";
                    case "list":
                        var list = Str("SELECT group_concat(line,' / ') FROM (SELECT club_id||' '||name||CASE fast WHEN 1 THEN ' 快' ELSE '' END line FROM cn110_club_r26 WHERE club_id>$n ORDER BY club_id LIMIT 4)");
                        return list == "" ? "没有更多推荐游乐会。" : list;
                    case "new":
                        if (club != 0) return "请先离开当前游乐会。";
                        if (Write("INSERT OR IGNORE INTO cn110_club_r26(leader,name) VALUES($a,$text)") == 0) return "此名称已被使用。";
                        return Join(account, Num("SELECT last_insert_rowid()"), founding:true);
                    case "sig":
                    case "on":
                    case "off":
                        if (!leader) return "仅会长可设置。";
                        string settingValue = command.Verb == "sig" ? command.Text : command.Verb == "on" ? "1" : "0";
                        bool settingMatches = Num(command.Verb switch {
                            "sig" => "SELECT signature=$text FROM cn110_club_r26 WHERE club_id=$club",
                            "on" => "SELECT fast=1 FROM cn110_club_r26 WHERE club_id=$club",
                            _ => "SELECT fast=0 FROM cn110_club_r26 WHERE club_id=$club" }) == 1;
                        if (Cn110ClubMutationReplayR117.TryReplay(db,tx,account,character,club,command.Verb,0,
                            settingValue,settingMatches,out string settingReplay)) return settingReplay;
                        Write(command.Verb switch {
                            "sig" => "UPDATE cn110_club_r26 SET signature=$text WHERE club_id=$club",
                            "on" => "UPDATE cn110_club_r26 SET fast=1 WHERE club_id=$club",
                            _ => "UPDATE cn110_club_r26 SET fast=0 WHERE club_id=$club" });
                        const string settingResponse="游乐会设置已保存。";
                        Cn110ClubMutationReplayR117.Save(db,tx,account,character,club,command.Verb,0,
                            settingValue,settingResponse,now.ToUnixTimeSeconds());
                        return settingResponse;
                    case "leave":
                        if (club == 0) return "当前未入会。";
                        if (leader && Num("SELECT count(*) FROM cn110_club_member_r26 WHERE club_id=$club") > 1) return "仍有成员，会长不能离开。";
                        if(Write(leader ? "DELETE FROM cn110_club_r26 WHERE club_id=$club" : "DELETE FROM cn110_club_member_r26 WHERE account_id=$a")!=1)
                            throw new System.Data.DBConcurrencyException("Club leave could not be committed");
                        leftClub=club;
                        leftAsLeader=leader;
                        return "已离会，个人荣誉保留。";
                    case "sign":
                        if (club == 0) return "请先入会。";
                        var memberKind = leader ? Cn110ClubAttendanceKindR52.Leader
                            : Num("SELECT EXISTS(SELECT 1 FROM cn110_club_qualification_r29 WHERE account_id=$a AND earned<=$now AND expires>$now)") == 1
                                ? Cn110ClubAttendanceKindR52.Sprout : Cn110ClubAttendanceKindR52.Ordinary;
                        if (!Cn110ClubAttendanceR52.Sign(db, tx, club, account, q.Parameters["$day"].Value.ToString()!, now.ToUnixTimeSeconds(), memberKind))
                            return "今日已签到。";
                        return $"签到成功，个人荣誉{Num(Personal)}。{Cn110ClubAttendanceR52.Summary(db,tx,club,q.Parameters["$day"].Value.ToString()!)}。";
                    case "match":
                    case "accept":
                    case "apply":
                        if (club != 0) return "该账号已有游乐会。";
                        if (command.Verb == "match")
                        {
                            long match = Num("SELECT k.club_id FROM cn110_club_r26 k WHERE k.fast=1 AND " + SeatCheck(account) + " ORDER BY k.club_id LIMIT 1");
                            return match == 0 ? "没有开放快速加入的游乐会或对应名额已满。" : Join(account, match);
                        }
                        if (Num("SELECT 1 FROM cn110_club_r26 WHERE club_id=$n") == 0) return "游乐会不存在。";
                        if (command.Verb == "accept")
                            return Num("SELECT 1 FROM cn110_club_request_r26 WHERE account_id=$a AND club_id=$n AND invite=1") == 1 ? Join(account,command.Number) : "没有这份邀请。";
                        bool existingApplication = Num("SELECT 1 FROM cn110_club_request_r26 WHERE club_id=$n AND account_id=$a AND invite=0 AND expires>$now") == 1;
                        if (Cn110ClubMutationReplayR117.TryReplay(db,tx,account,character,command.Number,"apply",
                            command.Number,"pending",existingApplication,out string applyReplay)) return applyReplay;
                        Write("INSERT INTO cn110_club_request_r26(club_id,account_id,invite,expires) VALUES($n,$a,0,$now+300) ON CONFLICT DO UPDATE SET expires=excluded.expires WHERE expires <= $now");
                        const string applyResponse="申请已提交，首次提交起五分钟内有效。";
                        Cn110ClubMutationReplayR117.Save(db,tx,account,character,command.Number,"apply",
                            command.Number,"pending",applyResponse,now.ToUnixTimeSeconds());
                        return applyResponse;
                    case "invite":
                    case "ok":
                        if (!leader) return "仅会长可邀请或审批。";
                        long owner = Num("SELECT account_id FROM character WHERE character_id=$n");
                        if (owner == 0) return "找不到该角色。";
                        q.Parameters.AddWithValue("$owner", owner);
                        if (Num("SELECT 1 FROM cn110_club_member_r26 WHERE account_id=$owner") != 0) return "该账号已有游乐会。";
                        if (command.Verb == "ok")
                            return Num("SELECT 1 FROM cn110_club_request_r26 WHERE club_id=$club AND account_id=$owner AND invite=0 AND expires>$now") == 1 ? Join(owner,club) : "没有有效申请。";
                        bool existingInvite = Num("SELECT 1 FROM cn110_club_request_r26 WHERE club_id=$club AND account_id=$owner AND invite=1") == 1;
                        if (Cn110ClubMutationReplayR117.TryReplay(db,tx,account,character,club,"invite",
                            owner,"pending",existingInvite,out string inviteReplay)) return inviteReplay;
                        Write("INSERT OR IGNORE INTO cn110_club_request_r26(club_id,account_id,invite,expires) VALUES($club,$owner,1,0)");
                        const string inviteResponse="邀请已保存，对方可在收件列表接受。";
                        Cn110ClubMutationReplayR117.Save(db,tx,account,character,club,"invite",
                            owner,"pending",inviteResponse,now.ToUnixTimeSeconds());
                        return inviteResponse;
                    case "members":
                        if (club == 0) return "请先入会。";
                        if (Presence == null) return "在线状态暂不可用。";
                        var members = new System.Collections.Generic.List<string>();
                        q.CommandText = "SELECT m.account_id,min(c.character_id) id FROM cn110_club_member_r26 m JOIN character c USING(account_id) WHERE m.club_id=$club GROUP BY m.account_id HAVING id>$n ORDER BY id LIMIT 5";
                        using (var reader = q.ExecuteReader())
                            while (reader.Read()) members.Add($"{reader.GetInt64(1)} {(Presence(reader.GetInt64(0)) < 0 ? "在线" : "离线")}");
                        return members.Count == 0 ? "没有更多成员。" : string.Join(" / ", members);
                    case "kick":
                        if (!leader) return "仅会长可移除成员。";
                        long target = Num("SELECT m.account_id FROM cn110_club_member_r26 m JOIN character c USING(account_id) WHERE m.club_id=$club AND c.character_id=$n");
                        if (target == 0 || target == account) return "只能移除本会的其他成员。";
                        if (CanCheckRemoval?.Invoke() != true) return "无法确认单进程在线状态，已取消移除。";
                        var lastSeen = Presence?.Invoke(target);
                        if (lastSeen == null || lastSeen < 0) return "成员在线或状态无法确认。";
                        q.Parameters.AddWithValue("$target", target);
                        long lastLogin = Num("SELECT coalesce(unixepoch(last_login), unixepoch(created_at),$now) FROM account WHERE account_id=$target");
                        if (now.ToUnixTimeSeconds() - Math.Max(lastSeen.Value,lastLogin) < 3L*86400)
                            return "只可移除已确认离线满三天的成员。";
                        Write("DELETE FROM cn110_club_member_r26 WHERE club_id=$club AND account_id=$target");
                        Write("INSERT INTO cn110_club_reminder_r27(account_id,removed_at) VALUES($target,$now) ON CONFLICT(account_id) DO UPDATE SET removed_at=$now");
                        return "已移除成员并留下游乐会收件提醒。";
                    case "inbox":
                        if (Cn110ClubReminderReplayR106.TryTakeOrReplay(db,tx,account,now.ToUnixTimeSeconds(),out string reminder))
                            return reminder;
                        string inbox = leader
                            ? Str("SELECT group_concat(id,',') FROM (SELECT min(c.character_id) id FROM cn110_club_request_r26 r JOIN character c USING(account_id) WHERE r.club_id=$club AND invite=0 AND expires>$now GROUP BY r.account_id HAVING id>$n ORDER BY id LIMIT 8)")
                            : Str("SELECT group_concat(club_id,',') FROM (SELECT club_id FROM cn110_club_request_r26 WHERE account_id=$a AND invite=1 AND club_id>$n ORDER BY club_id LIMIT 8)");
                        return inbox == "" ? "没有待处理记录。" : (leader ? "申请角色号 " : "邀请游乐会号 ") + inbox;
                    default: return "未知游乐会命令。";
                }
            }

            string notice = Run();
            // L487 is an automatic tier reward, not a reward tied to the sign
            // button.  Any successful club UI/compatibility action is therefore
            // also a safe retry point.  The personal row is account scoped and
            // deliberately survives leave/kick, so an ex-member can still receive
            // a pending tier without rejoining.  Deliver itself and rank_paid are
            // in this transaction, preserving the existing exactly-once behavior.
            if (notice != "未知游乐会命令。" && club>0)
                Cn110ClubBaselineRewardR108.EnsurePersonal(db,tx,account);
            if (notice != "未知游乐会命令。" &&
                Num("SELECT EXISTS(SELECT 1 FROM cn110_club_personal_r26 WHERE account_id=$a)") == 1)
                notice += Cn110ClubHonorR27.Deliver(db, tx, account, character, Num(Personal), now.ToUnixTimeSeconds(), RewardAvailable);
            if(leftClub>0)
                Cn110ClubLeaveReplayR102.Save(db,tx,account,character,leftClub,leftAsLeader,notice,now.ToUnixTimeSeconds());
            if(command.Verb!="inbox" && notice!="未知游乐会命令。")
                Cn110ClubReminderReplayR106.Acknowledge(db,tx,account);
            tx.Commit();
            return notice;
        }
        catch (Exception ex) when (ex is SqliteException or System.Data.DBConcurrencyException)
        { return "游乐会存档暂不可用，请重试。"; }
    }
}
