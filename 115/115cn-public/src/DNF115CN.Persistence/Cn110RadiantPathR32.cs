#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record RadiantRouteR32(int Id, int Seconds, int Gold, int WeeklyFree,
    uint SpeedMaterial, int SpeedCount, int SpeedSeconds, TourPrizeR31[] Pool);

public sealed partial class Cn110PlayTasksR28
{
    public const string PathDdl = """
        CREATE TABLE IF NOT EXISTS cn110_path_r32(
          account_id INTEGER PRIMARY KEY REFERENCES account(account_id) ON DELETE CASCADE,
          revision INTEGER NOT NULL DEFAULT 0 CHECK(revision>=0),
          route INTEGER NOT NULL DEFAULT 0, ends INTEGER NOT NULL DEFAULT 0,
          prize TEXT NOT NULL DEFAULT '', speed_item INTEGER NOT NULL DEFAULT 0,
          speed_count INTEGER NOT NULL DEFAULT 0, speed_seconds INTEGER NOT NULL DEFAULT 0);
        CREATE TABLE IF NOT EXISTS cn110_path_free_r32(
          account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
          route INTEGER NOT NULL, week INTEGER NOT NULL, used INTEGER NOT NULL CHECK(used>=0),
          PRIMARY KEY(account_id,route));
        """;

    private Dictionary<int,RadiantRouteR32> pathRoutes=new();
    private string pathEdition="offline";

