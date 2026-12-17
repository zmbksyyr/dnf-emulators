using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Host;

// The caller owns the offline guard, revision, receipt, transaction and refresh.
// Native account and character IDs must never be used as local game session IDs.
internal static partial class GmNativeItems
{
    internal static object? Handle(SqliteConnection db,SqliteTransaction tx,long cid,long uid,string route,
        JsonElement? body,LocalPvfItemTemplates items)
    {
        var s=new Store(db,tx,cid,uid);
        string action=route.Split('?',2)[0];
        if(body is not {} data)return action switch
        {
            "equipment-options"=>EquipmentOptions(s),
            "creatures"=>Creatures(s),
            "creature-effect"=>CreatureEffect(s),
            "talismans"=>Talismans(s),
            _=>null
        };
        string? result=action switch
        {
            "delete-item"=>DeleteItem(s,data),
            "equipment-options"=>SetEquipmentOptions(s,data),
            "creature-effect"=>GiveEffect(s,data,items),
            "grant"=>GiveTitles(s,data,items),
            "weiyang"=>GiveCompass(s,data),
            "creature"=>throw new InvalidDataException("当前游戏服尚不支持完整加载宠物栏和宠物装备，未发放。"),
            "talisman"=>throw new InvalidDataException("当前游戏服尚不支持完整加载护石栏、符文及插槽，未发放。"),
            _=>null
        };
        if(result is null)return null;
        if(s.Execute("""
            UPDATE native_inventory SET revision=revision+1,updated_utc=$p0
            WHERE character_id=$c AND revision<9223372036854775807
            """,s.Stamp)!=1)throw new InvalidDataException("未能更新角色背包版本，操作已取消。");
        return new {message=result};
    }

    private static long Number(JsonElement data,string key,long min=0,long max=uint.MaxValue)
    {
        if(data.ValueKind!=JsonValueKind.Object||!data.TryGetProperty(key,out var raw)
            ||raw.ValueKind!=JsonValueKind.Number||!raw.TryGetInt64(out long value)||value<min||value>max)
            throw new InvalidDataException($"{key} 必须是 {min} 到 {max} 之间的整数。");
        return value;
    }

    private sealed class Store(SqliteConnection db,SqliteTransaction tx,long cid,long uid)
    {
        internal SqliteConnection Db=>db;
        internal SqliteTransaction Tx=>tx;
        internal long Id=>cid;
        internal string AccountId=>uid.ToString(CultureInfo.InvariantCulture);
        internal string CharacterId=>cid.ToString(CultureInfo.InvariantCulture);
        internal string Stamp {get;}=DateTimeOffset.UtcNow.ToString("O",CultureInfo.InvariantCulture);
        internal long Revision=>(long?)Scalar("SELECT revision FROM native_inventory WHERE character_id=$c")
            ??throw new InvalidDataException("找不到角色背包。");

        private SqliteCommand Command(string sql,object[] values)
        {
            var command=db.CreateCommand();
            command.Transaction=tx;
            command.CommandText=sql;
            if(sql.Contains("$c",StringComparison.Ordinal))command.Parameters.AddWithValue("$c",cid);
            if(sql.Contains("$a",StringComparison.Ordinal))command.Parameters.AddWithValue("$a",uid);
            for(int i=0;i<values.Length;i++)command.Parameters.AddWithValue("$p"+i,values[i]);
            return command;
        }

        internal T[] Rows<T>(string sql,Func<SqliteDataReader,T> read,params object[] values)
        {
            using var command=Command(sql,values);
            using var reader=command.ExecuteReader();
            var result=new List<T>();
            while(reader.Read())result.Add(read(reader));
            return result.ToArray();
        }

        internal object? Scalar(string sql,params object[] values)
        {
            using var command=Command(sql,values);
            return command.ExecuteScalar();
        }

        internal int Execute(string sql,params object[] values)
        {
            using var command=Command(sql,values);
            return command.ExecuteNonQuery();
        }
    }

    internal static string? DeleteIssue(SqliteConnection db,SqliteTransaction tx,long cid,int list,int slot,long template)
    {
        if(list is not (0 or 1 or 2 or LocalMedalInventory.Location))
            return "仅可删除背包、装扮栏、个人仓库及公会勋章栏中的物品。";
        if(list==0&&slot==0||template<=0)return "金币请用金币修改。";
        var s=new Store(db,tx,cid,0);
        return s.Scalar("""
            SELECT CASE
              WHEN i.template<>$p2 THEN '物品已变化，请刷新背包。'
              WHEN g.cargo_locked=1 OR p.state<>0 OR p.sort_lock<>0 THEN '物品已锁定或尚未解锁。'
              WHEN g.template<>i.template OR p.template<>i.template OR o.template<>i.template OR
                   d.template<>i.template OR d.data<>i.data OR a.template<>i.template OR a.data<>i.data
                   THEN '物品附加记录与当前物品不一致，请先检查存档。'
              WHEN t.template IS NOT NULL THEN '无法从普通背包删除带护石实例的物品。'
              ELSE '' END
            FROM native_item i
            LEFT JOIN native_item_growth g USING(character_id,list,slot)
            LEFT JOIN native_item_protection p USING(character_id,list,slot)
            LEFT JOIN native_item_origin o USING(character_id,list,slot)
            LEFT JOIN native_cash_avatar_period a USING(character_id,list,slot)
            LEFT JOIN native_talisman_instance t USING(character_id,list,slot)
            LEFT JOIN native_item_daily d ON d.scope=0 AND d.holder=i.character_id AND d.list=i.list AND d.slot=i.slot
            WHERE i.character_id=$c AND i.list=$p0 AND i.slot=$p1
            """,list,slot,template) switch
        {
            ""=>null,
            string issue=>issue,
            _=>"该槽位物品已不存在，请刷新背包。"
        };
    }

