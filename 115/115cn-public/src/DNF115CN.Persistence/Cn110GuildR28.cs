#nullable enable
using System;
using System.Globalization;
using System.Linq;
using System.Text;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record Cn110GuildOrderR28(string Verb, string Text = "", long Target = 0)
{
    public static Cn110GuildOrderR28? Parse(byte[] title)
    {
        if (title.Length == 6 && title.AsSpan().SequenceEqual("#guild"u8)) return new("me");
        if (title.Length is < 8 or > 48 || !title.AsSpan(0,7).SequenceEqual("#guild "u8)) return null;
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        string tail;
        try { tail = Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback).GetString(title,7,title.Length-7); }
        catch (DecoderFallbackException) { return null; }
        var words = tail.Split(' ',2);
        if (words.Length == 1)
            return words[0] is "me" or "list" or "found" or "leave" or "sign" or "today" or "rep" or "requests" or
                "invites" or "open" or "closed" or "log" or "roster" or "disband" or "withdraw" or "ranks" or "admins" or "buff" ? new(words[0]) : null;
        string arg = words[1];
        if (words[0]=="hall") return new("hall",arg);
        if (words[0]=="buff") return new("buff",arg);
        if (words[0] is "new" or "find" or "motto" or "about" or "say" or "role")
            return arg.Length is > 0 and <= 32 && arg == arg.Trim() && !arg.Any(char.IsControl) ? new(words[0],arg) : null;
        return words[0] is "back" or "apply" or "cancel" or "ok" or "deny" or "invite" or "accept" or "decline" or
            "deputy" or "member" or "lead" or "kick" or "detail" or "disband" or "roster" or "list" or "requests" or "invites" or "today" or "ranks" or "admins"
            && long.TryParse(arg, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id>0 ? new(words[0],Target:id) : null;
    }
}

public sealed partial class Cn110GuildR28(SqliteConnectionFactory factory, TimeProvider clock, TimeSpan offset, int? foundingGold)
{
    public const string Ddl = """
        CREATE TABLE IF NOT EXISTS cn110_guild_r28(
            guild_id INTEGER PRIMARY KEY AUTOINCREMENT, leader INTEGER NOT NULL UNIQUE REFERENCES character(character_id) ON DELETE RESTRICT,
            name TEXT NOT NULL UNIQUE COLLATE NOCASE, motto TEXT NOT NULL DEFAULT '', about TEXT NOT NULL DEFAULT '',
            open INTEGER NOT NULL DEFAULT 0 CHECK(open IN (0,1)), member_label TEXT NOT NULL DEFAULT '成员');
        CREATE TABLE IF NOT EXISTS cn110_guild_member_r28(
            character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,
            guild_id INTEGER NOT NULL REFERENCES cn110_guild_r28(guild_id) ON DELETE CASCADE,
            deputy INTEGER NOT NULL DEFAULT 0 CHECK(deputy IN (0,1)), representative INTEGER NOT NULL DEFAULT 0 CHECK(representative IN (0,1)),
            sign_day TEXT NOT NULL DEFAULT '');
        CREATE TABLE IF NOT EXISTS cn110_guild_proposal_r28(
            character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE, name TEXT NOT NULL UNIQUE COLLATE NOCASE,
            fee INTEGER NOT NULL CHECK(fee>0), supporter INTEGER REFERENCES character(character_id) ON DELETE SET NULL);
        CREATE TABLE IF NOT EXISTS cn110_guild_wait_r28(
            character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE, until_day TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS cn110_guild_request_r28(
            guild_id INTEGER NOT NULL REFERENCES cn110_guild_r28(guild_id) ON DELETE CASCADE,
            character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
            invite INTEGER NOT NULL CHECK(invite IN (0,1)), PRIMARY KEY(guild_id,character_id,invite));
        CREATE TABLE IF NOT EXISTS cn110_guild_chat_r28(
            message_id INTEGER PRIMARY KEY AUTOINCREMENT, guild_id INTEGER NOT NULL REFERENCES cn110_guild_r28(guild_id) ON DELETE CASCADE,
            author TEXT NOT NULL, body TEXT NOT NULL);
        """;

