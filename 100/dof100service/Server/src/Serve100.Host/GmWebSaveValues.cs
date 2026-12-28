using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Serve100.Game;

namespace Serve100.Host;

/// <summary>
/// 存档数值页：钱包积分、冒险团、命运的抉择、各活动文档的每一个数值，以及存档里所有属于该账号/角色的表。
/// 账号在线时在它的会话里提交并推送，离线直接写库。
/// </summary>
public sealed partial class GmWebService
{
    private sealed record SaveField(string Key,string Label,object? Value,string Type="int",long Min=0,long Max=int.MaxValue,object? Options=null);
    private sealed record SaveGroup(string Key,string Title,string Scope,string Note,List<SaveField> Fields);
    private sealed record SaveChange(string Key,JsonElement Value);

    private static readonly (string Column,string Label,long Max)[] WalletColumns=
    [
        ("mileage","商城积分",int.MaxValue),("cera","点券",int.MaxValue),("event_cera","欢乐代币",int.MaxValue),("cargo_gold","账号金库金币",uint.MaxValue),
        ("treasure_gauge","宝箱进度",uint.MaxValue),("unique_avatar_gauge","装扮合成进度",uint.MaxValue)
    ];
    // 佣兵旧文档并入 adventure_arad 后不再读取，不列出来。
    private static readonly (string Domain,string Title,string Topic,string Defaults)[] SaveDocs=
    [
        ("adventure_expedition","冒险团 · 荣誉、骁勇与远征","adventure","""{"Honor":0,"Valor":0,"ConsecutiveLoginDays":0}"""),
        ("adventure_arad","冒险团 · 硬币、佣兵与能力强化","adventure","""{"Normal":{"Tokens":0},"Traits":[0,0,0,0],"Capsules":0,"GoldRecruits":0,"FreeRecruit":false,"S9A1RubyBalance":0,"S9A1RubyPurchases":0}"""),
        ("s9a1_aiolite_mining","地下城采矿大亨","s9a1_aiolite_mining",""),
        ("wise_dnf_life","畅玩探索","wise_dnf_life",
            "{\"Level\":1,\"Exp\":0,\"WeeklyExpEarned\":0,\"Missions\":"+Ids(0,LocalWiseDnfLifeRules.Missions.Length,"{\"Progress\":0,\"ClaimedState\":0}")+"}"),
        ("spec_event","裂缝注视者","spec_event","{\"Progress\":"+Ids(1,LocalFissureWatcherRules.Missions.Length,"0")+"}"),
        ("weekly_mission","每周任务","weekly_mission","{\"Progress\":"+Ids(1,LocalWeeklyMissionRules.Missions.Length,"0")+"}"),
        ("return_system","回归活动与签到","return_system",""),
        ("period_connection","在线时长活动","period_connection","""{"OnlineSeconds":0,"SignedCount":0}"""),
        ("mileage_mission","商城积分累计","mileage","""{"MileageByCashshop":0,"DailyMileage":0}""")
    ];
    private static string Ids(int from,int count,string value)
        =>"{"+string.Join(',',Enumerable.Range(from,count).Select(i=>$"\"{i}\":{value}"))+"}";

    private static readonly Dictionary<string,string> SaveLabels=new(StringComparer.Ordinal)
    {
        ["TotalOre"]="晶炭（矿石）",["FurnaceCount"]="今日熔炉次数",["FactoryLevels"]="矿区工厂等级",["UnitLevels"]="采矿机器人等级",
        ["Progress"]="任务进度",["Claimed"]="已领奖",["Stored"]="第 1 矿区存量",["OtherStored"]="第 2–10 矿区存量",
        ["UnlockedAreas"]="已解锁矿区数",["BuffEnds"]="增益到期时间（Unix 秒）",["SpecialClaimed"]="今日已领特产",
        ["SpecialReady"]="可领特产",["SpecialDue"]="下次特产时间（Unix 秒）",["LastSettled"]="上次结算时间（Unix 秒）",["Day"]="日期序号",
        ["Honor"]="荣誉结晶",["Valor"]="骁勇结晶",["ValorRemainder"]="骁勇累计余数",["CountedExperience"]="骁勇已计经验",
        ["ConsecutiveLoginDays"]="连续登录天数",["LastLoginDay"]="最后登录日",["Month"]="限购月份",["Purchases"]="本月商店限购",
        ["Count"]="数量",["Template"]="物品编号",["Shop"]="商店",["BookSelections"]="角色收藏簿",["Dispatches"]="远征派遣",
        ["Rotation"]="远征区域属性",["RotationDay"]="属性日期",["Observed"]="更新时间",
        ["Normal"]="讨伐",["Tokens"]="冒险硬币",["LoginDay"]="登录日",["Traits"]="能力强化等级",["Capsules"]="佣兵胶囊",
        ["GoldRecruits"]="本周金币招募次数",["FreeRecruit"]="免费招募已用",["Roles"]="佣兵",["Parties"]="编队",
        ["S9A1RubyBalance"]="红宝石余额",["S9A1RubyMonth"]="红宝石限购月",["S9A1RubyPurchases"]="红宝石本月购买",["S9A1GoldWeek"]="金币招募周",
        ["Level"]="等级",["Exp"]="经验",["WeeklyExpEarned"]="本周已得经验",["LevelRewardClaimed"]="等级奖励已领",["Missions"]="任务",
        ["ClaimedState"]="领奖状态",["DailyDay"]="每日日期",["WeeklyWeek"]="每周日期",["DailyAccumulatedDay"]="累计计入日",["Week"]="周",
        ["Claimers"]="领奖角色",["PeriodIndex"]="回归期数",["UserType"]="回归资格",["StartedAtUtc"]="开始时间（Unix 秒）",
        ["ExpiresAtUtc"]="结束时间（Unix 秒）",["Extra"]="活动",["CoreWelcomeClaimed"]="欢迎礼已领",["EventAttendanceDays"]="签到天数",
        ["EventAttendanceClaimedMask"]="签到已领位",["EventAttendanceDayKey"]="签到日期",["OnlineSeconds"]="在线秒数",["ReachedMask"]="已达成位",
        ["ClaimedMask"]="已领取位",["SignedCount"]="签到次数",["CurrentPeriod"]="当前周期",["Edition"]="期数",["ObservedAt"]="更新时间",
        ["MileageByCashshop"]="累计获得积分",["DailyMileage"]="当日获得积分",["DailyMileageDay"]="当日日期",["Grades"]="已领档位",["Name"]="名字",
        ["Area"]="区域",["Attributes"]="属性",["Experience"]="经验",["ClaimedLevel"]="已领等级奖励",["ReadyAt"]="可再次出战时间（Unix 秒）",
        ["Regroups"]="重整次数",["Slot"]="队号",["Members"]="成员"
    };
    private static readonly string[] BlessingLabels=["力量/智力等基础祝福","祝福 2","祝福 3","祝福 4","祝福 5","祝福 6","祝福 7"];