    private static string DeleteItem(Store s,JsonElement data)
    {
        int list=(int)Number(data,"listType",0,255),slot=(int)Number(data,"slot",0,32767);
        long template=Number(data,"expectedItemId",1);
        string? issue=DeleteIssue(s.Db,s.Tx,s.Id,list,slot,template);
        if(issue!=null)throw new InvalidDataException(issue);
        foreach(string table in new[]{"native_item_growth","native_item_protection","native_item_origin","native_cash_avatar_period"})
            s.Execute($"DELETE FROM {table} WHERE character_id=$c AND list=$p0 AND slot=$p1 AND template=$p2",list,slot,template);
        s.Execute("""
            DELETE FROM native_item_daily WHERE scope=0 AND holder=$c AND list=$p0 AND slot=$p1 AND template=$p2
            """,list,slot,template);
        if(s.Execute("DELETE FROM native_item WHERE character_id=$c AND list=$p0 AND slot=$p1 AND template=$p2",
            list,slot,template)!=1)throw new InvalidDataException("物品已变化，请重新选择。");
        return "已删除指定槽位的物品。";
    }

    private static object Creatures(Store s)
    {
        var creatures=s.Rows("""
            SELECT c.handle,c.template,c.level,c.experience,c.satiety,i.list,i.slot
            FROM native_creature c LEFT JOIN native_item i
              ON i.character_id=c.character_id AND i.template=c.template AND i.data=c.handle AND i.list IN (3,7)
            WHERE c.character_id=$c ORDER BY c.handle
            """,r=>new {handle=r.GetInt64(0),template=r.GetInt64(1),level=r.GetInt32(2),experience=r.GetInt64(3),
                satiety=r.GetInt32(4),list=r.IsDBNull(5)?(int?)null:r.GetInt32(5),
                slot=r.IsDBNull(6)?(int?)null:r.GetInt32(6),equipped=!r.IsDBNull(5)&&r.GetInt32(5)==3,
                name=(string?)null,customName=(string?)null});
        return new {s.AccountId,s.CharacterId,s.Revision,creatures,editable=false};
    }

    private static object CreatureEffect(Store s)
    {
        long now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        // Effects are kept separately from the list of permanent effect items.
        object? last=null;
        bool active=false,coolingDown=false;
        if(s.Scalar("SELECT payload FROM native_character_doc WHERE character_id=$c AND domain='creature_effect'") is string text)
        {
            var doc=JsonNode.Parse(text,new JsonNodeOptions{PropertyNameCaseInsensitive=true}) as JsonObject;
            if(doc?["itemId"] is {} item&&doc["startedAt"] is {} start&&doc["endsAt"] is {} end&&doc["reuseAfter"] is {} reuse)
            {
                last=new {itemId=item.GetValue<long>(),startedAt=start.GetValue<long>(),endsAt=end.GetValue<long>(),reuseAfter=reuse.GetValue<long>()};
                active=end.GetValue<long>()>now;
                coolingDown=reuse.GetValue<long>()>now;
            }
            else throw new InvalidDataException("无法识别宠物特效记录，请先检查存档。");
        }
        return new {s.AccountId,s.CharacterId,s.Revision,now,last,active,coolingDown,editable=true};
    }

    private static object Talismans(Store s)
    {
        var rows=s.Rows("""
            SELECT t.list,t.slot,t.template,t.instance,t.sockets,coalesce(p.state,0),coalesce(g.cargo_locked,0)
            FROM native_talisman_instance t
            LEFT JOIN native_item_protection p USING(character_id,list,slot,template)
            LEFT JOIN native_item_growth g USING(character_id,list,slot,template)
            WHERE t.character_id=$c ORDER BY t.list,t.slot
            """,r=>
            {
                int list=r.GetInt32(0),slot=r.GetInt32(1);
                byte[] data=(byte[])r[4];
                bool rune=list==46?slot>=80:data.All(b=>b==0);
                string raw=r.GetString(3);
                return new {list,slot,itemId=r.GetInt64(2),rune,place=list==3?"穿戴栏":rune?"符文页":"护石页",
                    identity=Guid.TryParse(raw,out var id)?id.ToString("D"):raw,sockets=Convert.ToHexString(data),
                    locked=r.GetInt32(5)!=0||r.GetInt32(6)!=0};
            });
        return new {s.AccountId,s.CharacterId,s.Revision,rows,talismans=rows.Count(r=>r.list==46&&!r.rune),
            runes=rows.Count(r=>r.list==46&&r.rune),talismanCapacity=80,runeCapacity=240,editable=false};
    }
}
