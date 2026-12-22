using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Host;

/// <summary>冒险团数值里不能逐个字段直改的部分：佣兵拥有情况、商店本月限购，以及各字段的上限和名称。</summary>
public sealed partial class GmWebService
{
    internal LocalMercenaryRules? AdventureRules {get;init;}
    private const string AradDoc="adventure_arad",ExpeditionDoc="adventure_expedition";
    private static readonly string[] TraitNames=["体力","回避率","暴击率","攻击速度"],GradeNames=["1 星","2 星","3 星","特殊"];
    // 佣兵编号由模板和星级算出，单改其中一项会让整份存档无法读取，改用“拥有”开关。
    private static readonly HashSet<string> RoleIdentity=["Id","Template","Job","Branch","Grade","Character"];

    private static string[] PathParts(string path)=>path.Split('/',StringSplitOptions.RemoveEmptyEntries);
    private bool AdventureHidden(string domain,string path)
    {
        var parts=PathParts(path);
        return domain==AradDoc&&(parts is ["Roles",_,var name]&&RoleIdentity.Contains(name)||parts is ["Normal","Run",..])
            ||domain==ExpeditionDoc&&parts is ["Purchases",..]&&AdventureRules is not null;
    }
    private long AdventureMaximum(string domain,string path)
    {
        const int any=int.MaxValue;
        int month=LocalAdventureShop.Month(DateTimeOffset.UtcNow),day=LocalAdventureRotation.Day(DateTimeOffset.UtcNow).DayNumber;
        return domain switch
        {
            ExpeditionDoc=>path switch{"/Honor"=>9999,"/Valor"=>LocalAdventureShop.ValorLimit,"/Month"=>month,"/LastLoginDay"=>day,
                "/ConsecutiveLoginDays"=>any,_=>long.MaxValue},
            AradDoc=>path switch
            {
                "/Normal/Tokens"=>AdventureRules?.TokenLimit??any,"/Capsules"=>AdventureRules?.CapsuleLimit??any,
                "/GoldRecruits"=>AdventureRules?.WeeklyGoldLimit??any,"/S9A1RubyPurchases"=>AdventureRules?.RubyLimit??any,
                "/S9A1RubyMonth"=>month,"/S9A1GoldWeek"=>day,"/S9A1RubyBalance"=>any,
                _=>path.StartsWith("/Traits/",StringComparison.Ordinal)?40:long.MaxValue
            },
            _=>long.MaxValue
        };
    }
    private static string MercenaryName(int job,int branch)=>$"{(job>=0&&job<JobNames.Length?JobNames[job]:$"职业 {job}")} {branch} 系";

    // 能力强化写属性名，佣兵写“职业 · 星级”，并收紧上限。
    private List<SaveField> AdventureFields(string domain,JsonObject doc,List<SaveField> fields)=>fields
        .Select(field=>(Field:field,Path:field.Key.Split(':',3)[2])).Where(row=>!AdventureHidden(domain,row.Path)).Select(row=>
        {
            var parts=PathParts(row.Path);
            string label=domain!=AradDoc?row.Field.Label:parts switch
            {
                ["Traits",var i] when int.Parse(i)<TraitNames.Length=>"能力强化 · "+TraitNames[int.Parse(i)],
                ["Roles",var i,var name] when doc["Roles"]?[int.Parse(i)] is JsonObject role=>
                    $"佣兵 · {MercenaryName((int?)role["Job"]??-1,(int?)role["Branch"]??0)} {GradeNames.ElementAtOrDefault((int?)role["Grade"]??0)??"角色"} · {SaveLabels.GetValueOrDefault(name,name)}",
                _=>row.Field.Label
            };
            return row.Field with {Label=label,Max=Math.Min(row.Field.Max,AdventureMaximum(domain,row.Path))};
        }).ToList();

    private JsonObject AdventureDoc(SqliteConnection db,SqliteTransaction tx,long uid,string domain)
    {
        string? Payload(string name)=>Scalar(db,tx,"SELECT payload FROM native_account_doc WHERE account_id=@p0 AND domain=@p1",uid,name) as string;
        var doc=AdventureDocument.Parse(Payload(domain));
        return domain==AradDoc?AdventureDocument.Effective(doc,Payload("adventure_mercenary") is {} old?AdventureDocument.Parse(old):null):doc;
    }