    private static string Pointer(string path,string part)=>path+"/"+part.Replace("~","~0").Replace("/","~1");
    private static string SaveLabel(string domain,string path)
    {
        var parts=path.Split('/',StringSplitOptions.RemoveEmptyEntries);
        var words=new List<string>();
        for(int i=0;i<parts.Length;i++)
        {
            string part=parts[i];
            if(!int.TryParse(part,NumberStyles.None,CultureInfo.InvariantCulture,out int n)){words.Add(SaveLabels.GetValueOrDefault(part,part));continue;}
            string parent=parts[0];
            words.Add(domain=="s9a1_aiolite_mining"&&parent is "FactoryLevels" or "UnitLevels" or "BuffEnds" or "SpecialClaimed" or "SpecialReady" or "SpecialDue"&&i==1
                ?$"第 {n+1} 矿区":domain=="s9a1_aiolite_mining"&&parent=="OtherStored"?$"第 {n+2} 矿区"
                :domain=="s9a1_aiolite_mining"&&parent is "Progress" or "Claimed"?$"任务 {n+1}（目标 {LocalMiningState.Targets.ElementAtOrDefault(n)}）"
                :parent is "Progress" or "Missions"?$"任务 {n}":$"第 {n+1} 项");
        }
        return string.Join(" · ",words);
    }
    private static bool PackedBytes(string domain,string path)=>domain=="s9a1_aiolite_mining"
        &&(path.StartsWith("/UnitLevels/",StringComparison.Ordinal)||path is "/SpecialClaimed" or "/SpecialReady");
    private static bool HiddenLeaf(string domain,string path)
        =>path.StartsWith("/S9Online",StringComparison.Ordinal)||path is "/S9A1MercenaryMerged"||domain=="s9a1_aiolite_mining"&&path=="/Version";

    private static void Leaves(string domain,string path,JsonNode? node,List<SaveField> output)
    {
        if(HiddenLeaf(domain,path)||output.Count>=4000)return;
        switch(node)
        {
            case JsonObject map:foreach(var (name,child) in map)Leaves(domain,Pointer(path,name),child,output);break;
            case JsonArray list:for(int i=0;i<list.Count;i++)Leaves(domain,Pointer(path,i.ToString(CultureInfo.InvariantCulture)),list[i],output);break;
            case JsonValue value:
                string key=$"doc:{domain}:{path}",label=SaveLabel(domain,path);
                if(value.GetValueKind() is JsonValueKind.True or JsonValueKind.False)output.Add(new(key,label,value.GetValue<bool>(),"bool"));
                else if(value.GetValueKind()==JsonValueKind.Number)
                {
                    if(value.TryGetValue(out long n))
                    {
                        long max=domain=="s9a1_aiolite_mining"&&path.StartsWith("/FactoryLevels/",StringComparison.Ordinal)
                            ?(int.Parse(path[15..],CultureInfo.InvariantCulture)+1)*2:path=="/UnlockedAreas"?10:long.MaxValue>>11;
                        output.Add(new(key,label,n,"int",0,max));
                    }
                    else output.Add(new(key,label,value.GetValue<double>(),"real"));
                }
                else if(PackedBytes(domain,path)&&Convert.FromBase64String(value.GetValue<string>()) is var bytes)
                    for(int i=0;i<bytes.Length;i++)output.Add(new($"{key}/{i}",SaveLabel(domain,$"{path}/{i}"),(int)bytes[i],"int",0,path[1]=='U'?8:255));
                else output.Add(new(key,label,value.GetValue<string>(),"text"));
                break;
        }
    }

