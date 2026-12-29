#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

// All numbers come from an explicitly enabled server rule set. No client-supplied amounts.
public sealed record MistSourceR30(string Key,string Group,int Experience);
public sealed record MistBandR30(int From,int Divisor);
public sealed record MistRewardR30(int Stage,string Attachment,bool Permanent,long? StartUtc,long? EndUtc);
public sealed record MistActivityBonusR56(int Activity,string Source,int Multiplier);
public sealed record MistOathRulesR30(int[] StageStarts,MistBandR30[] WeeklyBands,
    MistSourceR30[] Sources,MistRewardR30[] Rewards,MistActivityBonusR56[]? ActivityBonuses=null)
{
    public static MistOathRulesR30 Parse(string json)
    {
        var rules=JsonSerializer.Deserialize<MistOathRulesR30>(json,new JsonSerializerOptions
            { UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow });
        if (rules?.StageStarts is not {Length: >=1 and <=255} stages || stages[0]!=0 ||
            stages.Any(i=>i<0 || i>1_000_000_000) || !stages.SequenceEqual(stages.Distinct().Order()) ||
            rules.WeeklyBands is not {Length: >=1 and <=16} bands ||
            bands.Any(b=>b==null || b.From<0 || b.From>1_000_000_000 || b.Divisor is <1 or >100 || 100%b.Divisor!=0) ||
            bands[0].From!=0 || !bands.Select(b=>b.From).SequenceEqual(bands.Select(b=>b.From).Distinct().Order()) ||
            !bands.Select(b=>b.Divisor).SequenceEqual(bands.Select(b=>b.Divisor).Order()) ||
            rules.Sources is not {Length: >=1 and <=2048} sources ||
            sources.Any(s=>s==null || string.IsNullOrEmpty(s.Key) || s.Key.Length>80 ||
                !(s.Key.StartsWith("dungeon:",StringComparison.Ordinal) || s.Key.StartsWith("modern-raid:",StringComparison.Ordinal) ||
                    s.Key.StartsWith("legion:",StringComparison.Ordinal) || s.Key.StartsWith("subjugation:",StringComparison.Ordinal)) ||
                string.IsNullOrEmpty(s.Group) || s.Group.Length>12 || s.Group.Any(c=>!char.IsAsciiLetterOrDigit(c)) ||
                s.Experience is <1 or >1_000_000) || sources.Select(s=>s.Key).Distinct().Count()!=sources.Length ||
            sources.Select(s=>s.Group).Distinct().Count()>16 ||
            rules.ActivityBonuses is {Length: >256} ||
            (rules.ActivityBonuses??[]).Any(b=>b==null || b.Activity is <1 or >65535 ||
                b.Multiplier is <2 or >10 || string.IsNullOrEmpty(b.Source) ||
                !sources.Any(s=>s.Key==b.Source) ||
                sources.Single(s=>s.Key==b.Source).Experience>1_000_000/b.Multiplier) ||
            (rules.ActivityBonuses??[]).Select(b=>b.Source).Distinct(StringComparer.Ordinal).Count()!=(rules.ActivityBonuses??[]).Length ||
            rules.Rewards is not {Length: <=3} prizes || prizes.Any(p=>p==null ||
                p.Stage is not (40 or 60 or 80) || p.Stage>stages.Length || string.IsNullOrWhiteSpace(p.Attachment) ||
                (p.Permanent ? p.StartUtc!=null || p.EndUtc!=null :
                    p.StartUtc is null or <0 || p.EndUtc==null || p.StartUtc>=p.EndUtc)) ||
            prizes.Select(p=>p.Stage).Distinct().Count()!=prizes.Length)
            throw new InvalidDataException("Invalid R30 mist oath rules");
        return rules;
    }

    public int Stage(long hundredths)
    {
        int i=Array.BinarySearch(StageStarts,(int)Math.Min(int.MaxValue,hundredths/100));
        return i<0 ? ~i : i+1;
    }

    // Both inputs are integer raw XP or exact hundredths of credited XP.
    // Split at weekly *credited* thresholds before applying the next rate.
    public long Gain(long weekHundredths,int raw)
    {
        long remaining=(long)raw*100, result=0;
        for(int i=0;i<WeeklyBands.Length && remaining>0;i++)
        {
            var band=WeeklyBands[i];
            long boundary=i+1<WeeklyBands.Length ? (long)WeeklyBands[i+1].From*100 : long.MaxValue;
            long prior=weekHundredths+result;
            if (prior>=boundary) continue;
            long used=boundary==long.MaxValue ? remaining : Math.Min(remaining,(boundary-prior)*band.Divisor);
            result+=used/band.Divisor;
            remaining-=used;
        }
        return result;
    }
}

