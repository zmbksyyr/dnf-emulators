#nullable enable
using System;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class Cn110PlayTasksR28
{
    // DNF115CN_PLAY_{TASK,DAILY,WEEKLY,BONUS} is item ID x count. Item 1 is native mail gold.
    public Func<string,string?> RewardSetting { get; set; } = kind =>
        Environment.GetEnvironmentVariable("DNF115CN_PLAY_" + kind);
    public Func<uint,uint>? MaterialStackLimit { get; set; }

    public const string RewardDdl = """
        CREATE TABLE IF NOT EXISTS cn110_play_claim_r29(
            character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,
            day INTEGER NOT NULL, rest INTEGER NOT NULL CHECK(rest BETWEEN 0 AND 3),
            mask INTEGER NOT NULL CHECK(mask BETWEEN 0 AND 63), paid_week INTEGER NOT NULL DEFAULT -1);
        CREATE TABLE IF NOT EXISTS cn110_play_quota_r29(
            account_id INTEGER PRIMARY KEY REFERENCES account(account_id) ON DELETE CASCADE,
            week INTEGER NOT NULL, used INTEGER NOT NULL CHECK(used BETWEEN 0 AND 20));
        """;
    private const string RefreshDay = """
        INSERT INTO cn110_play_claim_r29(character_id,day,rest,mask) VALUES($c,$d,0,0)
        ON CONFLICT(character_id) DO UPDATE SET
            rest=min(3,rest+$d-day-CASE WHEN (mask&16)<>0 THEN 1 ELSE 0 END),day=$d,mask=0
        WHERE day<$d
        """;
    private const string RefreshWeek = """
        INSERT INTO cn110_play_quota_r29(account_id,week,used) VALUES($a,$w,0)
        ON CONFLICT(account_id) DO UPDATE SET week=$w,used=0 WHERE week<$w
        """;

    private MailAttachment? Reward(string kind, uint multiplier) => RewardFrom(RewardSetting(kind),multiplier);

    private MailAttachment? RewardFrom(string? setting, uint multiplier)
    {
        var parts = setting?.Split('x');
        if (parts is not [var id, var n] ||
            !uint.TryParse(id,NumberStyles.None,CultureInfo.InvariantCulture,out uint item) || item is 0 or uint.MaxValue ||
            !uint.TryParse(n,NumberStyles.None,CultureInfo.InvariantCulture,out uint count) ||
            count == 0 || count > int.MaxValue / multiplier) return null;
        count *= multiplier;
        if (item == 1) return MailAttachment.Gold(count);
        if ((MaterialStackLimit?.Invoke(item) ?? 0) < count) return null;
        byte[] state = new byte[212];
        BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(2),item);
        BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(6),count);
        return new(item,count,state,[],[]);
    }

    private (string Text,bool GoldChanged) Claim(SqliteConnection db,SqliteTransaction tx,
        long account,long character,PlayTaskCommandR28 cmd,int day,int week)
    {
        // A reconnect can repeat a claim whose mail and claim flag already committed.
        // Return the original success response instead of reporting a false failure.
        if (TryReplayRewardR75(db,tx,account,character,cmd,day,week,out var replayed))
            return replayed;
        // The caller has already checked account/character ownership under this IMMEDIATE transaction.
        using var daily = Board(db,tx,account,character,false,day);
        using var weekly = Board(db,tx,account,character,true,week);
        using var q = db.CreateCommand();
        q.Transaction=tx;
        q.Parameters.AddWithValue("$a",account);
        q.Parameters.AddWithValue("$c",character);
        q.Parameters.AddWithValue("$d",day);
        q.Parameters.AddWithValue("$w",week);
        int Number(string sql) { q.CommandText=sql; return Convert.ToInt32(q.ExecuteScalar(),CultureInfo.InvariantCulture); }
        int Write(string sql) { q.CommandText=sql; return q.ExecuteNonQuery(); }

        Write(RefreshDay); Write(RefreshWeek);
        q.CommandText="""
            SELECT c.rest,c.mask,c.paid_week,a.used FROM cn110_play_claim_r29 c,cn110_play_quota_r29 a
            WHERE c.character_id=$c AND c.day=$d AND a.account_id=$a AND a.week=$w
            """;
        int rest,mask,paidWeek,used;
        using (var r=q.ExecuteReader())
        {
            if (!r.Read()) return ("奖励周期无效，请检查服务器时间。",false);
            (rest,mask,paidWeek,used)=(r.GetInt32(0),r.GetInt32(1),r.GetInt32(2),r.GetInt32(3));
        }
        int dailyMask=Number("SELECT coalesce(sum(1<<slot),0) FROM cn110_play_day_r28 WHERE character_id=$c AND period=$d AND progress=target");
        int points=System.Numerics.BitOperations.PopCount((uint)dailyMask);
        int weekPoints=Number("SELECT count(*) FROM cn110_play_week_r28 WHERE account_id=$a AND period=$w AND progress=target");
        if (cmd.Verb=="rewards")
        {
            tx.Commit();
            return ($"每日点数{points}/4，周点数{weekPoints}/4，休憩{rest}/3，周名额{used}/20。单项 take 1~4，日 daily，周 weekly，限定 bonus。",false);
        }
        int flag=0;
        string kind;
        switch (cmd.Verb)
        {
            case "take" when cmd.Slot is >=0 and <4:
                flag=1<<cmd.Slot; kind="TASK";
                if ((dailyMask&flag)==0) return ("该每日任务尚未完成。",false);
                break;
            case "daily": case "bonus":
                bool special=cmd.Verb=="bonus";
                if (special && DateOnly.FromDayNumber(day).DayOfWeek is not (DayOfWeek.Monday or DayOfWeek.Wednesday or DayOfWeek.Friday))
                    return ("限定奖励在周一、三、五的业务日开放。",false);
                if (points<4) return ("需要完成本角色今日四项任务。",false);
                flag=special ? 32 : 16; kind=special ? "BONUS" : "DAILY";
                break;
            case "weekly":
                if (paidWeek>=week) return ("本角色已领取本周礼包。",false);
                if (weekPoints<4) return ("需要完成本账号本周四项任务。",false);
                if (used>=20) return ("本账号本周的20个角色名额已满。",false);
                kind="WEEKLY";
                break;
            default: return ("无此领奖操作。",false);
        }
        if ((mask&flag)!=0) return ("本角色今日已领取该奖励。",false);
        bool doubleReward=kind=="DAILY" && rest==3;
        var item=Reward(kind,doubleReward ? 2u : 1u);
        if (item==null) return ("本服尚未配置有效奖品，本次保留领取资格。",false);
        long now=clock.GetUtcNow().ToUnixTimeSeconds();
        Guid mailReq = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"play-reward:{account}:{character}:{day}:{week}:{kind}:{flag}")).AsSpan(0, 16));
        try
        {
            if (!SqliteInventoryStore.QueueMail(db,tx,account,character,mailReq,"畅玩任务",[item],now,now+30L*86400))
                return ("奖励未能寄出，请重试。",false);
        }
        catch (InvalidDataException ex) when (ex.Message=="Mailbox is full")
        { return ("邮箱已满，本次未扣休憩点和领取名额。",false); }
        if (kind=="WEEKLY")
        {
            if (Write("UPDATE cn110_play_quota_r29 SET used=used+1 WHERE account_id=$a AND week=$w AND used<20")!=1 ||
                Write("UPDATE cn110_play_claim_r29 SET paid_week=$w WHERE character_id=$c AND paid_week<$w")!=1)
                return ("领取状态已变化，请重新查看。",false);
        }
        else
        {
            q.Parameters.AddWithValue("$flag",flag);
            q.Parameters.AddWithValue("$cost",doubleReward ? 3 : 0);
            if (Write("UPDATE cn110_play_claim_r29 SET mask=mask|$flag,rest=rest-$cost WHERE character_id=$c AND day=$d AND (mask&$flag)=0 AND rest>=$cost")!=1)
                return ("领取状态已变化，请重新查看。",false);
        }
        string response = doubleReward ? "已消耗3点休憩，双倍每日礼包已寄出。" : "畅玩奖励已寄出。";
        SaveRewardReceiptR75(db,tx,account,character,cmd,day,week,response,now);
        tx.Commit();
        return (response,false);
    }
}
