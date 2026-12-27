#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public enum PlayGoalR28 { Clear, Kill, Pickup, Travel, TimedClear, Quest }

public sealed record PlayTaskCommandR28(string Verb, int Slot = 0, string Ticket = "")
{
    public static PlayTaskCommandR28? Parse(byte[] title)
    {
        if (title.Length < 5 || !title.AsSpan(0,5).SequenceEqual("#play"u8) || title.Length > 5 && title[5] != 32) return null;
        if (title.Length > 48 || title.Any(b => b < 32 || b > 126)) return new("help");
        var parts = Encoding.ASCII.GetString(title).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length>=2 && parts[1]=="path") return Cn110PlayTasksR28.ParsePath(parts);
        if (parts.Length>=2 && parts[1]=="tour") return Cn110PlayTasksR28.ParseTour(parts);
        if (parts.Length == 1) return new("d");
        if (parts.Length == 2 && parts[1]=="fog") return new("fog");
        if (parts.Length == 3 && parts[1]=="fog" && parts[2] is "40" or "60" or "80")
            return new("fog",int.Parse(parts[2],CultureInfo.InvariantCulture));
        if (parts.Length == 4 && parts[1]=="fog" && parts[2]=="w" && parts[3].Length<=12 && parts[3].All(char.IsAsciiLetterOrDigit))
            return new("fog",0,parts[3]);
        if (parts.Length == 3 && parts[1] == "take" && parts[2] is "1" or "2" or "3" or "4")
            return new("take", parts[2][0]-'1');
        if (parts.Length == 2 && parts[1] is "d" or "w" or "daily" or "weekly" or "bonus" or "rewards") return new(parts[1]);
        if (parts.Length == 4 && parts[1] == "s" && parts[2] is "1" or "2" or "3" or "4")
            return new("s", parts[2][0]-'1', parts[3]);
        return new("help");
    }
}

public sealed partial class Cn110PlayTasksR28(SqliteConnectionFactory factory, TimeProvider clock, TimeSpan offset)
{
    // Slot tables have one owner column and a fixed four-row ceiling per owner.
    public static string Table(bool weekly) => weekly ? "cn110_play_week_r28" : "cn110_play_day_r28";
    public static string Owner(bool weekly) => weekly ? "account_id" : "character_id";
    public const string DdlTemplate = """
        CREATE TABLE IF NOT EXISTS TABLE_NAME(
          OWNER_ID INTEGER NOT NULL REFERENCES OWNER_TABLE(OWNER_ID) ON DELETE CASCADE,
          slot INTEGER NOT NULL CHECK(slot BETWEEN 0 AND 3),
          period INTEGER NOT NULL,
          kind INTEGER NOT NULL CHECK(kind BETWEEN 0 AND 5),
          target INTEGER NOT NULL CHECK(target>0),
          progress INTEGER NOT NULL DEFAULT 0 CHECK(progress BETWEEN 0 AND target),
          swaps INTEGER NOT NULL DEFAULT 0 CHECK(swaps>=0),
          PRIMARY KEY(OWNER_ID,slot));
        """;
    public static void EnsureTables(SqliteConnection db)
    {
        using var cmd = db.CreateCommand();
        foreach (bool week in new[]{false,true})
        {
            cmd.CommandText = DdlTemplate.Replace("TABLE_NAME",Table(week)).Replace("OWNER_ID",Owner(week))
                .Replace("OWNER_TABLE",week ? "account" : "character");
            cmd.ExecuteNonQuery();
        }
        cmd.CommandText=RewardDdl+MistDdl+TourDdl+PathDdl+CompletionDdl+
            PlayRewardReplayDdlR75+PlaySwapReplayDdlR76+MistRewardReplayDdlR77+RadiantPathReplayDdlR78;
        cmd.ExecuteNonQuery();
        EnsureTourReceiptCharacterColumnR61(db);
    }

    private static readonly string[] Names = ["通关","击杀","拾取","道具传送","三分钟通关","交任务"];
    // Explicit local objectives until the publisher's mission and reward tables can be authenticated.
    private static readonly PlayGoalR28[] ReplacementOrder =
        [PlayGoalR28.Travel, PlayGoalR28.Quest, PlayGoalR28.Clear, PlayGoalR28.Kill, PlayGoalR28.Pickup, PlayGoalR28.TimedClear];
    private sealed record Slot(int Index,int Kind,int Target,int Progress,int Swaps);
    private (int Day,int Week) Periods()
    {
        var date = DateOnly.FromDateTime(clock.GetUtcNow().ToOffset(offset).AddHours(-6).Date);
        return (date.DayNumber,date.DayNumber - ((int)date.DayOfWeek + 3) % 7);
    }