public sealed partial class Cn110PlayTasksR28
{
    private MistOathRulesR30? mistOathRules;
    private Dictionary<string,MistSourceR30> mistSources=new(StringComparer.Ordinal);
    private Dictionary<string,MistActivityBonusR56> mistActivityBonuses=new(StringComparer.Ordinal);
    public Func<int,bool>? MistActivityEnabled { get; set; }
    public void ConfigureMistOath(string json)
    {
        var rules=MistOathRulesR30.Parse(json);
        mistSources=rules.Sources.ToDictionary(s=>s.Key,StringComparer.Ordinal);
        mistActivityBonuses=(rules.ActivityBonuses??[]).ToDictionary(b=>b.Source,StringComparer.Ordinal);
        mistOathRules=rules;
    }

    public int? PublicMistStage(long account)
    {
        if (mistOathRules is not {} rules) return null;
        using var db=factory.Open(); using var q=db.CreateCommand();
        q.CommandText="SELECT total FROM cn110_mist_r30 WHERE account_id=$a";
        q.Parameters.AddWithValue("$a",account);
        return rules.Stage((long?)q.ExecuteScalar() ?? 0L);
    }

    public const string MistDdl = """
        CREATE TABLE IF NOT EXISTS cn110_mist_r30(
          account_id INTEGER PRIMARY KEY REFERENCES account(account_id) ON DELETE CASCADE,
          total INTEGER NOT NULL DEFAULT 0 CHECK(total>=0), week INTEGER NOT NULL,
          claims INTEGER NOT NULL DEFAULT 0 CHECK(claims BETWEEN 0 AND 7));
        CREATE TABLE IF NOT EXISTS cn110_mist_group_r30(
          account_id INTEGER NOT NULL REFERENCES cn110_mist_r30(account_id) ON DELETE CASCADE,
          source_group TEXT NOT NULL, week INTEGER NOT NULL, amount INTEGER NOT NULL CHECK(amount>=0),
          PRIMARY KEY(account_id,source_group));
        """;
    private const string TouchMist = """
        INSERT INTO cn110_mist_r30(account_id,week) VALUES($a,$w)
        ON CONFLICT(account_id) DO UPDATE SET week=excluded.week WHERE week<excluded.week;
        """;
    private const string WeeklyAmount = """
        SELECT coalesce((SELECT amount FROM cn110_mist_group_r30
                         WHERE account_id=$a AND week=$w AND source_group=$g),0);
        """;
    private const string SaveCredit = """
        INSERT INTO cn110_mist_group_r30(account_id,source_group,week,amount) VALUES($a,$g,$w,$new)
        ON CONFLICT(account_id,source_group) DO UPDATE SET week=excluded.week,amount=excluded.amount;
        UPDATE cn110_mist_r30 SET total=min(900000000000000,total+$gain) WHERE account_id=$a AND week=$w;
        """;

    public void RecordMist(SqliteConnection db,SqliteTransaction tx,long account,long character,string source)
    {
        if (mistOathRules==null || !mistSources.TryGetValue(source,out var rule)) return;
        using var q=db.CreateCommand();
        q.Transaction=tx;
        q.Parameters.AddWithValue("$a",account);
        q.Parameters.AddWithValue("$c",character);
        q.Parameters.AddWithValue("$g",rule.Group);
        q.Parameters.AddWithValue("$w",Periods().Week);
        q.CommandText="SELECT EXISTS(SELECT 1 FROM character WHERE account_id=$a AND character_id=$c AND level>=115)";
        if ((long)q.ExecuteScalar()! !=1) return;
        q.CommandText=TouchMist; q.ExecuteNonQuery();
        q.CommandText="SELECT week=$w FROM cn110_mist_r30 WHERE account_id=$a";
        if ((long)q.ExecuteScalar()! !=1) return;
        q.CommandText=WeeklyAmount;
        long prior=(long)q.ExecuteScalar()!;
        int raw=rule.Experience;
        if (mistActivityBonuses.TryGetValue(rule.Key,out var bonus) && MistActivityEnabled?.Invoke(bonus.Activity)==true)
            raw=checked(raw*bonus.Multiplier);
        long gain=mistOathRules.Gain(prior,raw);
        q.Parameters.AddWithValue("$new",Math.Min(900000000000000L,prior+gain));
        q.Parameters.AddWithValue("$gain",gain);
        q.CommandText=SaveCredit; q.ExecuteNonQuery();
    }

