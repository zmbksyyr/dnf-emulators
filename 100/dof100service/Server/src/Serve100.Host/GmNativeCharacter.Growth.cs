using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace Serve100.Host;

internal static partial class GmNativeCharacter
{
    // 隔离服逐级设置后回读 subjob。当前角色等级最多允许 11 级，职业表声明上限 12。
    private static readonly int[] ExpertStarts=[0,20,133,246,359,472,585,698,811,939,1067];
    private static readonly string[] Experts=["","附魔师","炼金术师","分解师","控偶师"];
    private static int ExpertLimit(int level)=>level<20?0:Math.Min(11,(level/10-1)*2);

    private static object Expert(Store s)
    {
        int characterLevel=checked((int)((long?)s.Scalar("SELECT level FROM native_progress WHERE character_id=$c")??1));
        var doc=s.Document("subjob");
        int job=(int?)doc["Job"]??0,experience=(int?)doc["Experience"]??0;
        int experienceLevel=job==0?0:ExpertStarts.Count(x=>x<=experience);
        int levelLimit=ExpertLimit(characterLevel);
        return new
        {
            s.CharacterId,s.AccountId,job,jobName=job>0&&job<Experts.Length?Experts[job]:null,
            experience,level=Math.Min(levelLimit,experienceLevel),experienceLevel,levelLimit,
            grade=(int?)doc["Grade"]??0,endurance=(int?)doc["Endurance"]??0,recipes=(doc["Recipes"] as JsonArray)?.Count??0,
            characterLevel,jobs=Enumerable.Range(1,4).Select(id=>new{id,name=Experts[id],maximumLevel=12}).ToArray(),
            s.Revision,editable=true
        };
    }

    private static object SetExpert(Store s,JsonElement body)
    {
        int job=(int)Integer(body,"job",0,4);
        int characterLevel=checked((int)((long?)s.Scalar("SELECT level FROM native_progress WHERE character_id=$c")??1));
        if(job!=0&&ExpertLimit(characterLevel)==0)throw new InvalidDataException("角色尚未达到学习副职业的等级。");
        int level=job==0?0:(int)Integer(body,"value",1,ExpertLimit(characterLevel));
        var doc=s.Document("subjob");
        if(job==0||(int?)doc["Job"]!=job)
        {
            doc["Job"]=job;
            doc["Grade"]=job is 1 or 3?1:0;
            doc["Endurance"]=job is 1 or 3?300:0;
            doc["Recipes"]=new JsonArray();
            if(job!=0||doc["AbandonState"]==null)doc["AbandonState"]=0;
        }
        doc["Experience"]=job==0?0:ExpertStarts[level-1];
        s.Save("subjob",doc);
        return new {message=job==0?"已清除副职业，保留放弃标记。":$"已写入{Experts[job]} Lv.{level}。"};
    }

    // 每一档起点与前一个整数均由同一隔离角色的原生 PVP 档案确认。
    private static readonly long[] GradeStarts=
    [
        5000,15000,30000,50000,80000,125000,185000,275000,395000,545000,725000,935000,
        1175000,1445000,1745000,2075000,2435000,2825000,3245000,4095000,5095000,6345000
    ];

    internal static object Pvp(SqliteConnection db,SqliteTransaction tx,long cid,long uid)
    {
        var doc=new Store(db,tx,cid,uid).Document("pvp_profile");
        return new
        {
            experience=(long?)doc["Experience"]??0,grade=(int?)doc["Grade"]??0,
            rankPoints=(int?)doc["RankPoints"]??0,season=(int?)doc["Season"]??0,
            matches=(long?)doc["Matches"]??0,wins=(long?)doc["Wins"]??0,maximumRankPoints=9999
        };
    }

    private static object SetPvp(Store s,JsonElement body,bool rank)
    {
        long value=Integer(body,"value",0,rank?9999:uint.MaxValue);
        var doc=s.Document("pvp_profile");
        foreach(string name in new[]{"Experience","Grade","RankPoints","Matches","Wins","OpaqueCounter","Season"})
            doc[name]??=0;
        doc["Present"]=true;
        doc["Source"]??="native_pvp_profile";
        if(rank)doc["RankPoints"]=value;
        else
        {
            doc["Experience"]=value;
            doc["Grade"]=GradeStarts.Count(start=>start<=value);
        }
        s.Save("pvp_profile",doc);
        return new {gameplayApplied=false,message=(rank?"段位积分":"决斗经验与对应等级")+"已保存，当前决斗场尚未读取该档案。"};
    }

    private static object OpenSlots(Store s)
    {
        var doc=s.Document("equipment_slot_mask");
        var flags=(long?)doc["Value"]??0;
        doc["Value"]=flags|19L;
        s.Save("equipment_slot_mask",doc);
        return new {message="已写入特殊装备槽开启标记。",specialSlotFlags=flags|19L};
    }

    private static object AdventureExp(Store s,JsonElement body)
    {
        long amount=Integer(body,"value",1,1_000_000_000_000);
        long before=(long?)s.Scalar("SELECT experience FROM native_adventure_account WHERE account_id=$a")??0;
        if(before>long.MaxValue-amount)throw new InvalidDataException("冒险团经验超出存档范围。");
        s.Execute("""
            INSERT INTO native_adventure_account(account_id,experience) VALUES($a,$p0)
            ON CONFLICT(account_id) DO UPDATE SET experience=excluded.experience
            """,before+amount);
        return new {message=$"冒险团经验已增加 {amount}。",experience=before+amount};
    }
}
