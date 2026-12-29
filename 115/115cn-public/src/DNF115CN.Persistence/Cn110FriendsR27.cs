#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record Cn110FriendCommand(string Verb, long Peer = 0, string Text = "")
{
    public static Cn110FriendCommand? Parse(byte[] title)
    {
        if (title.Length < 4 || !title.AsSpan(0,4).SequenceEqual("#pal"u8) ||
            title.Length > 4 && title[4] != 32) return null;
        if (title.Length == 4) return new("me");
        if (title.Length > 48) return new("help");
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        string[] args;
        try { args = Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)
            .GetString(title,5,title.Length-5).Split(' ',3,StringSplitOptions.RemoveEmptyEntries); }
        catch (DecoderFallbackException) { return new("help"); }
        if (args.Length == 0) return new("me");
        var verb = args[0];
        if (verb == "chron" || verb == "chapter")
        {
            if (verb == "chron" && args.Length == 1) return new("chron", 1);
            if (args.Length >= 2 && int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out var value) &&
                value >= 0 && (verb == "chapter" || value is >= 1 and <= 32767))
            {
                if (args.Length == 2) return new(verb, value);
                if (verb == "chapter" && int.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out var page) &&
                    page is >= 1 and <= 32767) return new(verb, value, args[2]);
            }
            return new("chron-help");
        }
        if (args.Length == 1 && verb is "chars" or "pending") return new(verb);
        if (args.Length == 1 && verb is "rep" or "on" or "off" or "list" or "in" or "blocks" or "clear" or "busy" or "away" or "here") return new(verb);
        if (args.Length < 2 || !long.TryParse(args[1],NumberStyles.None,CultureInfo.InvariantCulture,out var id) || id < 1) return new("help");
        if (verb == "look" && id <= ushort.MaxValue)
        {
            if (args.Length == 2) return new(verb,id);
            string part=args[2];
            if (part.Length>=2 && part.Length<=4 && part[0] is 'g' or 'a' or 'b' &&
                int.TryParse(part.AsSpan(1),NumberStyles.None,CultureInfo.InvariantCulture,out int page) && page>=1)
                return new(verb,id,part);
            return new("help");
        }
        if (args.Length == 2 && verb is "invite" or "accept" or "remove" or "chars" or "pending") return new(verb,id);
        if (args.Length == 2 && verb is "list" or "in" or "blocks" or "add" or "ok" or "del" or "block" or "unblock" or "group" or "note") return new(verb,id);
        if (args.Length == 3 && verb is "group" or "note" or "msg" &&
            args[2].Length <= (verb == "msg" ? 36 : 12) && args[2].All(c => char.IsLetterOrDigit(c) || char.IsPunctuation(c) || c == ' '))
            return new(verb,id,args[2]);
        return new("help");
    }
}

public sealed record Cn110FriendResult(string Notice, string? Whisper = null);

public sealed partial class Cn110FriendsR27(SqliteConnectionFactory factory)
{
    private const string PublicWornR30 = """
        SELECT i.slot,i.item_id FROM character_item i
        JOIN character c ON c.character_id=i.character_id
        WHERE c.account_id=$account AND i.character_id=$actor AND i.space=3
        ORDER BY i.slot
        """;

    public string PublicCharacter(long account, ushort actor, string part)
    {
        int page=1;
        if (part.Length>0 && (part.Length is <2 or >4 || part[0] is not ('g' or 'a' or 'b') ||
            !int.TryParse(part.AsSpan(1),NumberStyles.None,CultureInfo.InvariantCulture,out page) || page<1))
            return "分页格式为 g1、a1 或 b1。";
        var target=new SqliteCharacterStore(factory).Find(account,actor);
        if (target==null) return "目标角色不存在。";
        if (part.Length==0 || part[0]=='g')
        {
            using var db=factory.Open();
            using var query=db.CreateCommand();
            query.CommandText=PublicWornR30;
            query.Parameters.AddWithValue("$account",account);
            query.Parameters.AddWithValue("$actor",actor);
            using var reader=query.ExecuteReader();
            var worn=new List<(int Slot,uint Item)>();
            while (reader.Read()) worn.Add((reader.GetInt32(0),checked((uint)reader.GetInt64(1))));
            if (part.Length==0)
            {
                uint Pet(short slot)=>worn.FirstOrDefault(item=>item.Slot==slot).Item;
                var overview=new SqliteExplorerStore(factory).VisibleOverview(account,actor);
                string club="未设置";
                if (overview is { } visible && visible.Name.Length>0)
                {
                    Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                    string name=Encoding.GetEncoding(936).GetString(visible.Name).TrimEnd('\0');
                    if (name.Length is >0 and <=32 && !name.Any(char.IsControl)) club=name;
                }
                var stage = target.Level>=115 ? factory.PlayTasks?.PublicMistStage(account) : null;
                string mist = stage.HasValue ? $"迷雾誓约 {stage} 阶。" : "";
                return $"{target.Name} Lv.{target.Level}，冒险团 {club}，职业 {target.Job}/{target.Growth}，觉醒 {target.Awakening}。{mist}"
                    + $"宠物 {Pet(26)}，幻化 {Pet(33)}。#pal look {actor} g1 查穿戴，a1、b1 查两页技能。";
            }
            return Browse("装备",worn.Where(item=>item.Slot is not (26 or 33))
                .Select(item=>$"{item.Slot}位 {item.Item}"));
        }
        var pages=new SqliteSkillStore(factory).Saved(account,actor);
        var index=part[0]=='a' ? 0 : 1;
        var skills=pages!=null && pages.Length>index ? pages[index].Skills : Array.Empty<LearnedSkillRecord>();
        return Browse($"技能页{index+1}",skills.Where(skill=>skill.Level>0).OrderBy(skill=>skill.Id)
            .Select(skill=>$"{skill.Id} Lv.{skill.Level}"));

        string Browse(string name,IEnumerable<string> values)
        {
            var rows=values.ToArray();
            int count=Math.Max(1,(rows.Length+5)/6);
            if (page>count) return $"{name}共 {count} 页。";
            string body=rows.Length==0 ? "无" : string.Join("、",rows.Skip((page-1)*6).Take(6));
            return $"{target.Name} {name} {page}/{count}：{body}";
        }
    }