    private string MistCommand(SqliteConnection db,SqliteTransaction tx,long account,long character,long level,int week,PlayTaskCommandR28 cmd)
    {
        if (level<115) return "迷雾誓约需115级角色。";
        if (mistOathRules is not {} rules) return "本服尚未启用迷雾誓约规则。";
        if (cmd.Slot is 40 or 60 or 80 &&
            TryReplayMistRewardR77(db,tx,account,character,week,cmd.Slot,out string replayed))
            return replayed;
        using var q=db.CreateCommand(); q.Transaction=tx;
        q.Parameters.AddWithValue("$a",account);q.Parameters.AddWithValue("$w",week);
        q.CommandText=TouchMist;q.ExecuteNonQuery();
        q.CommandText="SELECT total,claims FROM cn110_mist_r30 WHERE account_id=$a AND week=$w";
        long total;int claims;
        using(var rd=q.ExecuteReader())
        {
            if(!rd.Read()) return "迷雾誓约周期无效，请核对服务器时间。";
            total=rd.GetInt64(0);claims=rd.GetInt32(1);
        }
        int stage=rules.Stage(total);
        static string Xp(long n)=>(n/100m).ToString("0.##",CultureInfo.InvariantCulture);
        if (cmd.Slot==0)
        {
            if (cmd.Ticket.Length!=0)
            {
                if (!rules.Sources.Any(s=>s.Group==cmd.Ticket)) return "没有这个迷雾誓约来源组。";
                q.Parameters.AddWithValue("$g",cmd.Ticket);q.CommandText=WeeklyAmount;
                long current=(long)q.ExecuteScalar()!;
                tx.Commit();return $"迷雾誓约 {cmd.Ticket} 本周已入账 {Xp(current)} 经验。";
            }
            string eligible=string.Join("/",rules.Rewards.Where(r=>stage>=r.Stage && (claims&Bit(r.Stage))==0 && Open(r)).Select(r=>r.Stage));
            q.CommandText="SELECT coalesce(sum(amount),0) FROM cn110_mist_group_r30 WHERE account_id=$a AND week=$w";
            long weekly=(long)q.ExecuteScalar()!;
            tx.Commit();return $"迷雾誓约 {stage} 阶，账号累计 {Xp(total)}，本周 {Xp(weekly)}。可领取 {(eligible.Length==0?"无":eligible)}。";
        }
        var reward=rules.Rewards.SingleOrDefault(p=>p.Stage==cmd.Slot);
        if (reward==null || !Open(reward)) return "此阶段奖励未开放。";
        if (stage<reward.Stage) return "尚未达到领取阶段。";
        int bit=Bit(reward.Stage);
        if ((claims&bit)!=0) return "本账号已领取该阶段奖励。";
        var item=RewardFrom(reward.Attachment,1);
        if (item==null) return "本服奖品配置无效，领取资格保留。";
        long now=clock.GetUtcNow().ToUnixTimeSeconds();
        Guid mailReq = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"mist-oath:{account}:{character}:{reward.Stage}")).AsSpan(0, 16));
        try
        {
            if (!SqliteInventoryStore.QueueMail(db,tx,account,character,mailReq,"迷雾誓约",[item],now,now+30L*86400))
                return "寄送失败，领取资格保留。";
        }
        catch(InvalidDataException ex) when (ex.Message=="Mailbox is full") { return "邮箱已满，领取资格保留。"; }
        q.Parameters.AddWithValue("$bit",bit);
        q.CommandText="UPDATE cn110_mist_r30 SET claims=claims|$bit WHERE account_id=$a AND (claims&$bit)=0";
        if (q.ExecuteNonQuery()!=1) return "领取状态已变化。";
        string response=$"已向当前角色寄出 {reward.Stage} 阶奖励。";
        SaveMistRewardReceiptR77(db,tx,account,character,week,reward.Stage,response,now);
        tx.Commit();return response;

        bool Open(MistRewardR30 p)
        {
            long now=clock.GetUtcNow().ToUnixTimeSeconds();
            return p.Permanent || (p.StartUtc<=now && now<p.EndUtc);
        }
        static int Bit(int s)=>s switch { 40=>1,60=>2,80=>4,_=>0 };
    }
}