    // 展示时把没写过的任务和字段补成默认值；保存时只写改过的那一项。
    private static JsonObject MergeDefaults(JsonObject doc,JsonObject defaults)
    {
        foreach(var (key,value) in defaults)
            if(doc[key] is null)doc[key]=value?.DeepClone();
            else if(doc[key] is JsonObject child&&value is JsonObject other)MergeDefaults(child,other);
        return doc;
    }
    private static JsonObject SaveDefaults(string domain)
    {
        if(domain=="s9a1_aiolite_mining")return JsonSerializer.SerializeToNode(new LocalMiningState())!.AsObject();
        string text=SaveDocs.FirstOrDefault(row=>row.Domain==domain).Defaults??"";
        return text.Length==0?new():JsonNode.Parse(text)!.AsObject();
    }
    private static JsonNode? At(JsonNode? node,string part)=>node switch
    {
        JsonObject map=>map[part],
        JsonArray list=>int.TryParse(part,NumberStyles.None,CultureInfo.InvariantCulture,out int i)&&i<list.Count?list[i]:null,
        _=>null
    };

    private static JsonNode Typed(JsonElement input,JsonValue? old)
    {
        var kind=old?.GetValueKind()??input.ValueKind;
        if(kind is JsonValueKind.True or JsonValueKind.False)
            return input.ValueKind is JsonValueKind.True or JsonValueKind.False?JsonValue.Create(input.GetBoolean())
                :throw new InvalidDataException("开关值无效。");
        if(kind==JsonValueKind.String)return JsonValue.Create(input.GetString()??throw new InvalidDataException("文字值无效。"));
        if(input.ValueKind!=JsonValueKind.Number)throw new InvalidDataException("请输入数字。");
        if(input.TryGetInt64(out long n))return JsonValue.Create(n);
        return old is null||old.TryGetValue(out long _)?throw new InvalidDataException("该项只能是整数。"):JsonValue.Create(input.GetDouble());
    }

    private static void SetLeaf(string domain,JsonObject doc,string path,JsonElement input)
    {
        var defaults=SaveDefaults(domain);
        var parts=path.Split('/',StringSplitOptions.RemoveEmptyEntries).Select(p=>p.Replace("~1","/").Replace("~0","~")).ToArray();
        if(parts.Length==0||HiddenLeaf(domain,path))throw new InvalidDataException("数值路径无效，请重新读取。");
        JsonNode node=doc;JsonNode? sample=defaults;
        for(int i=0;i<parts.Length;i++)
        {
            string part=parts[i];
            var fallback=At(sample,part);
            var child=At(node,part);
            string here="/"+string.Join('/',parts.Take(i+1));
            if(i==parts.Length-2&&PackedBytes(domain,here))
            {
                // 采矿的机器人等级是打包字节，单独改其中一格。
                var bytes=Convert.FromBase64String((child??fallback)!.GetValue<string>());
                if(!int.TryParse(parts[^1],out int slot)||slot<0||slot>=bytes.Length||!input.TryGetByte(out byte level))
                    throw new InvalidDataException("机器人等级超出范围。");
                bytes[slot]=level;Put(node,part,JsonValue.Create(Convert.ToBase64String(bytes)));return;
            }
            if(i==parts.Length-1)
            {
                if(child is null&&fallback is null)throw new InvalidDataException("该项已不存在，请重新读取。");
                Put(node,part,Typed(input,(child??fallback) as JsonValue));return;
            }
            if(child is null)
            {
                child=fallback switch{JsonArray list=>list.DeepClone(),JsonObject=>new JsonObject(),_=>throw new InvalidDataException("该项已不存在，请重新读取。")};
                Put(node,part,child);
            }
            node=child;sample=fallback;
        }
        static void Put(JsonNode target,string part,JsonNode value)
        {
            if(target is JsonArray list)list[int.Parse(part,CultureInfo.InvariantCulture)]=value;
            else target.AsObject()[part]=value;
        }
    }

    private static object? Scalar(SqliteConnection db,SqliteTransaction tx,string sql,params object[] args)
    {
        using var cmd=Command(db,tx,sql,args);
        return cmd.ExecuteScalar() is {} value and not DBNull?value:null;
    }
    private static int Run(SqliteConnection db,SqliteTransaction tx,string sql,params object[] args)
    {
        using var cmd=Command(db,tx,sql,args);
        return cmd.ExecuteNonQuery();
    }

    private object ReadSaveValues(long local)
    {
        using var db=Open();using var tx=db.BeginTransaction(deferred:true);
        var who=Identify(db,tx,local);
        var groups=new List<SaveGroup>();
        var wallet=new List<SaveField>();
        foreach(var (column,label,max) in WalletColumns)
            wallet.Add(new("wallet:"+column,label,Scalar(db,tx,$"SELECT {column} FROM s9a1_local_entry_accounts WHERE account=@p0",who.Account)??0L,"int",0,max));
        wallet.Add(new("character:gold","角色金币",Scalar(db,tx,"SELECT gold FROM s9a1_local_entry_characters WHERE id=@p0",local)??0L));
        wallet.Add(new("character:coin","复活币",Scalar(db,tx,"SELECT coin FROM s9a1_local_entry_characters WHERE id=@p0",local)??0L));
        groups.Add(new("wallet","货币与商城积分","账号","积分充值直接改这里，保存后商城立即显示。",wallet));