    public const string Schema = """
        CREATE TABLE IF NOT EXISTS cn110_pal_profile(
            account_id INTEGER PRIMARY KEY REFERENCES account(account_id) ON DELETE CASCADE,
            representative INTEGER, presence TEXT NOT NULL DEFAULT '在线' CHECK(presence IN ('在线','忙碌','暂离')), accepts INTEGER NOT NULL DEFAULT 1 CHECK(accepts IN (0,1)));
        CREATE TABLE IF NOT EXISTS cn110_pal_peer(
            owner INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
            peer INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
            state TEXT NOT NULL CHECK(state IN ('pending','friend','blocked')),
            note TEXT NOT NULL DEFAULT '', category TEXT NOT NULL DEFAULT '',
            PRIMARY KEY(owner,peer), CHECK(owner<>peer));
        """;

    public static void EnsureTables(SqliteConnection db)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = Schema + CharacterFriendSchema + FriendDurableSchemaR1200;
        cmd.ExecuteNonQuery();
    }

    public Cn110FriendResult Execute(long owner, long actor, Cn110FriendCommand command,
        string operationKeyR1200, long authentication, long selection, ushort sequence, Func<long,bool>? online = null,
        Func<long,long,byte?>? characterChannel = null)
    {
        try
        {
            using var db = factory.Open();
            using var tx = db.BeginTransaction(deferred:false);
            using var q = db.CreateCommand();
            q.Transaction = tx;
            q.Parameters.AddWithValue("$a",owner);
            q.Parameters.AddWithValue("$c",actor);
            q.Parameters.AddWithValue("$p",command.Peer);
            q.Parameters.AddWithValue("$s",command.Text);
            object? One(string sql) { q.CommandText = sql; return q.ExecuteScalar(); }
            long Count(string sql) => Convert.ToInt64(One(sql) ?? 0);
            int Write(string sql) { q.CommandText=sql; return q.ExecuteNonQuery(); }
            const string Pair = "((owner=$a AND peer=$p) OR (owner=$p AND peer=$a))";
            if (One("SELECT name FROM character WHERE account_id=$a AND character_id=$c") is not string name)
                return new("当前角色已切换。");
            if (TryReplayFriendR1200(db, tx, operationKeyR1200, owner, actor,
                    command, out Cn110FriendResult replayR1200))
            {
                tx.Commit();
                return replayR1200;
            }
            string Roster(string kind)
            {
                bool incoming = kind == "in";
                string other = incoming ? "r.owner" : "r.peer";
                string predicate = incoming ? "r.peer=$a AND state='pending'" :
                    kind == "list" ? "r.owner=$a AND state='friend'" : "r.owner=$a AND state='blocked'";
                q.CommandText = $"""
                    SELECT {other},coalesce((SELECT name FROM character WHERE account_id={other}
                        AND character_id=f.representative),(SELECT name FROM character WHERE account_id={other} ORDER BY slot LIMIT 1),'无角色'),
                        note,category,coalesce(f.presence,'在线') FROM cn110_pal_peer r LEFT JOIN cn110_pal_profile f ON f.account_id={other}
                    WHERE {predicate} AND {other}>$p ORDER BY {other} LIMIT 4
                    """;
                var rows = new List<string>();
                using var reader = q.ExecuteReader();
                while (reader.Read())
                {
                    long id = reader.GetInt64(0);
                    string state = kind == "list" && online != null ? online(id) ? " "+reader.GetString(4) : " 离线" : "";
                    rows.Add($"{id} {reader.GetString(1)}{state}" + (reader.GetString(2) is {Length:>0} n ? $" 备注:{n}" : "") +
                        (reader.GetString(3) is {Length:>0} g ? $" 组:{g}" : ""));
                }
                return rows.Count == 0 ? "没有更多记录。" : string.Join(" / ",rows);
            }
            Cn110FriendResult Act()
            {
                switch (command.Verb)
                {
                    case "chars": case "pending": case "invite": case "accept": case "remove":
                        return new(CharacterFriends(q,owner,actor,command,characterChannel));
                    case "me":
                        return new($"我的好友号 {owner}。接收申请 " +
                            (Count("SELECT coalesce((SELECT accepts FROM cn110_pal_profile WHERE account_id=$a),1)") == 1 ? "开。" : "关。"));
                    case "on": case "off":
                        q.Parameters.AddWithValue("$allow",command.Verb=="on" ? 1 : 0);
                        Write("INSERT INTO cn110_pal_profile(account_id,accepts) VALUES($a,$allow) ON CONFLICT(account_id) DO UPDATE SET accepts=$allow");
                        return new("申请设置已保存。");
                    case "busy": case "away": case "here":
                        string status = command.Verb switch { "busy" => "忙碌", "away" => "暂离", _ => "在线" };
                        q.Parameters.AddWithValue("$status",status);
                        Write("INSERT INTO cn110_pal_profile(account_id,presence) VALUES($a,$status) ON CONFLICT(account_id) DO UPDATE SET presence=$status");
                        return new($"社交状态已设为{status}。");
                    case "rep":
                        Write("INSERT INTO cn110_pal_profile(account_id,representative) VALUES($a,$c) ON CONFLICT(account_id) DO UPDATE SET representative=$c");
                        return new($"代表角色已设为 {name}。");
                    case "clear":
                        Write("UPDATE cn110_pal_peer SET category='' WHERE owner=$a AND state='friend'");
                        return new("自己的好友分组已清空。");
                    case "list": case "blocks": case "in": return new(Roster(command.Verb));
                    case "help": return new("查看自己的好友号用 #pal。好友列表用 #pal list，申请用 #pal add 好友号。");
                }
                if (owner == command.Peer || Count("SELECT count(*) FROM account WHERE account_id=$p AND disabled=0") != 1) return new("好友号无效。");
                string mine = One("SELECT state FROM cn110_pal_peer WHERE owner=$a AND peer=$p") as string ?? "";
                string theirs = One("SELECT state FROM cn110_pal_peer WHERE owner=$p AND peer=$a") as string ?? "";
                switch (command.Verb)
                {
                    case "block":
                        Write(RemoveBlockedCharacterPairs);
                        Write("DELETE FROM cn110_pal_peer WHERE owner=$p AND peer=$a AND state<>'blocked'");
                        Write("INSERT INTO cn110_pal_peer(owner,peer,state) VALUES($a,$p,'blocked') ON CONFLICT(owner,peer) DO UPDATE SET state='blocked',category=''");
                        return new("已加入黑名单。");
                    case "unblock":
                        Write("DELETE FROM cn110_pal_peer WHERE owner=$a AND peer=$p AND state='blocked'");
                        return new("已移出自己的黑名单。");
                    case "note" when mine == "blocked":
                        Write("UPDATE cn110_pal_peer SET note=$s WHERE owner=$a AND peer=$p");
                        return new("黑名单备注已保存。");
                }
                if (mine=="blocked" || theirs=="blocked") return new("当前关系不允许此操作。");
                switch (command.Verb)
                {
                    case "add":
                        if (mine=="friend") return new("已经是好友。");
                        if (theirs=="pending") return new("对方已申请，请用 ok 接受。");
                        if (mine=="pending") return new("申请已在等待中。");
                        if (Count("SELECT coalesce((SELECT accepts FROM cn110_pal_profile WHERE account_id=$p),1)") == 0) return new("对方已关闭好友申请。");
                        if (Count("SELECT count(*) FROM cn110_pal_peer WHERE state='pending' AND (owner=$a OR peer=$p)") >= 200)
                            return new("待处理申请过多。");
                        Write("INSERT INTO cn110_pal_peer(owner,peer,state) VALUES($a,$p,'pending')");
                        return new("好友申请已发送。");
                    case "ok":
                        if (theirs!="pending") return new("没有待接受的申请。");
                        Write("UPDATE cn110_pal_peer SET state='friend' WHERE owner=$p AND peer=$a");
                        Write("INSERT INTO cn110_pal_peer(owner,peer,state) VALUES($a,$p,'friend')");
                        return new("已互为好友。");
                    case "del":
                        Write("DELETE FROM cn110_pal_peer WHERE "+Pair+" AND state<>'blocked'");
                        return new("好友或待处理申请已移除。");
                }
                if (mine!="friend" || theirs!="friend") return new("仅可对已接受的好友操作。");
                if (command.Verb=="msg") return new("私信已提交。",$"好友 {name}（{owner}）：{command.Text}");
                if (command.Verb=="note" || command.Verb=="group")
                {
                    Write("UPDATE cn110_pal_peer SET "+(command.Verb=="note"?"note":"category")+"=$s WHERE owner=$a AND peer=$p");
                    return new("私人设置已保存。");
                }
                return new("未知好友操作。");
            }
            var result = Act();
            SaveFriendReceiptR1200(db, tx, operationKeyR1200, owner, actor, authentication, selection,
                sequence, command, result);
            tx.Commit();
            return result;
        }
        catch (SqliteException) { return new("好友资料暂不可用，请重试。"); }
    }
}