    public void ConfigurePaths(string json)
    {
        var routes=JsonSerializer.Deserialize<RadiantRouteR32[]>(json,new JsonSerializerOptions
            { UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow });
        if (routes is not {Length: >=1 and <=32} ||
            routes.Any(r=>r==null || r.Id is <1 or >999 || r.Seconds is <1 or >2592000 ||
              r.Gold is <0 or >400000000 || r.WeeklyFree is <0 or >100 ||
              (r.SpeedMaterial==0 ? r.SpeedCount!=0 || r.SpeedSeconds!=0 :
                !SqliteAccountMaterialStore.Contains(r.SpeedMaterial) || r.SpeedCount is <1 or >1000000 ||
                r.SpeedSeconds<1 || r.SpeedSeconds>r.Seconds) ||
              r.Pool is not {Length: >=1 and <=64} || r.Pool.Any(p=>p==null || p.Weight is <1 or >1000000 ||
                  RewardFrom(p.Attachment,1)==null)) ||
            routes.Select(r=>r.Id).Distinct().Count()!=routes.Length)
            throw new InvalidDataException("Invalid radiant path routes");
        pathRoutes=routes.ToDictionary(r=>r.Id);
        pathEdition=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(routes)))[..8];
    }

    internal static PlayTaskCommandR28 ParsePath(string[] parts)
    {
        if (parts.Length==2) return new("path");
        if (parts.Length==4 && parts[2] is "fast" or "take") return new("path-"+parts[2],0,parts[3]);
        int.TryParse(parts[^1],NumberStyles.None,CultureInfo.InvariantCulture,out int info);
        if(parts.Length==3 && info is >=1 and <=999) return new("path-info",info);
        if(parts.Length==5 && parts[2]=="go" &&
            int.TryParse(parts[3],NumberStyles.None,CultureInfo.InvariantCulture,out int id) && id is >=1 and <=999)
            return new("path-go",id,parts[4]);
        return new("path-help");
    }

    private (string Text,bool GoldChanged) RunPath(SqliteConnection db,SqliteTransaction tx,long account,long character,PlayTaskCommandR28 cmd)
    {
        long now=clock.GetUtcNow().ToUnixTimeSeconds();
        int week=Periods().Week;
        using var q=db.CreateCommand();
        q.Transaction=tx;
        q.Parameters.AddWithValue("$a",account);
        q.Parameters.AddWithValue("$c",character);
        q.Parameters.AddWithValue("$w",week);
        int Write(string sql) { q.CommandText=sql; return q.ExecuteNonQuery(); }

        if (TryReplayRadiantPathR78(db,tx,account,character,cmd,out var replayed))
            return replayed;
        Write("INSERT OR IGNORE INTO cn110_path_r32(account_id) VALUES($a)");
        q.CommandText="SELECT revision,route,ends,prize,speed_item,speed_count,speed_seconds FROM cn110_path_r32 WHERE account_id=$a";
        long revision,ends;
        int active,speedCount,speedSeconds;
        uint speedItem;
        string prize;
        using(var row=q.ExecuteReader())
        {
            row.Read();
            revision=row.GetInt64(0);active=row.GetInt32(1);ends=row.GetInt64(2);prize=row.GetString(3);
            speedItem=checked((uint)row.GetInt64(4));speedCount=row.GetInt32(5);speedSeconds=row.GetInt32(6);
        }
        string ticket=FormattableString.Invariant($"{pathEdition}-{week:X}-{revision:X}");
        if(cmd.Verb=="path")
        {
            if(active!=0)
                return ($"光辉蹊径 路线{active}，剩余{Math.Max(0,ends-now)}秒。加速{speedItem}×{speedCount}缩短{speedSeconds}秒。操作码 {ticket}",false);
            return (pathRoutes.Count==0 ? "本服尚未配置光辉蹊径路线。" :
                $"光辉蹊径 路线 {string.Join(",",pathRoutes.Keys.Order())}，输入 #play path 路线号 查看。",false);
        }
        if(cmd.Verb is "path-info" or "path-go")
        {
            if (!pathRoutes.TryGetValue(cmd.Slot,out var route)) return ("没有这条路线。",false);
            q.Parameters.AddWithValue("$route",route.Id);
            q.CommandText="SELECT week,used FROM cn110_path_free_r32 WHERE account_id=$a AND route=$route";
            int used=0;
            using(var free=q.ExecuteReader()) if(free.Read())
            {
                if(free.GetInt32(0)>week) return ("服务器周历早于已有记录。",false);
                if(free.GetInt32(0)==week) used=free.GetInt32(1);
            }
            bool freeEntry=used<route.WeeklyFree;
            if(cmd.Verb=="path-info")
                return ($"路线{route.Id} 时长{route.Seconds}秒，费用{route.Gold}金币，周免费剩{Math.Max(0,route.WeeklyFree-used)}次。#play path go {route.Id} {ticket}",false);
            if(cmd.Ticket!=ticket) return ("操作码已失效，请重新查看路线。",false);
            if(active!=0) return ("账号有尚未收取的探索。",false);
            if(freeEntry)
                Write("INSERT INTO cn110_path_free_r32(account_id,route,week,used) VALUES($a,$route,$w,1) ON CONFLICT(account_id,route) DO UPDATE SET used=CASE WHEN week=$w THEN used+1 ELSE 1 END,week=$w");
            else if(route.Gold>0)
            {
                q.Parameters.AddWithValue("$fee",route.Gold);
                if(Write("UPDATE character_wallet SET gold=gold-$fee WHERE character_id=$c AND gold>=$fee")!=1)
                    return ("角色金币不足。",false);
            }
            q.Parameters.AddWithValue("$end",checked(now+route.Seconds));
            q.Parameters.AddWithValue("$prize",Draw(route.Pool));
            q.Parameters.AddWithValue("$item",(long)route.SpeedMaterial);
            q.Parameters.AddWithValue("$count",route.SpeedCount);
            q.Parameters.AddWithValue("$seconds",route.SpeedSeconds);
            Write("UPDATE cn110_path_r32 SET revision=revision+1,route=$route,ends=$end,prize=$prize,speed_item=$item,speed_count=$count,speed_seconds=$seconds WHERE account_id=$a");
            string goResponse=freeEntry?"探索已开始，已使用本路线周免费次数。":"探索已开始。";
            bool goldChanged=!freeEntry && route.Gold>0;
            SaveRadiantPathReceiptR78(db,tx,account,character,cmd,goResponse,goldChanged,now);
            tx.Commit();
            return (goResponse,goldChanged);
        }
        if(cmd.Verb is not ("path-fast" or "path-take")) return ("#play path 查看；#play path fast 操作码 加速，#play path take 操作码 收取。",false);
        if(cmd.Ticket!=ticket) return ("操作码已失效，请重新查看 #play path。",false);
        if(active==0) return ("账号没有进行中的探索。",false);
        if(cmd.Verb=="path-fast")
        {
            if(now>=ends || speedItem==0) return ("本次探索无需或不支持加速。",false);
            q.Parameters.AddWithValue("$item",(long)speedItem);
            q.Parameters.AddWithValue("$count",speedCount);
            if(Write("UPDATE account_material SET count=count-$count WHERE account_id=$a AND item_id=$item AND count>=$count")!=1)
                return ("共享材料不足，本次未加速。",false);
            q.Parameters.AddWithValue("$end",Math.Max(now,ends-speedSeconds));
            Write("UPDATE cn110_path_r32 SET ends=$end,revision=revision+1 WHERE account_id=$a");
            const string fastResponse="已消耗共享材料并缩短探索时间。";
            SaveRadiantPathReceiptR78(db,tx,account,character,cmd,fastResponse,true,now);
            tx.Commit(); return (fastResponse,true);
        }
        if(now<ends) return ($"探索还有{ends-now}秒。",false);
        var reward=RewardFrom(prize,1);
        if(reward==null) return ("已保存的奖品在当前资源不可发放，保留领取资格。",false);
        Guid mailReq = new Guid(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"radiant-path:{account}:{character}:{pathEdition}:{revision}")).AsSpan(0, 16));
        try
        {
            if(!SqliteInventoryStore.QueueMail(db,tx,account,character,mailReq,"光辉蹊径",[reward],now,now+30L*86400))
                return ("奖品投递失败，保留领取资格。",false);
        }
        catch(InvalidDataException ex) when(ex.Message=="Mailbox is full") { return ("邮箱已满，保留原奖品。",false); }
        Write("UPDATE cn110_path_r32 SET route=0,ends=0,prize='',speed_item=0,speed_count=0,speed_seconds=0,revision=revision+1 WHERE account_id=$a");
        const string takeResponse="探索奖品已寄至当前角色邮箱。";
        SaveRadiantPathReceiptR78(db,tx,account,character,cmd,takeResponse,false,now);
        tx.Commit();return (takeResponse,false);
    }
}