        long experience=Scalar(db,tx,"SELECT experience FROM native_adventure_account WHERE account_id=@p0",who.Uid) as long? ??0;
        groups.Add(new("adventure","冒险团 · 名称与等级","账号","改等级会把总经验设为该级起点；同时改经验时以经验为准。",
        [
            new("adventure:name","冒险团名称",Scalar(db,tx,"SELECT name FROM native_adventure_account WHERE account_id=@p0",who.Uid) as string??"","text",0,16),
            new("adventure:level","冒险团等级",LocalAdventureProfile.LevelStarts.Count(n=>n<=experience),"int",1,LocalAdventureProfile.LevelStarts.Length),
            new("adventure:experience","冒险团总经验",experience,"int",0,1_000_000_000_000),
            new("adventure:created","创建日期（年月日）",Scalar(db,tx,"SELECT created FROM native_adventure_account WHERE account_id=@p0",who.Uid)??0L,"int",0,99991231),
            new("adventure:capsule","成长胶囊累计经验",Scalar(db,tx,"SELECT experience FROM native_adventure_growth_capsule WHERE account_id=@p0",who.Uid)??0L,"int",0,1169149500)
        ]));

        if(fates?.Definition is {} definition)
        {
            var saved=JsonNode.Parse((string)Scalar(db,tx,"SELECT gameplay_json FROM s9a1_local_entry_characters WHERE id=@p0",local)!)!["Fate"];
            var fate=saved is null?LocalFateProfile.Empty:saved.Deserialize<LocalFateProfile>()??LocalFateProfile.Empty;
            var fields=new List<SaveField>{new("fate:ArchangelPoints","大天使的庇佑 SP",fate.ArchangelPoints,"int",0,definition.PointLimit)};
            for(int i=0;i<7;i++)fields.Add(new($"fate:Blessings/{i}",$"祝福 {i+1}（每级 {definition.Blessings[i].Cost} SP）",fate.Blessings[i],"int",0,definition.Blessings[i].Maximum));
            for(int i=0;i<7;i++)fields.Add(new($"fate:Sins/{i}",$"原罪 {i+1}（每级 {definition.Sins[i].Cost} SP）",fate.Sins[i],"int",0,definition.Sins[i].Maximum));
            fields.Add(new("fate:FullClears","五阶段通关次数",fate.FullClears));
            fields.Add(new("fate:StoryCount","剧情观看次数",fate.StoryCount,"int",0,definition.StoryCapacity));
            fields.Add(new("fate:StoryWeek","剧情已看周（年月日，空=本周可看）",fate.StoryWeek,"text",0,8));
            var options=new[]{new{value=0,label="（空）"}}.Concat(definition.Collection.Select(row=>
                new{value=row.EffectId,label=$"{NamesAsync().GetAwaiter().GetResult().GetValueOrDefault((int)row.Template.TemplateId,"物品 "+row.Template.TemplateId)}（{row.EffectId}）"})).ToArray();
            for(int i=0;i<3;i++)fields.Add(new($"fate:EquippedEffects/{i}",$"特殊装备栏 {i+1}",fate.EquippedEffects[i],"select",0,int.MaxValue,options));
            groups.Add(new("fate","命运的抉择 · 我的信息","角色",
                $"祝福花费不能超过大天使 SP；原罪总花费上限 {definition.SinPointLimit}，未通关五阶段时会自动补 1 次通关。",fields));
        }

        foreach(var (domain,title,_,_) in SaveDocs)
        {
            string? raw=Scalar(db,tx,"SELECT payload FROM native_account_doc WHERE account_id=@p0 AND domain=@p1",who.Uid,domain) as string;
            var fields=new List<SaveField>();
            var doc=domain is AradDoc or ExpeditionDoc?AdventureDoc(db,tx,who.Uid,domain):JsonNode.Parse(raw??"{}")!.AsObject();
            Leaves(domain,"",MergeDefaults(doc,SaveDefaults(domain)),fields);
            if(domain is AradDoc or ExpeditionDoc)fields=AdventureFields(domain,doc,fields);
            if(fields.Count!=0)groups.Add(new("doc:"+domain,title,"账号",raw is null?"该账号还没有这项记录，保存后创建。":"",fields));
            if(domain==AradDoc)groups.AddRange(AdventureGroups(db,tx,who));
        }
        using(var others=Command(db,tx,"SELECT domain,payload FROM native_account_doc WHERE account_id=@p0 ORDER BY domain",who.Uid))
        using(var reader=others.ExecuteReader())
            while(reader.Read())
            {
                string domain=reader.GetString(0);
                if(domain=="adventure_mercenary"||SaveDocs.Any(row=>row.Domain==domain)||JsonNode.Parse(reader.GetString(1)) is not JsonObject doc)continue;
                var fields=new List<SaveField>();Leaves(domain,"",doc,fields);
                if(fields.Count!=0)groups.Add(new("doc:"+domain,"其他记录 · "+domain,"账号","",fields));
            }
        return new{characterId=local,accountId=who.Uid,account=who.Account,online=who.Active,groups,
            tables=SaveTables(db,tx,who).Select(row=>new{name=row.Name,rows=row.Rows})};
    }

