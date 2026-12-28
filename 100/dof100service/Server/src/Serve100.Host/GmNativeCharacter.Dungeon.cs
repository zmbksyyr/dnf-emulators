using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Serve100.Host;

internal static partial class GmNativeCharacter
{
    private static readonly string[] Difficulties=["普通","冒险","勇士","王者","地狱"];

    internal static int DungeonId(string route)
    {
        int index=route.IndexOf('?');
        int id=0;
        if(index>=0)
        {
            foreach(string param in route[(index+1)..].Split('&'))
            {
                const string prefix="dungeonId=";
                if(!param.StartsWith(prefix,StringComparison.Ordinal))continue;
                if(id!=0||!int.TryParse(param.AsSpan(prefix.Length),NumberStyles.None,CultureInfo.InvariantCulture,out id)||id<=0)
                    throw new InvalidDataException("副本编号无效。");
            }
        }
        return id>0?id:throw new InvalidDataException("请提供副本编号 dungeonId。");
    }

    private sealed record Dungeon(string? Name,int? MinLevel,string Rule,int[] Supported,int[] Unlockable)
    {
        public int Available=>Rule switch
        {
            "sequential"=>Supported.Length==5?5:Unlockable.Length+1,
            "not-ordinary"=>1,
            _=>Supported.Length==0?1:Supported.Max()+1
        };
    }

    private static Dungeon Lookup(int id)
    {
        var info=GmNativeCatalog.Dungeon(id)??throw new InvalidDataException("本版没有这个副本。");
        bool ordinary=info.GetProperty("category").GetString()=="ordinary"&&info.GetProperty("enterable").GetBoolean();
        int[] supported=info.GetProperty("declared").EnumerateArray().Take(5)
            .Select((v,i)=>v.ValueKind==JsonValueKind.True?i:-1).Where(i=>i>=0).ToArray();
        string? special=info.TryGetProperty("special",out var key)?key.GetString():null;
        string rule=!ordinary?"not-ordinary":special??(supported is [4]?"storm":"sequential");
        // 难度 4 可在目录声明，GM 界面只补写 1～3 的前置记录。终局和智慧不按通关解锁。
        int[] unlockable=rule=="sequential"?Enumerable.Range(1,3).TakeWhile(supported.Contains).ToArray():[];
        int? min=info.TryGetProperty("minimumLevel",out var lv)&&lv.ValueKind==JsonValueKind.Number?lv.GetInt32():null;
        return new(info.GetProperty("name").GetString(),min,rule,supported,unlockable);
    }

    internal static object PreparedDifficulty(SqliteConnection db,SqliteTransaction tx,long cid,long uid,int id,
        string name,int minimumLevel,int[] supported)
        =>Difficulty(new Store(db,tx,cid,uid),id,new Dungeon(name,minimumLevel,"prepared",supported,[]));

    private static object Difficulty(Store s,int id,Dungeon? source=null)
    {
        var d=source??Lookup(id);
        var clears=s.Rows("""
            SELECT c.difficulty,count(*),sum(CASE WHEN json_valid(r.state_json)
                THEN coalesce(json_extract(r.state_json,'$.Gm')='dungeon-difficulty',0) ELSE 0 END),
                min(unixepoch(c.cleared_utc)),max(unixepoch(c.cleared_utc))
            FROM native_dungeon_clear c
            JOIN native_dungeon_run r ON r.id=c.run_id AND r.character_id=c.character_id AND r.dungeon_id=c.dungeon_id
            WHERE c.character_id=$c AND c.dungeon_id=$p0 AND c.difficulty BETWEEN 0 AND 4
            GROUP BY c.difficulty ORDER BY c.difficulty
            """,r=>new
            {
                difficulty=r.GetInt32(0),name=Difficulties[r.GetInt32(0)],count=r.GetInt32(1),gmCount=r.GetInt32(2),
                first=r.IsDBNull(3)?(long?)null:r.GetInt64(3),last=r.IsDBNull(4)?(long?)null:r.GetInt64(4)
            },id);
        return new
        {
            s.AccountId,s.CharacterId,dungeonId=id,d.Name,minimumLevel=d.MinLevel,
            d.Rule,ruleNote=d.Rule=="prepared"?"本服按装载的迷宫、任务和入口条件校验难度，原生通关记录仅供核对，不用于逐级解锁。":
                d.Rule=="sequential"?"档案按普通副本声明显示。补写只增加前置通关记录，不发经验与奖励。":"此副本不支持按前置通关记录补写难度。",
            d.Supported,cleared=clears.Select(row=>row.difficulty).ToArray(),clears,d.Available,d.Unlockable,
            difficulties=Difficulties,s.Revision,editable=d.Rule=="sequential"
        };
    }

    private static object Unlock(Store s,JsonElement body)
    {
        int id=(int)Integer(body,"dungeonId",1,int.MaxValue),target=(int)Integer(body,"difficulty",1,3);
        var d=Lookup(id);
        if(!d.Unlockable.Contains(target))throw new InvalidDataException("此副本不能补写所选难度的前置通关记录。");
        string request=body.TryGetProperty("requestId",out var key)&&key.ValueKind==JsonValueKind.String
            &&Guid.TryParse(key.GetString(),out var token)?token.ToString("N"):Guid.NewGuid().ToString("N");
        int written=0;
        for(int difficulty=0;difficulty<target;difficulty++)
        {
            if(s.Scalar("""
                SELECT 1 FROM native_dungeon_clear WHERE character_id=$c AND dungeon_id=$p0 AND difficulty=$p1 LIMIT 1
                """,id,difficulty)!=null)continue;
            string run=Guid.NewGuid().ToString("N");
            string state=JsonSerializer.Serialize(new {Gm="dungeon-difficulty",Request="gm-tool:"+request,Difficulty=difficulty});
            s.Execute("""
                INSERT INTO native_dungeon_run(id,character_id,dungeon_id,state_json,started_utc,returned_utc)
                VALUES($p0,$c,$p1,$p2,$p3,$p3)
                """,run,id,state,s.Stamp);
            s.Execute("""
                INSERT INTO native_dungeon_clear(run_id,character_id,dungeon_id,difficulty,experience,cleared_utc)
                VALUES($p0,$c,$p1,$p2,0,$p3)
                """,run,id,difficulty,s.Stamp);
            written++;
        }
        return new {gameplayApplied=false,message=(written==0?"已存在所需前置通关记录。":$"已补写 {written} 条前置通关记录。")
            +"进入副本仍按本服的地图、任务与入口条件校验。",written};
    }
}