    public (int Day, int Completed) CountDailyCompleted(long character)
    {
        var (day, _) = Periods();
        using var db = factory.Open();
        using var q = db.CreateCommand();
        q.Parameters.AddWithValue("$c", character);
        q.Parameters.AddWithValue("$d", day);
        q.CommandText = "SELECT COUNT(*) FROM cn110_play_day_r28 WHERE character_id=$c AND period=$d AND progress>=target";
        int count = Convert.ToInt32(q.ExecuteScalar(), CultureInfo.InvariantCulture);
        return (day, count);
    }

    private static SqliteCommand Board(SqliteConnection db, SqliteTransaction tx, long account, long character,
        bool weekly, int period)
    {
        var q = db.CreateCommand();
        try
        {
            q.Transaction=tx;
            string table=Table(weekly), owner=Owner(weekly);
            q.Parameters.AddWithValue("$id",weekly ? account : character);
            q.Parameters.AddWithValue("$p",period);
            q.Parameters.AddWithValue("$a",account);
            q.Parameters.AddWithValue("$c",character);
            string eligible = weekly ? "account_id=$a" : "account_id=$a AND character_id=$c";
            string questEligible = weekly ? "c.account_id=$a" : "c.account_id=$a AND c.character_id=$c";
            var targets=Enumerable.Range(0,6).Select(k=>Cn110ActivityReliefR1700.TaskGoal(weekly,k)).ToArray();
            q.CommandText=$"""
                INSERT INTO {table}({owner},slot,period,kind,target)
                SELECT $id,s,$p,k,CASE k WHEN 0 THEN {targets[0]} WHEN 1 THEN {targets[1]} WHEN 2 THEN {targets[2]} WHEN 3 THEN {targets[3]} WHEN 4 THEN {targets[4]} ELSE {targets[5]} END
                FROM (SELECT 0 AS s,0 AS k UNION ALL SELECT 1,1 UNION ALL SELECT 2,2 UNION ALL
                      SELECT 3,CASE
                          WHEN EXISTS(SELECT 1 FROM character WHERE {eligible} AND level>=115) THEN 4
                          WHEN EXISTS(SELECT 1 FROM character c JOIN character_quest q ON q.character_id=c.character_id WHERE {questEligible} AND q.remaining>0) THEN 5
                          ELSE 3 END)
                WHERE NOT EXISTS(SELECT 1 FROM {table} WHERE {owner}=$id AND slot=0 AND period >= $p)
                ON CONFLICT({owner},slot) DO UPDATE SET period=excluded.period,kind=excluded.kind,target=excluded.target,progress=0,swaps=0;
                """;
            q.ExecuteNonQuery();
            // Reconcile an already-created current board when the relief profile
            // changes. Keep earned progress, but clamp it to the lowered target.
            q.CommandText=$"UPDATE {table} SET target=CASE kind WHEN 0 THEN {targets[0]} WHEN 1 THEN {targets[1]} WHEN 2 THEN {targets[2]} WHEN 3 THEN {targets[3]} WHEN 4 THEN {targets[4]} ELSE {targets[5]} END WHERE {owner}=$id AND period=$p";
            q.ExecuteNonQuery();
            q.CommandText=$"UPDATE {table} SET progress=target WHERE {owner}=$id AND period=$p AND progress>target";
            q.ExecuteNonQuery();
            return q;
        }
        catch { q.Dispose(); throw; }
    }

    private static bool Eligible(SqliteConnection db, SqliteTransaction tx, long account, long character,
        bool weekly, PlayGoalR28 goal)
    {
        if (goal is not (PlayGoalR28.TimedClear or PlayGoalR28.Quest)) return true;
        using var q=db.CreateCommand();
        q.Transaction=tx;
        q.Parameters.AddWithValue("$a",account);
        q.Parameters.AddWithValue("$c",character);
        string owner=weekly ? "c.account_id=$a" : "c.account_id=$a AND c.character_id=$c";
        q.CommandText=goal==PlayGoalR28.TimedClear
            ? $"SELECT EXISTS(SELECT 1 FROM character c WHERE {owner} AND c.level>=115)"
            : $"SELECT EXISTS(SELECT 1 FROM character c JOIN character_quest q ON q.character_id=c.character_id WHERE {owner} AND q.remaining>0)";
        return Convert.ToInt64(q.ExecuteScalar(),CultureInfo.InvariantCulture)!=0;
    }