    private static readonly Dictionary<string,long> NoValues=[];
    private void ApplySaveChanges(SqliteConnection db,SqliteTransaction tx,Identity who,SaveChange[] changes)
    {
        string now=DateTimeOffset.UtcNow.ToString("O",CultureInfo.InvariantCulture);
        foreach(var change in changes.Where(c=>c.Key.StartsWith("adventure:",StringComparison.Ordinal))
            .OrderBy(c=>c.Key=="adventure:level"?0:1))
        {
            Run(db,tx,"INSERT INTO native_adventure_account(account_id) VALUES(@p0) ON CONFLICT DO NOTHING",who.Uid);
            string field=change.Key[10..];
            if(field=="name")
            {
                string name=AdventureName(change.Value.GetString());
                if(Scalar(db,tx,"SELECT 1 FROM native_adventure_account WHERE name=@p0 COLLATE NOCASE AND account_id<>@p1",name,who.Uid)!=null)
                    throw new InvalidDataException("该冒险团名称已被其他账号使用。");
                Run(db,tx,"UPDATE native_adventure_account SET name=@p1,created=CASE WHEN created>0 THEN created ELSE @p2 END WHERE account_id=@p0",
                    who.Uid,name,LocalAdventureName.Today(DateTimeOffset.UtcNow));
                continue;
            }
            long value=Whole(change,0,field switch{"level"=>LocalAdventureProfile.LevelStarts.Length,"created"=>99991231,"capsule"=>1169149500,_=>1_000_000_000_000});
            if(field=="capsule")
                Run(db,tx,"""
                    INSERT INTO native_adventure_growth_capsule(account_id,experience) VALUES(@p0,@p1)
                    ON CONFLICT(account_id) DO UPDATE SET experience=excluded.experience
                    """,who.Uid,value);
            else if(field=="created")Run(db,tx,"UPDATE native_adventure_account SET created=@p1 WHERE account_id=@p0",who.Uid,value);
            else if(field is "level" or "experience")
                Run(db,tx,"UPDATE native_adventure_account SET experience=@p1 WHERE account_id=@p0",who.Uid,
                    field=="level"?LocalAdventureProfile.LevelStarts[(int)Math.Max(1,value)-1]:value);
            else throw new InvalidDataException("未知的冒险团数值。");
        }
        foreach(var group in changes.Where(c=>c.Key.StartsWith("doc:",StringComparison.Ordinal)).GroupBy(c=>c.Key.Split(':',3)[1]))
        {
            string domain=group.Key;
            string? raw=Scalar(db,tx,"SELECT payload FROM native_account_doc WHERE account_id=@p0 AND domain=@p1",who.Uid,domain) as string;
            if(raw is null&&SaveDocs.All(row=>row.Domain!=domain))throw new InvalidDataException("该记录已不存在，请重新读取。");
            var doc=domain is AradDoc or ExpeditionDoc?AdventureDoc(db,tx,who.Uid,domain):JsonNode.Parse(raw??"{}")!.AsObject();
            if(domain=="s9a1_aiolite_mining"&&raw is null)doc=SaveDefaults(domain);
            foreach(var change in group)
            {
                string path=change.Key.Split(':',3)[2];
                if(AdventureHidden(domain,path))throw new InvalidDataException("该项不能单独修改，请重新读取页面。");
                if(domain is AradDoc or ExpeditionDoc&&change.Value.ValueKind==JsonValueKind.Number)Whole(change,0,AdventureMaximum(domain,path));
                SetLeaf(domain,doc,path,change.Value);
                if(domain=="period_connection"&&path=="/OnlineSeconds")store!.RebaseOnlineTime(doc);
            }
            if(domain=="s9a1_aiolite_mining")CheckMining(doc);
            WriteDoc(db,tx,who.Uid,domain,doc,now);
        }
        ApplyAdventureGroups(db,tx,who,changes,now);
    }

    private static void CheckMining(JsonObject doc)
    {
        // 版本号加一，让正在进行的采矿操作不会用旧数据覆盖这次修改。
        doc["Version"]=(doc["Version"]?.GetValue<int>()??0)+1;
        LocalMiningState state;
        try
        {
            state=doc.Deserialize<LocalMiningState>()!;
            if(state.TotalOre<0||state.Progress.Any(n=>n<0)||state.UnitLevels.Any(row=>row.Any(level=>level>8)))
                throw new InvalidDataException("采矿数值超出范围。");
            state.Settle(DateTimeOffset.UtcNow);
        }
        catch(JsonException){throw new InvalidDataException("采矿数值超出范围。");}
    }