    private const string AdminRoster = """
        SELECT group_concat(line,' / ') FROM (
            SELECT m.character_id||' '||c.name||' '||CASE WHEN g.leader=m.character_id THEN '会长'
                WHEN m.deputy=1 THEN '副会长' ELSE g.member_label END line
            FROM cn110_guild_member_r28 m JOIN cn110_guild_r28 g USING(guild_id) JOIN character c USING(character_id)
            WHERE m.guild_id=$g AND m.character_id>$n ORDER BY m.character_id LIMIT 4);
        """;
    private const string AttendanceRanks = """
        SELECT group_concat(line,' / ') FROM (
            SELECT g.name||' '||COUNT(m.character_id)||'人' line FROM cn110_guild_r28 g
            JOIN cn110_guild_member_r28 m ON m.guild_id=g.guild_id AND m.sign_day BETWEEN $month AND $day
            GROUP BY g.guild_id,g.name ORDER BY COUNT(m.character_id) DESC,g.guild_id LIMIT 4 OFFSET $offset);
        """;

    public static void EnsureTables(SqliteConnection db)
    {
        using var cmd=db.CreateCommand(); cmd.CommandText=Ddl+"\n"+HallDdl+"\n"+BuffDdl+"\n"+HallReplayDdlR91+"\n"+FoundingReplayDdlR92+"\n"+DisbandReplayDdlR93+"\n"+LeadershipReplayDdlR94+"\n"+LeaveReplayDdlR95+"\n"+KickReplayDdlR96+"\n"+JoinReplayDdlR97+"\n"+RequestDecisionReplayDdlR99+"\n"+SignReplayDdlR100+"\n"+ProposalReplayDdlR101+"\n"+CommunityMutationReplayDdlR117+"\n"+Cn110GuildWarehouseR152.Ddl; cmd.ExecuteNonQuery();
        MigrateGuildMembershipR300(db);
        MigrateNativeGuildSchema(db);
    }

