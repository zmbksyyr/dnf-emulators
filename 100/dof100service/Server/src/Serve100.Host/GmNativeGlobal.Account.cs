using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Serve100.Host;

internal static partial class GmNativeGlobal
{
    // Cumulative account thresholds exposed by the reference adventure view.
    private static readonly long[] AdventureStarts=
    [
        0,500000000,1030000000,1591800000,2187308000,2818546480,3487659268,4196918824,4948733953,5745657990,
        6590397469,7485821317,8434970596,9441068831,10507532961,11637984938,12836264034,14106439876,15452826268,16879995844,
        18392795595,19996363331,21696145131,23497913839,25407788669,27432255989,29578191348,31852882829,34264055799,36819899147,
        39529093096,42400838682,45444889003,48671582343,52091877284,61707959337,79311467278,106899257579,146468186712,198018254677
    ];

    private static object Adventure(Store db,long uid)
    {
        db.Account(uid);
        var row=db.Read("SELECT name,experience FROM native_adventure_account WHERE account_id=@p0",
            r=>new {name=r.GetString(0),experience=r.GetInt64(1)},uid).SingleOrDefault();
        long exp=row?.experience??0;
        int level=AdventureStarts.Count(n=>n<=exp);
        var doc=db.Doc(uid,"adventure_expedition");
        return new {accountId=uid,name=row?.name??"",level,maximumLevel=AdventureStarts.Length,experience=exp,
            levelExperience=exp-AdventureStarts[level-1],
            nextLevelExperience=level==AdventureStarts.Length?(long?)null:AdventureStarts[level]-AdventureStarts[level-1],
            honor=Field(doc,"Honor",0L),valor=Field(doc,"Valor",0L),online=false,levelStarts=AdventureStarts,
            gameplayApplied=false,message=Preview};
    }

    private static long WeekStart(long now)
    {
        var china=DateTimeOffset.FromUnixTimeSeconds(now).ToOffset(China).AddHours(-6);
        var thursday=china.Date.AddDays(-((int)china.DayOfWeek+3)%7);
        return new DateTimeOffset(thursday.AddHours(6),China).ToUnixTimeSeconds();
    }