    private void ApplyLocalChanges(SqliteConnection db,SqliteTransaction tx,Identity who,long local,SaveChange[] changes)
    {
        bool account=false,character=false;
        foreach(var change in changes)
        {
            if(change.Key.StartsWith("wallet:",StringComparison.Ordinal))
            {
                var row=WalletColumns.Single(x=>x.Column==change.Key[7..]);
                Run(db,tx,$"UPDATE s9a1_local_entry_accounts SET {row.Column}=@p1 WHERE account=@p0",who.Account,Whole(change,0,row.Max));
                account=true;
            }
            else if(change.Key is "character:gold" or "character:coin")
            {
                Run(db,tx,$"UPDATE s9a1_local_entry_characters SET {change.Key[10..]}=@p1 WHERE id=@p0",local,Whole(change,0,int.MaxValue));
                character=true;
            }
        }
        var fateChanges=changes.Where(c=>c.Key.StartsWith("fate:",StringComparison.Ordinal)).ToArray();
        if(fateChanges.Length!=0)
        {
            var definition=fates?.Definition??throw new InvalidDataException("本服没有加载命运的抉择活动资料。");
            var gameplay=JsonNode.Parse((string)Scalar(db,tx,"SELECT gameplay_json FROM s9a1_local_entry_characters WHERE id=@p0",local)!)!.AsObject();
            var fate=(gameplay["Fate"]??JsonSerializer.SerializeToNode(LocalFateProfile.Empty))!.DeepClone().AsObject();
            foreach(var change in fateChanges)
            {
                var parts=change.Key[5..].Split('/');
                if(parts[0]=="StoryWeek"){fate["StoryWeek"]=change.Value.GetString()??"";continue;}
                long value=Whole(change,0,int.MaxValue);
                if(parts.Length==1&&parts[0] is "ArchangelPoints" or "FullClears" or "StoryCount")fate[parts[0]]=value;
                else if(parts.Length==2&&parts[0] is "Blessings" or "Sins" or "EquippedEffects"&&fate[parts[0]] is JsonArray list
                    &&int.TryParse(parts[1],NumberStyles.None,CultureInfo.InvariantCulture,out int index)&&index<list.Count)list[index]=value;
                else throw new InvalidDataException("未知的活动副本数值。");
            }
            var profile=fate.Deserialize<LocalFateProfile>()!;
            if(profile.FullClears==0&&profile.Sins.Any(n=>n!=0)){fate["FullClears"]=1;profile=profile with {FullClears=1};}
            long spent=profile.Blessings.Select((n,i)=>(long)n*definition.Blessings[i].Cost).Sum(),sins=profile.Sins.Select((n,i)=>(long)n*definition.Sins[i].Cost).Sum();
            if(spent>profile.ArchangelPoints)throw new InvalidDataException($"祝福共需 {spent} SP，超过大天使的庇佑 SP {profile.ArchangelPoints}，请先提高 SP。");
            if(sins>definition.SinPointLimit)throw new InvalidDataException($"原罪共需 {sins} SP，超过上限 {definition.SinPointLimit}。");
            try{LocalFateRules.ValidateProfile(profile,definition);}
            catch(InvalidDataException){throw new InvalidDataException("活动副本数值超出范围，或同一特殊装备放进了多个栏位。");}
            gameplay["Fate"]=fate;
            Run(db,tx,"UPDATE s9a1_local_entry_characters SET gameplay_json=@p1 WHERE id=@p0",local,gameplay.ToJsonString());
            character=true;
        }
        if(account)Run(db,tx,"UPDATE s9a1_local_entry_accounts SET asset_revision=asset_revision+1 WHERE account=@p0",who.Account);
        if(character)Run(db,tx,"UPDATE s9a1_local_entry_characters SET revision=revision+1 WHERE id=@p0",local);
    }

    private static string AdventureName(string? name)
    {
        if(name is null||!LocalAdventureName.Valid(name))
            throw new InvalidDataException("冒险团名称须为 1–16 字节（汉字占 2 字节），不能含控制符。");
        return name;
    }
    private static long Whole(SaveChange change,long min,long max)
        =>change.Value.ValueKind==JsonValueKind.Number&&change.Value.TryGetInt64(out long value)&&value>=min&&value<=max
            ?value:throw new InvalidDataException($"数值须为 {min}–{max} 的整数。");

    /// <summary>执行一次改库：目标账号在线就在线改并推送，否则离线写。返回提示和是否已推送。</summary>
    private async Task<(T Result,bool Live,bool Shown)> EditSaveAsync<T>(string? account,Func<SqliteConnection,SqliteTransaction,T> apply,
        Action<SqliteConnection,SqliteTransaction>? local,IReadOnlySet<string> topics,CancellationToken token,
        Func<SessionSnapshot,string?>? busy=null,long target=0) where T:class
    {
        var premiumSkills=topics.Contains("premium")?skillCatalog:null;
        if(account!=null&&await operators.EditLiveAsync(account,store!,(db,tx)=>apply(db,tx),local,token,busy,premiumSkills,topics) is {} live)
        {
            bool active=live.Account.Selected is {} selected&&(target==0||selected.Id==target);
            return ((T)live.Result!,active,active&&await operators.ProjectLiveEditAsync(live,topics,quests,fates,store!,AdventureRules));
        }
        return (await store!.EditOfflinePlayersAsync(apply,token,account,local,premiumSkills),false,false);
    }