    public string Execute(long account, long character, Cn110GuildOrderR28 order)
    {
        try
        {
            using var db=factory.Open();
            using var tx=db.BeginTransaction(deferred:false);
            using var q=db.CreateCommand(); q.Transaction=tx;
            void Bind(string key, object value) => q.Parameters.AddWithValue(key,value);
            long Num(string sql) { q.CommandText=sql; return Convert.ToInt64(q.ExecuteScalar() ?? 0,CultureInfo.InvariantCulture); }
            string Str(string sql) { q.CommandText=sql; return Convert.ToString(q.ExecuteScalar(),CultureInfo.InvariantCulture) ?? ""; }
            int Write(string sql) { q.CommandText=sql; return q.ExecuteNonQuery(); }
            Bind("$a",account); Bind("$c",character); Bind("$n",order.Target); Bind("$text",order.Text);
            var day=(clock.GetUtcNow().ToOffset(offset)-TimeSpan.FromHours(6)).Date;
            Bind("$day",day.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture));
            Bind("$next",day.AddDays(1).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture));
            if (Num("SELECT 1 FROM character WHERE character_id=$c AND account_id=$a") != 1) return "当前角色不可用。";
            long guild=Num("SELECT guild_id FROM cn110_guild_member_r28 WHERE character_id=$c");
            Bind("$g",guild);
            bool leader=guild!=0 && Num("SELECT leader FROM cn110_guild_r28 WHERE guild_id=$g")==character;
            bool officer=leader || Num("SELECT deputy FROM cn110_guild_member_r28 WHERE character_id=$c")==1;
            bool Waiting(long whom)
            {
                if (q.Parameters.Contains("$w")) q.Parameters.RemoveAt("$w");
                Bind("$w",whom);
                return Num("SELECT 1 FROM cn110_guild_wait_r28 WHERE character_id=$w AND until_day>$day")==1;
            }
            string Join(long who,long dest,long receiptActor=0,string receiptOperation="")
            {
                Bind("$who",who); Bind("$dest",dest);
                if (Waiting(who)) return "主动退会后，请等到次日06:00。";
                if (Write("INSERT OR IGNORE INTO cn110_guild_member_r28(character_id,guild_id,rank) SELECT $who,$dest,CASE WHEN leader=$who THEN 1 ELSE 5 END FROM cn110_guild_r28 WHERE guild_id=$dest AND EXISTS(SELECT 1 FROM character WHERE character_id=$who)")==0) return "角色已有公会或目标不存在。";
                Write("DELETE FROM cn110_guild_kick_receipt_r96 WHERE target_character=$who");
                Write("DELETE FROM cn110_guild_request_r28 WHERE character_id=$who");
                Write("DELETE FROM cn110_guild_proposal_r28 WHERE character_id=$who");
                Write("DELETE FROM cn110_guild_wait_r28 WHERE character_id=$who");
                string response=$"已加入公会 #{dest}。";
                if(receiptActor>0) SaveJoinReceiptR97(db,tx,who,dest,receiptActor,receiptOperation,response,
                    clock.GetUtcNow().ToUnixTimeSeconds());
                return response;
            }
            string Run()
            {
                switch(order.Verb)
                {
                    case "hall": return Hall(q,guild,character,leader,order.Text,clock.GetUtcNow().ToUnixTimeSeconds());
                    case "buff": return Buff(q,guild,leader,order.Text,clock.GetUtcNow().ToUnixTimeSeconds());
                    case "me":
                        if (guild==0) return $"角色 #{character} 尚未入会。#guild list 查看公会。";
                        return Str("SELECT name||' #'||guild_id||' '||CASE WHEN leader=$c THEN '会长' WHEN deputy=1 THEN '副会长' ELSE member_label END||CASE WHEN representative=1 THEN ' 代表角色' ELSE '' END||' 公告 '||motto FROM cn110_guild_r28 JOIN cn110_guild_member_r28 USING(guild_id) WHERE character_id=$c");
                    case "new":
                        if (guild!=0 || Waiting(character)) return "已有公会或仍处于退会等待期。";
                        if (foundingGold is not >0) return "服主尚未设置建会金币。";
                        Bind("$fee",foundingGold.Value);
                        if (Num("SELECT 1 FROM cn110_guild_r28 WHERE name=$text")!=0) return "公会名已使用。";
                        int proposalCreated=Write("INSERT OR IGNORE INTO cn110_guild_proposal_r28(character_id,name,fee) VALUES($c,$text,$fee)");
                        if (proposalCreated==0)
                        {
                            if (Num("SELECT 1 FROM cn110_guild_proposal_r28 WHERE character_id=$c AND name=$text AND fee=$fee")==0) return "已有不同申请或名称已被申请。#guild withdraw 可撤回建会申请。";
                        }
                        else ClearProposalReceiptsR101(db,tx,character);
                        return $"待另一账号角色输入 #guild back {character}。建会需 {foundingGold} 金币，认可后由发起人输入 #guild found。";
                    case "back":
                        if (TryReplayProposalR101(db,tx,order.Target,character,"back",out string backReplay))
                            return backReplay;
                        if (Write("UPDATE cn110_guild_proposal_r28 SET supporter=$c WHERE character_id=$n AND supporter IS NULL AND $a<>(SELECT account_id FROM character WHERE character_id=$n)")==0) return "没有可认可的其他账号申请。";
                        string backedName=Str("SELECT name FROM cn110_guild_proposal_r28 WHERE character_id=$n AND supporter=$c");
                        long backedFee=Num("SELECT fee FROM cn110_guild_proposal_r28 WHERE character_id=$n AND supporter=$c");
                        if(backedName.Length==0 || backedFee<=0) throw new System.Data.DBConcurrencyException("Guild proposal endorsement could not be read");
                        const string backResponse="已认可建会。";
                        SaveProposalReceiptR101(db,tx,order.Target,character,"back",backedName,backedFee,backResponse,clock.GetUtcNow().ToUnixTimeSeconds());
                        return backResponse;
                    case "found":
                        if (guild!=0 && TryReplayFoundingR92(db,tx,account,character,guild,out string foundingReplay))
                            return foundingReplay;
                        if (guild!=0 || Waiting(character) || foundingGold is not >0) return "当前不能建会。";
                        long fee=Num("SELECT fee FROM cn110_guild_proposal_r28 WHERE character_id=$c AND supporter IS NOT NULL");
                        if (fee!=foundingGold.Value) return "需已认可且费用匹配的申请。";
                        string foundingName=Str("SELECT name FROM cn110_guild_proposal_r28 WHERE character_id=$c AND supporter IS NOT NULL");
                        long foundingSupporter=Num("SELECT supporter FROM cn110_guild_proposal_r28 WHERE character_id=$c AND supporter IS NOT NULL");
                        if (foundingName.Length==0 || foundingSupporter<=0) return "需已认可且费用匹配的申请。";
                        Bind("$fee",fee);
                        if (Num("SELECT 1 FROM cn110_guild_r28 WHERE name=(SELECT name FROM cn110_guild_proposal_r28 WHERE character_id=$c)")!=0) return "公会名已使用。";
                        if (Write("UPDATE character_wallet SET gold=gold-$fee WHERE character_id=$c AND gold>=$fee")!=1) return "角色金币不足。";
                        Write("INSERT INTO cn110_guild_r28(leader,name) SELECT $c,name FROM cn110_guild_proposal_r28 WHERE character_id=$c");
                        long created=Num("SELECT last_insert_rowid()");
                        string result=Join(character,created);
                        if (Num("SELECT guild_id FROM cn110_guild_member_r28 WHERE character_id=$c")!=created)
                            throw new System.Data.DBConcurrencyException("Guild founding membership could not be committed");
                        SaveFoundingReceiptR92(db,tx,account,character,foundingSupporter,created,foundingName,fee,
                            result,clock.GetUtcNow().ToUnixTimeSeconds());
                        return result;
                    case "list":
                    case "find":
                        return Listed("SELECT group_concat(line,' / ') FROM (SELECT g.guild_id||' '||g.name line FROM cn110_guild_r28 g JOIN character c ON c.character_id=g.leader WHERE g.guild_id>$n AND (instr(lower(g.name),lower($text))>0 OR instr(lower(c.name),lower($text))>0) ORDER BY g.guild_id LIMIT 4)");
                    case "admins":
                        if (!leader) return "仅会长可查成员设置。";
                        return Listed(AdminRoster);
                    case "ranks":
                        if (order.Target>1000000) return "页码无效。";
                        Bind("$offset",Math.Max(0,order.Target-1)*4);
                        Bind("$month",day.ToString("yyyy-MM",CultureInfo.InvariantCulture)+"-01");
                        return "本月签到人数榜：" + Listed(AttendanceRanks);
                    case "detail":
                        return Listed("SELECT g.name||' 会长 '||c.name||CASE open WHEN 1 THEN ' 自由加入 ' ELSE ' 需审批 ' END||about||' 公告 '||motto FROM cn110_guild_r28 g JOIN character c ON c.character_id=g.leader WHERE guild_id=$n");
                    case "apply":
                        if (TryReplayJoinR97(db,tx,character,order.Target,character,"apply",out string applyReplay))
                            return applyReplay;
                        if (guild!=0 || Waiting(character)) return "已有公会或仍处于退会等待期。";
                        if (Num("SELECT 1 FROM cn110_guild_r28 WHERE guild_id=$n")==0) return "公会不存在。";
                        if (Num("SELECT open FROM cn110_guild_r28 WHERE guild_id=$n")==1) return Join(character,order.Target,character,"apply");
                        ClearRequestDecisionR99(db,tx,order.Target,character,invite:false);
                        Write("INSERT OR IGNORE INTO cn110_guild_request_r28(guild_id,character_id,invite) VALUES($n,$c,0)");
                        return "已申请加入。";
                    case "withdraw":
                        if (TryReplayProposalR101(db,tx,character,character,"withdraw",out string withdrawReplay))
                            return withdrawReplay;
                        string withdrawnName=Str("SELECT name FROM cn110_guild_proposal_r28 WHERE character_id=$c");
                        long withdrawnFee=Num("SELECT fee FROM cn110_guild_proposal_r28 WHERE character_id=$c");
                        if(withdrawnName.Length==0 || withdrawnFee<=0) return "无建会申请。";
                        if(Write("DELETE FROM cn110_guild_proposal_r28 WHERE character_id=$c")!=1)
                            throw new System.Data.DBConcurrencyException("Guild proposal withdrawal could not be committed");
                        const string withdrawResponse="已撤回建会申请。";
                        SaveProposalReceiptR101(db,tx,character,character,"withdraw",withdrawnName,withdrawnFee,withdrawResponse,clock.GetUtcNow().ToUnixTimeSeconds());
                        return withdrawResponse;
                    case "cancel":
                        if (TryReplayRequestDecisionR99(db,tx,order.Target,character,character,"cancel",out string cancelReplay))
                            return cancelReplay;
                        if (Write("DELETE FROM cn110_guild_request_r28 WHERE guild_id=$n AND character_id=$c AND invite=0")==0) return "无此申请。";
                        const string cancelResponse="已撤回入会申请。";
                        SaveRequestDecisionR99(db,tx,order.Target,character,character,"cancel",cancelResponse,clock.GetUtcNow().ToUnixTimeSeconds());
                        return cancelResponse;
                    case "invite":
                        if (!officer) return "需要管理权限。";
                        if (Num("SELECT 1 FROM character WHERE character_id=$n AND NOT EXISTS(SELECT 1 FROM cn110_guild_member_r28 WHERE character_id=$n)")==0 || Waiting(order.Target)) return "对方不能加入。";
                        ClearRequestDecisionR99(db,tx,guild,order.Target,invite:true);
                        Write("INSERT OR IGNORE INTO cn110_guild_request_r28(guild_id,character_id,invite) VALUES($g,$n,1)");
                        return "邀请已保存。";
                    case "invites": return Listed("SELECT group_concat(guild_id,',') FROM (SELECT guild_id FROM cn110_guild_request_r28 WHERE character_id=$c AND invite=1 AND guild_id>$n ORDER BY guild_id LIMIT 8)");
                    case "requests": return officer ? Listed("SELECT group_concat(character_id,',') FROM (SELECT character_id FROM cn110_guild_request_r28 WHERE guild_id=$g AND invite=0 AND character_id>$n ORDER BY character_id LIMIT 8)") : "需要管理权限。";
                    case "accept":
                    case "decline":
                        if(order.Verb=="accept" && TryReplayJoinR97(db,tx,character,order.Target,character,"accept",out string acceptReplay))
                            return acceptReplay;
                        if(order.Verb=="decline" && TryReplayRequestDecisionR99(db,tx,order.Target,character,character,"decline",out string declineReplay))
                            return declineReplay;
                        if (Num("SELECT 1 FROM cn110_guild_request_r28 WHERE guild_id=$n AND character_id=$c AND invite=1")==0) return "没有这份邀请。";
                        if (order.Verb=="accept") return Join(character,order.Target,character,"accept");
                        if(Write("DELETE FROM cn110_guild_request_r28 WHERE guild_id=$n AND character_id=$c AND invite=1")!=1)
                            throw new System.Data.DBConcurrencyException("Guild invitation decline could not be committed");
                        const string declineResponse="已拒绝邀请。";
                        SaveRequestDecisionR99(db,tx,order.Target,character,character,"decline",declineResponse,clock.GetUtcNow().ToUnixTimeSeconds());
                        return declineResponse;
                    case "ok":
                    case "deny":
                        if (!officer) return "需要管理权限。";
                        if(order.Verb=="ok" && TryReplayJoinR97(db,tx,order.Target,guild,character,"approve",out string approveReplay))
                            return approveReplay;
                        if(order.Verb=="deny" && TryReplayRequestDecisionR99(db,tx,guild,order.Target,character,"deny",out string denyReplay))
                            return denyReplay;
                        if (Num("SELECT 1 FROM cn110_guild_request_r28 WHERE guild_id=$g AND character_id=$n AND invite=0")==0) return "无待批申请。";
                        if (order.Verb=="ok") return Join(order.Target,guild,character,"approve");
                        if(Write("DELETE FROM cn110_guild_request_r28 WHERE guild_id=$g AND character_id=$n AND invite=0")!=1)
                            throw new System.Data.DBConcurrencyException("Guild application denial could not be committed");
                        const string denyResponse="已拒绝申请。";
                        SaveRequestDecisionR99(db,tx,guild,order.Target,character,"deny",denyResponse,clock.GetUtcNow().ToUnixTimeSeconds());
                        return denyResponse;
                    case "deputy": case "member": case "lead": case "kick":
                        if(order.Verb=="lead" && TryReplayLeadershipR94(db,tx,guild,character,order.Target,out string leadershipReplay))
                            return leadershipReplay;
                        if(order.Verb=="kick" && officer && TryReplayKickR96(db,tx,guild,character,order.Target,out string kickReplay))
                            return kickReplay;
                        if (!officer || order.Target==character || Num("SELECT 1 FROM cn110_guild_member_r28 m JOIN cn110_guild_r28 g USING(guild_id) WHERE m.character_id=$n AND m.guild_id=$g AND g.leader<>$n")==0) return "权限不足或目标无效。";
                        if (order.Verb=="kick")
                        {
                            if (!leader && Num("SELECT deputy FROM cn110_guild_member_r28 WHERE character_id=$n")==1) return "不能移除同级成员。";
                            if(Write("DELETE FROM cn110_guild_member_r28 WHERE character_id=$n AND guild_id=$g")!=1)
                                throw new System.Data.DBConcurrencyException("Guild kick could not be committed");
                            const string kickResponse="已移除成员。";
                            SaveKickReceiptR96(db,tx,guild,character,order.Target,kickResponse,
                                clock.GetUtcNow().ToUnixTimeSeconds());
                            return kickResponse;
                        }
                        if (!leader) return "仅会长可任命。";
                        Bind("$rank",order.Verb=="deputy" ? 1 : 0);
                        Bind("$guildRank",order.Verb switch { "lead"=>1, "deputy"=>2, _=>5 });
                        if (order.Verb is "deputy" or "member")
                        {
                            string desiredRank = order.Verb == "deputy" ? "1" : "0";
                            bool rankMatches = Num("SELECT deputy=$rank FROM cn110_guild_member_r28 WHERE character_id=$n AND guild_id=$g") == 1;
                            if (TryReplayGuildMutationR117(db,tx,guild,character,"rank",order.Target,desiredRank,
                                rankMatches,out string rankReplay)) return rankReplay;
                        }
                        if (order.Verb=="lead")
                        {
                            if(Write("UPDATE cn110_guild_r28 SET leader=$n WHERE guild_id=$g AND leader=$c")!=1)
                                throw new System.Data.DBConcurrencyException("Guild leadership transfer could not be committed");
                            Write("UPDATE cn110_guild_member_r28 SET deputy=0,rank=5 WHERE character_id=$c AND guild_id=$g");
                        }
                        Write("UPDATE cn110_guild_member_r28 SET deputy=$rank,rank=$guildRank WHERE character_id=$n AND guild_id=$g");
                        const string rankResponse="职级已保存。";
                        if(order.Verb=="lead") SaveLeadershipReceiptR94(db,tx,guild,character,order.Target,rankResponse,
                            clock.GetUtcNow().ToUnixTimeSeconds());
                        else SaveGuildMutationR117(db,tx,guild,character,"rank",order.Target,
                            order.Verb=="deputy" ? "1" : "0",rankResponse,clock.GetUtcNow().ToUnixTimeSeconds());
                        return rankResponse;
                    case "open": case "closed": case "motto": case "about": case "role":
                        if (!leader) return "仅会长可修改。";
                        string settingValue = order.Verb switch { "open"=>"1", "closed"=>"0", _=>order.Text };
                        bool settingMatches = Num(order.Verb switch {
                            "motto"=>"SELECT motto=$text FROM cn110_guild_r28 WHERE guild_id=$g",
                            "about"=>"SELECT about=$text FROM cn110_guild_r28 WHERE guild_id=$g",
                            "role"=>"SELECT member_label=$text FROM cn110_guild_r28 WHERE guild_id=$g",
                            "open"=>"SELECT open=1 FROM cn110_guild_r28 WHERE guild_id=$g",
                            _=>"SELECT open=0 FROM cn110_guild_r28 WHERE guild_id=$g" }) == 1;
                        if (TryReplayGuildMutationR117(db,tx,guild,character,order.Verb,0,settingValue,
                            settingMatches,out string settingReplay)) return settingReplay;
                        Write(order.Verb switch {
                            "motto"=>"UPDATE cn110_guild_r28 SET motto=$text WHERE guild_id=$g", "about"=>"UPDATE cn110_guild_r28 SET about=$text WHERE guild_id=$g",
                            "role"=>"UPDATE cn110_guild_r28 SET member_label=$text WHERE guild_id=$g",
                            "open"=>"UPDATE cn110_guild_r28 SET open=1 WHERE guild_id=$g", _=>"UPDATE cn110_guild_r28 SET open=0 WHERE guild_id=$g" });
                        const string settingResponse="公会设置已保存。";
                        SaveGuildMutationR117(db,tx,guild,character,order.Verb,0,settingValue,settingResponse,
                            clock.GetUtcNow().ToUnixTimeSeconds());
                        return settingResponse;
                    case "leave":
                        if (TryReplayLeaveR95(db,tx,account,character,guild,
                            Convert.ToString(q.Parameters["$day"].Value,CultureInfo.InvariantCulture)!,out string leaveReplay))
                            return leaveReplay;
                        if (guild==0 || leader) return "未入会，或会长须先委任或解散。";
                        if(Write("DELETE FROM cn110_guild_member_r28 WHERE character_id=$c AND guild_id=$g")!=1)
                            throw new System.Data.DBConcurrencyException("Guild leave membership could not be committed");
                        Write("INSERT INTO cn110_guild_wait_r28(character_id,until_day) VALUES($c,$next) ON CONFLICT(character_id) DO UPDATE SET until_day=excluded.until_day");
                        const string leaveResponse="已主动退会，次日06:00后可加入或建会。";
                        SaveLeaveReceiptR95(db,tx,account,character,guild,
                            Convert.ToString(q.Parameters["$day"].Value,CultureInfo.InvariantCulture)!,
                            Convert.ToString(q.Parameters["$next"].Value,CultureInfo.InvariantCulture)!,leaveResponse,
                            clock.GetUtcNow().ToUnixTimeSeconds());
                        return leaveResponse;
                    case "disband":
                        if (TryReplayDisbandR93(db,tx,account,character,guild,order.Target,out string disbandReplay))
                            return disbandReplay;
                        if (!leader) return "仅会长可解散。";
                        if (order.Target!=guild) return $"确认解散请输入 #guild disband {guild}。";
                        string disbandName=Str("SELECT name FROM cn110_guild_r28 WHERE guild_id=$g AND leader=$c");
                        if(disbandName.Length==0) return "公会状态已变化。";
                        const string disbandResponse="公会已解散。";
                        SaveDisbandReceiptR93(db,tx,account,character,guild,disbandName,disbandResponse,
                            clock.GetUtcNow().ToUnixTimeSeconds());
                        if(Write("DELETE FROM cn110_guild_r28 WHERE guild_id=$g AND leader=$c")!=1)
                            throw new System.Data.DBConcurrencyException("Guild disband could not be committed");
                        return disbandResponse;
                    case "rep":
                        if (guild==0) return "请先加入公会。";
                        bool representativeMatches = Num("SELECT representative FROM cn110_guild_member_r28 WHERE character_id=$c AND guild_id=$g") == 1 &&
                            Num("SELECT count(*) FROM cn110_guild_member_r28 m JOIN character c USING(character_id) WHERE c.account_id=$a AND m.representative=1") == 1;
                        if (TryReplayGuildMutationR117(db,tx,guild,character,"rep",character,"1",
                            representativeMatches,out string representativeReplay)) return representativeReplay;
                        Write("UPDATE cn110_guild_member_r28 SET representative=0 WHERE character_id IN (SELECT character_id FROM character WHERE account_id=$a)");
                        Write("UPDATE cn110_guild_member_r28 SET representative=1 WHERE character_id=$c");
                        const string representativeResponse="当前角色已设为公会代表。";
                        SaveGuildMutationR117(db,tx,guild,character,"rep",character,"1",representativeResponse,
                            clock.GetUtcNow().ToUnixTimeSeconds());
                        return representativeResponse;
                    case "sign":
                        string signDay=Convert.ToString(q.Parameters["$day"].Value,CultureInfo.InvariantCulture)!;
                        if (TryReplaySignR100(db,tx,character,guild,signDay,out string signReplay))
                            return signReplay;
                        if(Write("UPDATE cn110_guild_member_r28 SET sign_day=$day WHERE character_id=$c AND guild_id=$g AND sign_day<$day")!=1)
                            return "未入会或今日已签到。";
                        string signWeek=CurrentWeekString();
                        Bind("$week",signWeek);
                        Write("""
                            UPDATE cn110_guild_member_r28
                            SET weekly_contrib = CASE WHEN COALESCE(contrib_week,'')=$week THEN COALESCE(weekly_contrib,0)+100 ELSE 100 END,
                                total_contrib = COALESCE(total_contrib,0)+100,
                                contrib_week = $week
                            WHERE character_id=$c AND guild_id=$g
                            """);
                        Write("INSERT OR IGNORE INTO cn110_guild_hall_r30(guild_id) VALUES($g)");
                        Write("""
                            UPDATE cn110_guild_hall_r30
                            SET exp=MIN(2147483647,exp+1000),
                                funds=MIN(2147483647,funds+10000),
                                crystal=MIN(2147483647,crystal+1)
                            WHERE guild_id=$g
                            """);
                        Write("INSERT OR IGNORE INTO cn110_guild_hall_ext_r30(guild_id) VALUES($g)");
                        Write("""
                            UPDATE cn110_guild_hall_ext_r30
                            SET today_exp=CASE WHEN COALESCE(today_exp_day,'')=$day THEN MIN(2147483647,COALESCE(today_exp,0)+1000) ELSE 1000 END,
                                today_exp_day=$day,
                                mileage=MIN(2147483647,COALESCE(mileage,0)+10)
                            WHERE guild_id=$g
                            """);
                        AccelerateNpcUpgradesInTx(db, tx, guild, clock.GetUtcNow().ToUnixTimeSeconds(), 1);
                        const string signResponse="已签到。";
                        RecordGuildVisitR300(db,tx,guild,character,signDay,clock.GetUtcNow().ToUnixTimeSeconds());
                        SaveSignReceiptR100(db,tx,character,guild,signDay,signResponse,clock.GetUtcNow().ToUnixTimeSeconds());
                        return signResponse;
                    case "today":
                    case "roster":
                        if (guild==0) return "请先加入公会。";
                        Bind("$signed",order.Verb=="today" ? 1 : 0);
                        return Listed("SELECT group_concat(line,' / ') FROM (SELECT c.character_id||' '||c.name||CASE WHEN m.representative=1 THEN '★' ELSE '' END line FROM cn110_guild_member_r28 m JOIN character c USING(character_id) WHERE guild_id=$g AND character_id>$n AND ($signed=0 OR sign_day=$day) ORDER BY character_id LIMIT 4)");
                    case "say":
                        if (guild==0) return "请先加入公会。";
                        Write("INSERT INTO cn110_guild_chat_r28(guild_id,author,body) SELECT $g,name,$text FROM character WHERE character_id=$c");
                        Write("DELETE FROM cn110_guild_chat_r28 WHERE guild_id=$g AND message_id NOT IN (SELECT message_id FROM cn110_guild_chat_r28 WHERE guild_id=$g ORDER BY message_id DESC LIMIT 20)");
                        return "留言已保存。";
                    case "log":
                        if (guild==0) return "请先加入公会。";
                        return Listed("SELECT group_concat(line,' / ') FROM (SELECT line FROM (SELECT message_id,author||' '||body line FROM cn110_guild_chat_r28 WHERE guild_id=$g ORDER BY message_id DESC LIMIT 2) ORDER BY message_id)");
                    default: return "无此公会命令。";
                }
            }
            string Listed(string sql) { var value=Str(sql); return value=="" ? "无匹配记录。" : value; }
            var message=Run(); tx.Commit(); return message;
        }
        catch (Exception ex) when (ex is SqliteException or System.Data.DBConcurrencyException) { return "公会存档暂不可用，本次操作未提交。"; }
    }
}