    private IEnumerable<SaveGroup> AdventureGroups(SqliteConnection db,SqliteTransaction tx,Identity who)
    {
        if(AdventureRules is not {} rules)yield break;
        var owned=(AdventureDoc(db,tx,who.Uid,AradDoc)["Roles"] as JsonArray??[]).OfType<JsonObject>()
            .Where(role=>((long?)role["Character"]??0)==0).Select(role=>(int?)role["Id"]??0).ToHashSet();
        yield return new("mercenary","冒险团 · 佣兵拥有","账号","勾选即拥有该佣兵；取消会移除佣兵和它的经验，并从编队里撤下。",
            Enumerable.Range(0,GradeNames.Length).SelectMany(grade=>rules.Pool.Select(row=>
                new SaveField($"mercenary:{row.CharacterId}/{grade}",$"{GradeNames[grade]} · {MercenaryName(row.Job,row.Branch)}",
                    owned.Contains(MercenaryId(row.CharacterId,grade)),"bool"))).ToList());

        var doc=AdventureDoc(db,tx,who.Uid,ExpeditionDoc);
        var bought=new Dictionary<uint,long>();
        if((int?)doc["Month"]==LocalAdventureShop.Month(DateTimeOffset.UtcNow))
            foreach(var row in (doc["Purchases"] as JsonArray??[]).OfType<JsonObject>())bought[(uint?)row["Template"]??0]=(long?)row["Count"]??0;
        var names=NamesAsync().GetAwaiter().GetResult();
        yield return new("shop","冒险团 · 商店本月已购","账号","改成 0 就能重新购买；上限是该商品的每月限购。佣兵红宝石的已购次数在“硬币、佣兵与能力强化”里。",
            rules.Shop.DistinctBy(item=>item.Template).Select(item=>new SaveField($"shop:{item.Shop}/{item.Template}",
                $"{item.Shop switch{0=>"骁勇结晶",1=>"荣誉结晶",_=>"冒险硬币"}} · {names.GetValueOrDefault((int)item.Template,"物品 "+item.Template)}（限 {item.Limit}）",
                bought.GetValueOrDefault(item.Template),"int",0,item.Limit)).ToList());
    }
    private static int MercenaryId(int template,int grade)=>1+template+1000*grade;

    private void ApplyAdventureGroups(SqliteConnection db,SqliteTransaction tx,Identity who,SaveChange[] changes,string now)
    {
        var roles=changes.Where(c=>c.Key.StartsWith("mercenary:",StringComparison.Ordinal)).ToArray();
        var shop=changes.Where(c=>c.Key.StartsWith("shop:",StringComparison.Ordinal)).ToArray();
        if(roles.Length+shop.Length==0)return;
        var rules=AdventureRules??throw new InvalidDataException("本服没有加载冒险团资料。");
        static (int First,int Second) Pair(string key)
        {
            var parts=key[(key.IndexOf(':')+1)..].Split('/');
            return parts.Length==2&&int.TryParse(parts[0],out int a)&&int.TryParse(parts[1],out int b)?(a,b):throw new InvalidDataException("未知的冒险团数值。");
        }
        if(roles.Length!=0)
        {
            var doc=AdventureDoc(db,tx,who.Uid,AradDoc);
            var list=(doc["Roles"] as JsonArray??[]).OfType<JsonObject>().Select(row=>row.DeepClone()).ToList();
            foreach(var change in roles)
            {
                var (template,grade)=Pair(change.Key);
                var row=rules.Pool.FirstOrDefault(p=>p.CharacterId==template);
                if(row is null||grade<0||grade>=GradeNames.Length)throw new InvalidDataException("未知的佣兵。");
                int id=MercenaryId(template,grade);
                bool Same(JsonNode role)=>(int?)role["Id"]==id&&((long?)role["Character"]??0)==0;
                if(!change.Value.GetBoolean())
                {
                    list.RemoveAll(Same);
                    foreach(var party in (doc["Parties"] as JsonArray??[]).OfType<JsonObject>())
                        if(party["Members"] is JsonArray members)
                            for(int i=0;i<members.Count;i++)if((long?)members[i]==id)members[i]=0;
                }
                else if(!list.Any(Same))
                    list.Add(System.Text.Json.JsonSerializer.SerializeToNode(new LocalMercenaryRole(id,template,row.Job,row.Branch,grade))!);
            }
            doc["Roles"]=new JsonArray(list.ToArray());
            WriteDoc(db,tx,who.Uid,AradDoc,doc,now);
        }
        if(shop.Length!=0)
        {
            var doc=AdventureDoc(db,tx,who.Uid,ExpeditionDoc);
            int month=LocalAdventureShop.Month(DateTimeOffset.UtcNow);
            var rows=(int?)doc["Month"]==month?(doc["Purchases"] as JsonArray??[]).OfType<JsonObject>().Select(row=>row.DeepClone()).ToList():[];
            foreach(var change in shop)
            {
                var (kind,template)=Pair(change.Key);
                var item=rules.Shop.FirstOrDefault(row=>row.Shop==kind&&row.Template==template)??throw new InvalidDataException("未知的商店商品。");
                long count=Whole(change,0,item.Limit);
                rows.RemoveAll(row=>(long?)row["Template"]==template);
                if(count>0)rows.Add(new JsonObject{["Shop"]=kind,["Template"]=template,["Count"]=count});
            }
            doc["Month"]=month;doc["Purchases"]=new JsonArray(rows.ToArray());
            WriteDoc(db,tx,who.Uid,ExpeditionDoc,doc,now);
        }
    }

    private static void WriteDoc(SqliteConnection db,SqliteTransaction tx,long uid,string domain,JsonObject doc,string now)
        =>Run(db,tx,"""
            INSERT INTO native_account_doc(account_id,domain,payload,updated_utc) VALUES(@p0,@p1,@p2,@p3)
            ON CONFLICT(account_id,domain) DO UPDATE SET payload=excluded.payload,updated_utc=excluded.updated_utc
            """,uid,domain,doc.ToJsonString(),now);
}