    private async Task<IResult> SaveValues(long id,HttpContext context,CancellationToken token)=>await SaveGuard(id,async who=>
    {
        if(await ReadJsonAsync(context,token) is not {} body||!TryGet(body,"changes",out var list)||list.ValueKind!=JsonValueKind.Array
            ||list.GetArrayLength() is 0 or >2000)return Error("没有需要保存的改动。");
        var changes=list.EnumerateArray().Select(row=>new SaveChange(Text(row,"key")??"",
            TryGet(row,"value",out var value)?value:throw new InvalidDataException("改动缺少数值。"))).DistinctBy(row=>row.Key).ToArray();
        if(changes.Any(c=>!(c.Key.StartsWith("adventure:")||c.Key.StartsWith("doc:")||c.Key.StartsWith("fate:")||c.Key.StartsWith("mercenary:")||c.Key.StartsWith("shop:")
            ||WalletColumns.Any(w=>c.Key=="wallet:"+w.Column)||c.Key is "character:gold" or "character:coin")))
            return Error("包含未知的数值项，请重新读取页面。");
        var topics=new HashSet<string>(StringComparer.Ordinal);
        foreach(var change in changes)
            topics.Add(change.Key=="wallet:mileage"?"mileage":change.Key.Split(':')[0] switch
            {
                "wallet" or "character"=>"wallet","fate"=>"fate","adventure" or "mercenary" or "shop"=>"adventure",
                _=>SaveDocs.FirstOrDefault(row=>row.Domain==change.Key.Split(':',3)[1]).Topic??""
            });
        bool local=changes.Any(c=>c.Key.Split(':')[0] is "wallet" or "character" or "fate");
        var (_,live,shown)=await EditSaveAsync(who.Account,(db,tx)=>{ApplySaveChanges(db,tx,who,changes);return "ok";},
            local?(db,tx)=>ApplyLocalChanges(db,tx,who,id,changes):null,topics,token,
            target:changes.All(c=>c.Key.Split(':')[0] is "character" or "fate")?id:0);
        return JsonResult(new{success=true,live,message=SavedText(changes.Length,live,shown)});
    });
    private static string SavedText(int count,bool live,bool shown)=>$"已保存 {count} 项。"+(!live?"进入角色时将读取最新存档。"
        :shown?"在线状态已同步。":"存档已更新，游戏画面未确认刷新，请先核对当前状态。");

    private async Task<IResult> SaveGuard(long id,Func<Identity,Task<IResult>> action)
    {
        if(!NativeEditing)return Error(UnsupportedOperation,501,true);
        try
        {
            Identity who;
            using(var db=Open())using(var tx=db.BeginTransaction(deferred:true))who=Identify(db,tx,id);
            return await action(who);
        }
        catch(InvalidDataException error){return Error(error.Message,409);}
        catch(Exception error) when(error is not OperationCanceledException)
        {
            log.LogWarning(error,"GmWebSaveValuesFailed {Character}",id);
            return Error("存档或数值不兼容，改动没有保存："+error.Message,409);
        }
    }

    // ---- 全部存档表 ----
    private sealed record SaveTable(string Name,string Owner,long Id,long Rows);
    private static List<(string Name,string Type,bool NotNull,int Key)> Columns(SqliteConnection db,SqliteTransaction tx,string table)
    {
        var result=new List<(string,string,bool,int)>();
        using var cmd=Command(db,tx,"SELECT name,type,\"notnull\",pk FROM pragma_table_info(@p0)",table);
        using var reader=cmd.ExecuteReader();
        while(reader.Read())result.Add((reader.GetString(0),reader.GetString(1).ToUpperInvariant(),reader.GetInt64(2)!=0,reader.GetInt32(3)));
        return result;
    }
    private static List<SaveTable> SaveTables(SqliteConnection db,SqliteTransaction tx,Identity who)
    {
        var names=new List<string>();
        using(var cmd=Command(db,tx,"SELECT name FROM sqlite_schema WHERE type='table' AND name GLOB 'native_*' ORDER BY name"))
        using(var reader=cmd.ExecuteReader())while(reader.Read())names.Add(reader.GetString(0));
        var result=new List<SaveTable>();
        foreach(string name in names)
        {
            var columns=Columns(db,tx,name);
            // 同时有两列时按角色归属；native_item_daily 的 holder 随 scope 变化，按账号列。
            string? owner=name=="native_item_daily"?"account_id":columns.Any(c=>c.Name=="character_id")?"character_id":columns.Any(c=>c.Name=="account_id")?"account_id":null;
            if(owner is null)continue;
            long id=owner=="character_id"?who.Cid:who.Uid;
            result.Add(new(name,owner,id,(long)Scalar(db,tx,$"SELECT count(*) FROM \"{name}\" WHERE {owner}=@p0",id)!));
        }
        return result;
    }