    private static object Weekly(Store db,long uid,JsonElement? body,bool guidance)
    {
        db.Account(uid);
        long week=WeekStart(db.Now);
        var choices=db.Read("""
            SELECT c.id,c.creation_id,c.name,c.slot,p.level FROM character c JOIN native_progress p ON p.character_id=c.id
            WHERE c.account_id=@p0 ORDER BY c.slot,c.id
            """,r=>new {character=r.GetInt64(0),creation=r.GetString(1),name=r.GetString(2),slot=r.GetInt32(3),level=r.GetInt32(4)},uid);
        const string domain="adventure_weekly";
        var doc=db.Doc(uid,domain)??new JsonObject();
        long storedWeek=Field(doc,"Week",0L);
        if(storedWeek>week)throw new InvalidDataException("原生周任务日期晚于当前周期，请核对系统时间。");
        if(storedWeek!=week)
        {
            doc["Week"]=week;
            doc["Logins"]=new JsonArray();
            doc["Claimed"]=new JsonArray(false,false,false,false,false);
            doc["Bindings"]=new JsonArray();
            doc["SavedProgress"]=new JsonObject();
        }
        var saved=doc["Bindings"] as JsonArray??throw new InvalidDataException("原生周任务绑定格式异常。");
        var bindings=saved.Select(item=>
        {
            var entry=item as JsonObject??throw new InvalidDataException("无法识别已绑定角色。");
            long character=Field(entry,"Character",0L);
            string creation=Field(entry,"Creation","");
            var current=choices.SingleOrDefault(c=>c.character==character&&c.creation==creation);
            return new {character,creation,name=current?.name??Field(entry,"Name",""),boundAt=Field(entry,"BoundAt",0L),
                deleted=current==null,slot=current?.slot};
        }).ToArray();
        if(guidance)
            return bindings.Select(b=>new {b.character,b.name,b.deleted,fame=(int?)null,recommendations=Array.Empty<object>(),
                available=false,message="当前只读取原生绑定，尚未接入名望和副本推荐算法。"}).ToArray();
        string revision=Revision(new {uid,week,choices,saved});
        if(body is not {} input)
            return new {accountId=uid,week,bindings,available=choices,revision,canWrite=true,gameplayApplied=false,message=Preview};
        if(!Guid.TryParse(Text(input,"requestId"),out Guid requestId)||requestId==Guid.Empty)
            throw new InvalidDataException("缺少有效的周任务请求编号。");
        if(Optional(input,"characters") is not {ValueKind:JsonValueKind.Array} ids||ids.GetArrayLength()>3)
            throw new InvalidDataException("每周最多绑定 3 名角色。");
        var requested=ids.EnumerateArray().Select(item=>item.ValueKind==JsonValueKind.Number&&item.TryGetInt64(out long id)&&id>0
            ?id:throw new InvalidDataException("无效角色编号。")).ToArray();
        if(requested.Distinct().Count()!=requested.Length)throw new InvalidDataException("不能重复绑定角色。");
        string requestKey=$"gm-weekly:{requestId:N}";
        var fingerprint=SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new {uid,requested}));
        var prior=db.Read("""
            SELECT fingerprint,reply FROM native_account_receipt
            WHERE account_id=@p0 AND domain=@p1 AND request_key=@p2
            """,r=>new {hash=r.GetFieldValue<byte[]>(0),reply=r.GetFieldValue<byte[]>(1)},uid,domain,requestKey).SingleOrDefault();
        static object Reply(byte[] payload,bool replay)
        {
            var result=JsonSerializer.Deserialize<WeeklyResult>(payload)??throw new InvalidDataException("绑定回执损坏。");
            return new {success=true,replay,detail=new {observed=result.Observed,week=result.Week,logins=result.Logins,
                claimed=result.Claimed,bindings=result.Bindings.Select(b=>new {character=b.Character,creation=b.Creation,
                    name=b.Name,boundAt=b.BoundAt}),savedProgress=result.SavedProgress},gameplayApplied=false,
                message=replay?"已读取同一请求的存档回执，没有重复保存。":Stored};
        }
        if(prior!=null)
        {
            if(!fingerprint.SequenceEqual(prior.hash))throw new InvalidDataException("周任务请求编号已用于其他操作。");
            return Reply(prior.reply,true);
        }
        Verify(input,revision);
        JsonArray next=[];
        foreach(long id in requested)
        {
            var c=choices.SingleOrDefault(row=>row.character==id&&row.level>=96)
                ??throw new InvalidDataException("weekly_admin_character_not_owned_or_level");
            var existing=bindings.SingleOrDefault(b=>!b.deleted&&b.character==id);
            next.Add(new JsonObject {["Character"]=id,["Creation"]=c.creation,["Name"]=c.name,["BoundAt"]=existing?.boundAt??db.Now});
        }
        doc["Bindings"]=next;
        doc["Observed"]=db.Now;
        var bytes=JsonSerializer.SerializeToUtf8Bytes(doc);
        db.Save(uid,domain,doc);
        db.Write("""
            INSERT INTO native_account_receipt(account_id,domain,request_key,fingerprint,reply,committed_utc)
            VALUES(@p0,@p1,@p2,@p3,@p4,@p5)
            """,uid,domain,requestKey,fingerprint,bytes,DateTime.UtcNow.ToString("O",CultureInfo.InvariantCulture));
        return Reply(bytes,false);
    }

    private sealed record WeeklyBinding(long Character,string Creation,string Name,long BoundAt);
    private sealed record WeeklyResult(long Observed,long Week,JsonArray Logins,JsonArray Claimed,WeeklyBinding[] Bindings,JsonObject SavedProgress);
}
