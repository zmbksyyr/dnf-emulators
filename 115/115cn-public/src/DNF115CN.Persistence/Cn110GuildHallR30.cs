#nullable enable
using System;
using System.Globalization;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class Cn110GuildR28
{
    public const string HallDdl = """
        CREATE TABLE IF NOT EXISTS cn110_guild_hall_r30(
            guild_id INTEGER PRIMARY KEY REFERENCES cn110_guild_r28(guild_id) ON DELETE CASCADE,
            exp INTEGER NOT NULL DEFAULT 0 CHECK(exp BETWEEN 0 AND 2147483647),
            funds INTEGER NOT NULL DEFAULT 0 CHECK(funds BETWEEN 0 AND 2147483647),
            crystal INTEGER NOT NULL DEFAULT 0 CHECK(crystal BETWEEN 0 AND 2147483647));
        CREATE TABLE IF NOT EXISTS cn110_guild_npc_r30(
            guild_id INTEGER NOT NULL REFERENCES cn110_guild_r28(guild_id) ON DELETE CASCADE,
            npc TEXT NOT NULL CHECK(npc IN ('stone','coach','alch','mage','engineer')),
            level INTEGER NOT NULL DEFAULT 1 CHECK(level>=1), finish INTEGER NOT NULL DEFAULT 0 CHECK(finish>=0),
            contract INTEGER NOT NULL DEFAULT 0 CHECK(contract>=0), PRIMARY KEY(guild_id,npc));
        """;

    public Func<string,string?> HallSetting { get; set; }=Environment.GetEnvironmentVariable;

    string Hall(SqliteCommand q,long guild,long character,bool leader,string input,long now)
    {
        var p=input.Split(' ',StringSplitOptions.RemoveEmptyEntries);
        if(guild==0) return "需要公会成员身份。";
        if(p.Length==0 || p[0] is not ("stone" or "coach" or "alch" or "mage" or "engineer"))
            return "大厅设施：stone 守护石，coach 教官，alch 炼金术师，mage 魔法师，engineer 工程师。";
        q.Parameters.AddWithValue("$npc",p[0]);q.Parameters.AddWithValue("$now",now);
        int Write(string sql){q.CommandText=sql;return q.ExecuteNonQuery();}
        long N(string sql){q.CommandText=sql;return Convert.ToInt64(q.ExecuteScalar(),CultureInfo.InvariantCulture);}
        string Text(string sql){q.CommandText=sql;return Convert.ToString(q.ExecuteScalar(),CultureInfo.InvariantCulture)??"";}
        Write("INSERT OR IGNORE INTO cn110_guild_hall_r30(guild_id) VALUES($g)");
        Write("INSERT OR IGNORE INTO cn110_guild_npc_r30(guild_id,npc) VALUES($g,$npc)");
        Write("UPDATE cn110_guild_npc_r30 SET level=level+1,finish=0 WHERE guild_id=$g AND finish>0 AND finish<=$now");
        long rank=N("SELECT coalesce((SELECT level FROM cn110_guild_npc_r30 WHERE guild_id=$g AND npc='stone'),1)");
        long level=N("SELECT level FROM cn110_guild_npc_r30 WHERE guild_id=$g AND npc=$npc");
        long finish=N("SELECT finish FROM cn110_guild_npc_r30 WHERE guild_id=$g AND npc=$npc");
        long contract=N("SELECT contract FROM cn110_guild_npc_r30 WHERE guild_id=$g AND npc=$npc");
        if(p.Length==1)
            return $"公会阶级{rank}，{p[0]}等级{level}，升级剩余{Math.Max(0,finish-now)}秒，契约到期标记{contract}。"+
                Text("SELECT '经验'||exp||' 资金'||funds||' 结晶'||crystal FROM cn110_guild_hall_r30 WHERE guild_id=$g");
        if(!leader) return "仅会长可升级或续约。";
        bool upgrade=p.Length==3 && p[1]=="up";
        bool renew=p.Length==4 && p[1]=="days" && p[0]!="stone";
        if(!upgrade && !renew) return "用法：设施 up 当前等级；设施 days 天数 到期标记。";
        if (TryReplayHallR91(q.Connection!,q.Transaction!,guild,character,input,out string replay)) return replay;
        if(upgrade && (!long.TryParse(p[2],NumberStyles.None,CultureInfo.InvariantCulture,out long expectedLevel) || expectedLevel!=level ||
            finish!=0 || (p[0]!="stone" && level>=rank))) return "等级已变、仍在升级或受到公会阶级限制。";
        int days=1;
        if(renew && (rank<2 || !int.TryParse(p[2],NumberStyles.None,CultureInfo.InvariantCulture,out days) || days is <1 or >90 ||
            !long.TryParse(p[3],NumberStyles.None,CultureInfo.InvariantCulture,out long expectedEnd) || expectedEnd!=contract ||
            Math.Max(now,contract)+days*86400L>now+90L*86400)) return "需中级公会、正确到期标记且累计剩余不超过90天。";
        string key=upgrade ? $"DNF115CN_HALL_{p[0].ToUpperInvariant()}_UP_{level+1}" : $"DNF115CN_HALL_{p[0].ToUpperInvariant()}_DAY";
        var spec=(HallSetting(key)??"").Split(',');
        var cost=new int[spec.Length];
        if(spec.Length!=(upgrade?4:3) || spec.Where((s,i)=>!int.TryParse(s,NumberStyles.None,CultureInfo.InvariantCulture,out cost[i])).Any() ||
            (upgrade && cost[3] is <1 or >31536000)) return "本服未配置本次价格或升级工期。";
        q.Parameters.AddWithValue("$exp",(long)cost[0]*days);q.Parameters.AddWithValue("$fund",(long)cost[1]*days);q.Parameters.AddWithValue("$cry",(long)cost[2]*days);
        if(Write("UPDATE cn110_guild_hall_r30 SET exp=exp-$exp,funds=funds-$fund,crystal=crystal-$cry WHERE guild_id=$g AND exp>=$exp AND funds>=$fund AND crystal>=$cry")!=1)
            return "公会资源不足。";
        q.Parameters.AddWithValue("$end",upgrade ? now+cost[3] : Math.Max(now,contract)+days*86400L);
        Write(upgrade ? "UPDATE cn110_guild_npc_r30 SET finish=$end WHERE guild_id=$g AND npc=$npc" :
            "UPDATE cn110_guild_npc_r30 SET contract=$end WHERE guild_id=$g AND npc=$npc");
        string response=upgrade ? "已开始升级。" : "契约已延长。";
        SaveHallReceiptR91(q.Connection!,q.Transaction!,guild,character,input,p[0],upgrade,
            (long)cost[0]*days,(long)cost[1]*days,(long)cost[2]*days,
            Convert.ToInt64(q.Parameters["$end"].Value,CultureInfo.InvariantCulture),response,now);
        return response;
    }
}