    private IResult ReadSaveTable(long id,string name)
    {
        using var db=Open();using var tx=db.BeginTransaction(deferred:true);
        var who=Identify(db,tx,id);
        if(SaveTables(db,tx,who).FirstOrDefault(row=>row.Name==name) is not {} table)return NotFound();
        var columns=Columns(db,tx,name);
        var rows=new List<object>();
        using var cmd=Command(db,tx,$"SELECT rowid,{string.Join(',',columns.Select(c=>$"\"{c.Name}\""))} FROM \"{name}\" WHERE {table.Owner}=@p0 ORDER BY rowid LIMIT 500",table.Id);
        using var reader=cmd.ExecuteReader();
        while(reader.Read())
            rows.Add(new{id=reader.GetInt64(0).ToString(CultureInfo.InvariantCulture),cells=Enumerable.Range(1,columns.Count).Select(i=>reader.IsDBNull(i)?null
                :reader.GetValue(i) is byte[] bytes?"hex:"+Convert.ToHexString(bytes):Convert.ToString(reader.GetValue(i),CultureInfo.InvariantCulture)).ToArray()});
        return JsonResult(new{table=name,owner=table.Owner,total=table.Rows,rows,
            columns=columns.Select(c=>new{name=c.Name,type=c.Type,required=c.NotNull||c.Key>0,locked=c.Name==table.Owner})});
    }

    private static object Cell(string type,JsonElement value)
    {
        if(value.ValueKind==JsonValueKind.Null)return DBNull.Value;
        string text=value.ValueKind==JsonValueKind.String?value.GetString()!:value.GetRawText();
        if(text.StartsWith("hex:",StringComparison.Ordinal))return Convert.FromHexString(text[4..]);
        if(type.Contains("INT",StringComparison.Ordinal))
            return long.TryParse(text,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out long n)?n:throw new InvalidDataException("该列只能填整数。");
        if(type.Contains("REAL",StringComparison.Ordinal))
            return double.TryParse(text,NumberStyles.Float,CultureInfo.InvariantCulture,out double d)?d:throw new InvalidDataException("该列只能填数字。");
        return type.Contains("BLOB",StringComparison.Ordinal)?throw new InvalidDataException("二进制列请以 hex: 开头填写。"):text;
    }

    private async Task<IResult> EditSaveTable(long id,HttpContext context,CancellationToken token)=>await SaveGuard(id,async who=>
    {
        if(await ReadJsonAsync(context,token) is not {} body||Text(body,"table") is not {} name||Text(body,"action") is not ("insert" or "update" or "delete") )
            return Error("请求格式不正确。");
        string action=Text(body,"action")!;
        long rowId=0;
        if(action!="insert"&&!long.TryParse(Text(body,"row"),NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out rowId))return Error("请选择要修改的行。");
        var (_,live,shown)=await EditSaveAsync(who.Account,(db,tx)=>
        {
            var table=SaveTables(db,tx,who).FirstOrDefault(row=>row.Name==name)??throw new InvalidDataException("该存档表不存在。");
            if(action=="delete")
            {
                if(Run(db,tx,$"DELETE FROM \"{name}\" WHERE rowid=@p0 AND {table.Owner}=@p1",rowId,table.Id)!=1)throw new InvalidDataException("该行已不存在，请重新读取。");
                return "ok";
            }
            if(!TryGet(body,"values",out var input)||input.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("没有填写任何列。");
            var columns=Columns(db,tx,name).ToDictionary(c=>c.Name);
            var values=input.EnumerateObject().Where(p=>p.Name!=table.Owner)
                .Select(p=>(p.Name,Value:Cell(columns.TryGetValue(p.Name,out var c)?c.Type:throw new InvalidDataException("未知列。"),p.Value))).ToArray();
            if(values.Length==0)throw new InvalidDataException("没有填写任何列。");
            foreach(var (column,value) in values)
                if(column is "payload" or "state_json"&&value is string text)using(JsonDocument.Parse(text)){}
            object[] args=[rowId,table.Id,..values.Select(v=>v.Value)];
            int changed=action=="update"
                ?Run(db,tx,$"UPDATE \"{name}\" SET {string.Join(',',values.Select((v,i)=>$"\"{v.Name}\"=@p{i+2}"))} WHERE rowid=@p0 AND {table.Owner}=@p1",args)
                :Run(db,tx,$"INSERT INTO \"{name}\"(\"{table.Owner}\",{string.Join(',',values.Select(v=>$"\"{v.Name}\""))}) VALUES(@p1,{string.Join(',',values.Select((_,i)=>$"@p{i+2}"))})",args);
            if(changed!=1)throw new InvalidDataException("该行已不存在，请重新读取。");
            return "ok";
        },null,name.StartsWith("native_adventure",StringComparison.Ordinal)?new HashSet<string>{"adventure"}
            :name=="native_black_diamond"?new HashSet<string>{"premium"}
            :name=="native_talisman_instance"?new HashSet<string>{"talisman"}
            :name is "native_weiyang_instance" or "native_weiyang_compass"?new HashSet<string>{"weiyang"}
            :name=="native_account_doc"?SaveDocs.Select(row=>row.Topic).ToHashSet():new HashSet<string>(),token);
        return JsonResult(new{success=true,live,message=SavedText(1,live,shown)});
    });
}