    private static int Replacement(SqliteConnection db, SqliteTransaction tx, long account, long character,
        bool weekly, IEnumerable<Slot> occupied)
    {
        var used=occupied.Select(x=>x.Kind).ToHashSet();
        foreach (var goal in ReplacementOrder)
            if (!used.Contains((int)goal) && Eligible(db,tx,account,character,weekly,goal)) return (int)goal;
        return -1;
    }

    // Caller owns a previously validated game operation and its replay-protected transaction.
    public void Record(SqliteConnection db,SqliteTransaction tx,long account,long character,PlayGoalR28 goal,bool fast=false)
    {
        var (day,week)=Periods();
        foreach (var (weekly,period) in new[]{(false,day),(true,week)})
        {
            using var q=Board(db,tx,account,character,weekly,period);
            q.Parameters.AddWithValue("$kind",(int)goal);
            q.Parameters.AddWithValue("$fast",fast && goal==PlayGoalR28.Clear ? 1 : 0);
            q.CommandText=$"UPDATE {Table(weekly)} SET progress=progress+1 WHERE {Owner(weekly)}=$id AND period=$p AND progress<target AND (kind=$kind OR ($fast=1 AND kind=4))";
            q.ExecuteNonQuery();
        }
    }

    public static PlayGoalR28? OrdinaryReceipt(string key)
    {
        // Only store-generated ordinary:<run GUID>:kill|pickup:<entity> grants.
        if (!key.StartsWith("ordinary:",StringComparison.Ordinal) || key.Length <= 47 || key[41]!=':' ||
            !Guid.TryParseExact(key.AsSpan(9,32),"N",out _)) return null;
        var op=key.AsSpan(42);
        if (op.StartsWith("kill:") && uint.TryParse(op[5..],NumberStyles.None,CultureInfo.InvariantCulture,out _)) return PlayGoalR28.Kill;
        if (op.StartsWith("pickup:") && uint.TryParse(op[7..],NumberStyles.None,CultureInfo.InvariantCulture,out _)) return PlayGoalR28.Pickup;
        return null;
    }

    public (string Text, bool GoldChanged) Execute(long account,long character,PlayTaskCommandR28 cmd)
    {
        bool isTour=cmd.Verb is "tour" or "draw" or "redeem" or "pool" or "shop" or "tourhelp";
        bool isPath=cmd.Verb=="path" || cmd.Verb.StartsWith("path-",StringComparison.Ordinal);
        if (!isPath && !isTour && cmd.Verb is not ("fog" or "d" or "w" or "s" or "take" or "daily" or "weekly" or "bonus" or "rewards"))
            return ("#play d 看每日，#play w 看每周。#play rewards 查看领奖。#play s 序号 换单码 更换每日任务。",false);
        using var db=factory.Open();
        using var tx=db.BeginTransaction(deferred:false);
        using var auth=db.CreateCommand();
        auth.Transaction=tx;
        auth.CommandText="SELECT level FROM character WHERE account_id=$a AND character_id=$c";
        auth.Parameters.AddWithValue("$a",account); auth.Parameters.AddWithValue("$c",character);
        if (auth.ExecuteScalar() is not long level) return ("当前角色已切换。",false);
        if(isPath) return RunPath(db,tx,account,character,cmd);
        if(isTour) return RunTour(db,tx,account,character,cmd);
        var (day,week)=Periods();
        if (cmd.Verb=="fog") return (MistCommand(db,tx,account,character,level,week,cmd),false);
        if (cmd.Verb is "take" or "daily" or "weekly" or "bonus" or "rewards")
            return Claim(db,tx,account,character,cmd,day,week);
        auth.Parameters.AddWithValue("$d",day);
        auth.CommandText=RefreshDay;
        auth.ExecuteNonQuery();
        bool weekly=cmd.Verb=="w";
        int period=weekly ? week : day;
        string table=Table(weekly),owner=Owner(weekly);
        using var q=Board(db,tx,account,character,weekly,period);
        q.CommandText=$"SELECT slot,kind,target,progress,swaps FROM {table} WHERE {owner}=$id AND period=$p ORDER BY slot";
        var slots=new List<Slot>();
        using (var rd=q.ExecuteReader()) while (rd.Read())
            slots.Add(new(rd.GetInt32(0),rd.GetInt32(1),rd.GetInt32(2),rd.GetInt32(3),rd.GetInt32(4)));
        if (slots.Count!=4) return ("任务周期无效，请检查服务器时间。",false);
        for (int ineligible=0;ineligible<slots.Count;ineligible++)
        {
            var previous=slots[ineligible];
            if (previous.Progress>=previous.Target || Eligible(db,tx,account,character,weekly,(PlayGoalR28)previous.Kind)) continue;
            int replacement=Replacement(db,tx,account,character,weekly,slots.Where((_,i)=>i!=ineligible));
            if (replacement<0) continue;
            var fix=previous with {Kind=replacement, Target=Cn110ActivityReliefR1700.TaskGoal(weekly,replacement), Progress=0};
            using var repair=db.CreateCommand();
            repair.Transaction=tx;
            repair.Parameters.AddWithValue("$id",weekly ? account : character);
            repair.Parameters.AddWithValue("$fixedKind",fix.Kind);
            repair.Parameters.AddWithValue("$fixedTarget",fix.Target);
            repair.Parameters.AddWithValue("$fixedSlot",fix.Index);
            repair.Parameters.AddWithValue("$period",period);
            repair.CommandText=$"UPDATE {table} SET kind=$fixedKind,target=$fixedTarget,progress=0 WHERE {owner}=$id AND slot=$fixedSlot AND period=$period";
            if (repair.ExecuteNonQuery()==1) slots[ineligible]=fix;
        }
        int swaps=slots.Sum(x=>x.Swaps);
        string ticket=$"{day}-{swaps}";
        int NextKindFor(Slot candidate) => Enumerable.Range(1,Names.Length-1).Select(i=>(candidate.Kind+i)%Names.Length)
            .FirstOrDefault(k=>Eligible(db,tx,account,character,weekly,(PlayGoalR28)k) && slots.All(x=>x.Kind!=k),-1);
        if (cmd.Verb!="s")
        {
            string swapHint = "";
            if (!weekly)
            {
                bool hasSwappable = slots.Any(x=>x.Progress<x.Target && NextKindFor(x)>=0);
                swapHint = hasSwappable
                    ? $"。换单码 {ticket}（下次{(Cn110ActivityReliefR1700.FreeDailySwap(swaps) ? "免费" : "1000金币")}）。"
                    : $"。换单码 {ticket}（当前无可用替换任务）。";
            }
            tx.Commit();
            return ((weekly ? "每周 " : "每日 ") + string.Join(" / ",slots.Select(x=>$"{x.Index+1}{Names[x.Kind]}{x.Progress}/{x.Target}"))
                +(weekly ? "。" : swapHint)+"输入 #play rewards 查看领奖。",false);
        }
        if (cmd.Ticket!=ticket || cmd.Slot is <0 or >3) return ("换单码已变，请重新查看 #play d。",false);
        var slot=slots[cmd.Slot];
        if (slot.Progress>=slot.Target) return ("该任务已完成。",false);
        int next=NextKindFor(slot);
        if (next<0) return ("没有可替换的任务。",false);
        bool freeSwap=Cn110ActivityReliefR1700.FreeDailySwap(swaps);
        if (!freeSwap)
        {
            q.CommandText="UPDATE character_wallet SET gold=gold-1000 WHERE character_id=$c AND gold>=1000";
            if (q.ExecuteNonQuery()!=1) return ("需要角色金币1000。",false);
        }
        q.Parameters.AddWithValue("$k",next); q.Parameters.AddWithValue("$t",Cn110ActivityReliefR1700.TaskGoal(false,next)); q.Parameters.AddWithValue("$s",slot.Index);
        q.CommandText=$"UPDATE {table} SET kind=$k,target=$t,progress=0,swaps=swaps+1 WHERE {owner}=$id AND slot=$s AND period=$p";
        if(q.ExecuteNonQuery()!=1) return ("任务已经变化。",false);
        tx.Commit();
        return ($"已换为{Names[next]}。本次{(freeSwap ? "免费" : "扣除1000金币")}。",!freeSwap);
    }
}
