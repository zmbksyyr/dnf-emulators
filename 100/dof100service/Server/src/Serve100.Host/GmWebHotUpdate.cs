using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Host;

/// <summary>GM 数值热更新：出售价、强化/增幅成功率、角色史诗掉率、智慧引导概率、圣者遗物箱奖励。</summary>
public sealed partial class GmWebService
{
    public LocalPvfAncientHeroLuckyBoxCatalog? LuckyBoxes { get; init; }

    private void MapHotUpdate(WebApplication web)
    {
        web.MapGet("/api/hot-update",()=>HotGuardAsync(()=>Task.FromResult(HotReadState())));
        web.MapGet("/api/hot-update/lucky-box/catalog",()=>HotGuardAsync(HotLuckyBoxCatalogAsync));

        web.MapPost("/api/hot-update/sell",(HttpContext context,CancellationToken token)=>HotMutate(context,token,(db,tx,body)=>
        {
            var (scopeType,scopeId)=HotScoped(body);
            uint item=HotUInt(body,"itemId",1);
            long gold=HotLong(body,"sellGold",0,uint.MaxValue);
            LocalHotUpdateStore.SetSell(db,tx,scopeType,scopeId,item,gold);
            return ($"物品 #{item} 的出售价已设为 {gold} 金币（作用域：{HotScopeLabel(scopeType,scopeId)}）。",1);
        }));
        web.MapPost("/api/hot-update/sell/clear",(HttpContext context,CancellationToken token)=>HotMutate(context,token,(db,tx,body)=>
        {
            uint item=TryGet(body,"itemId",out _)?HotUInt(body,"itemId",0):0;
            var scope=HotOptionalScope(body);
            if(scope is null)
            {
                LocalHotUpdateStore.ClearSell(db,tx,null,null,0);
                return ("已清空全部物品出售价覆盖。",0);
            }
            var (scopeType,scopeId)=scope.Value;
            LocalHotUpdateStore.ClearSell(db,tx,scopeType,scopeId,item);
            return (item==0?$"已清空{HotScopeLabel(scopeType,scopeId)}的物品出售价覆盖。":$"已删除{HotScopeLabel(scopeType,scopeId)}物品 #{item} 的出售价覆盖。",item==0?0:1);
        }));

        web.MapPost("/api/hot-update/upgrade",(HttpContext context,CancellationToken token)=>HotMutate(context,token,(db,tx,body)=>
        {
            var (scopeType,scopeId)=HotScoped(body);
            string mode=LocalHotUpdateRules.NormalizeUpgradeMode(HotText(body,"mode"));
            int level=(int)HotLong(body,"level",1,100);
            int weight=(int)HotLong(body,"successWeight",0,LocalHotUpdateRules.UpgradeSuccessBase);
            LocalHotUpdateStore.SetUpgrade(db,tx,scopeType,scopeId,mode,level,weight);
            return ($"{(mode=="reinforce"?"强化":"增幅")} +{level} 的成功率已设为 {(weight/1000d).ToString("0.###",CultureInfo.InvariantCulture)}%（作用域：{HotScopeLabel(scopeType,scopeId)}）。",1);
        }));
        web.MapPost("/api/hot-update/upgrade/clear",(HttpContext context,CancellationToken token)=>HotMutate(context,token,(db,tx,body)=>
        {
            string? mode=null;int level=0;
            if(Text(body,"mode") is {Length:>0} rawMode)mode=LocalHotUpdateRules.NormalizeUpgradeMode(rawMode);
            if(TryGet(body,"level",out _))level=(int)HotLong(body,"level",0,100);
            var scope=HotOptionalScope(body);
            if(scope is null)
            {
                LocalHotUpdateStore.ClearUpgrade(db,tx,null,null,null,0);
                return ("已清空全部强化/增幅成功率覆盖。",0);
            }
            var (scopeType,scopeId)=scope.Value;
            LocalHotUpdateStore.ClearUpgrade(db,tx,scopeType,scopeId,mode,level);
            string what=mode is null?"强化/增幅成功率":(mode=="reinforce"?"强化":"增幅")+(level<1?"成功率":" +"+level+" 成功率");
            return ($"已清除{HotScopeLabel(scopeType,scopeId)}的{what}覆盖。",1);
        }));

        web.MapPost("/api/hot-update/epic",(HttpContext context,CancellationToken token)=>HotMutate(context,token,(db,tx,body)=>
        {
            ushort characterId=(ushort)HotLong(body,"characterId",1,ushort.MaxValue);
            double multiplier=LocalHotUpdateRules.NormalizeEpicMultiplier(HotDouble(body,"multiplier"));
            LocalHotUpdateStore.SetEpic(db,tx,characterId,multiplier);
            return ($"角色 #{characterId} 的史诗掉率倍率已设为 {multiplier.ToString("0.####",CultureInfo.InvariantCulture)}×。",1);
        }));
        web.MapPost("/api/hot-update/epic/clear",(HttpContext context,CancellationToken token)=>HotMutate(context,token,(db,tx,body)=>
        {
            ushort characterId=TryGet(body,"characterId",out _)?(ushort)HotLong(body,"characterId",0,ushort.MaxValue):(ushort)0;
            LocalHotUpdateStore.ClearEpic(db,tx,characterId);
            return (characterId==0?"已清空全部角色史诗掉率覆盖。":$"已删除角色 #{characterId} 的史诗掉率覆盖。",characterId==0?0:1);
        }));

        web.MapPost("/api/hot-update/wisdom-rates",(HttpContext context,CancellationToken token)=>HotMutate(context,token,(db,tx,body)=>
        {
            var (scopeType,scopeId)=HotWisdomScope(body);
            if(scopeType=="character"&&(!long.TryParse(scopeId,NumberStyles.None,CultureInfo.InvariantCulture,out long id)||id is <1 or >ushort.MaxValue))
                throw new InvalidDataException("角色作用域的编号须为有效角色 ID。");
            var rates=HotWisdomRates(body);
            string encoded=JsonSerializer.Serialize(rates.ToArray());
            LocalHotUpdateStore.SetWisdomRates(db,tx,scopeType,scopeId,encoded);
            return ($"智慧引导概率已保存（作用域：{HotScopeLabel(scopeType,scopeId)}）。",1);
        }));
        web.MapPost("/api/hot-update/wisdom-rates/clear",(HttpContext context,CancellationToken token)=>HotMutate(context,token,(db,tx,body)=>
        {
            string? scopeType=Text(body,"scopeType")?.Trim().ToLowerInvariant();
            string? scopeId=Text(body,"scopeId")?.Trim();
            if(string.IsNullOrEmpty(scopeType)&&string.IsNullOrEmpty(scopeId))
                LocalHotUpdateStore.ClearWisdomRates(db,tx,null,null);
            else
            {
                if(scopeType is null)throw new InvalidDataException("需要作用域 scopeType。");
                if(scopeType is not ("global" or "account" or "character"))throw new InvalidDataException("作用域只能是 global / account / character。");
                LocalHotUpdateStore.ClearWisdomRates(db,tx,scopeType,scopeId??"");
            }
            return ("已清除指定的智慧引导概率覆盖。",1);
        }));

        web.MapPost("/api/hot-update/lucky-box",(HttpContext context,CancellationToken token)=>HotMutate(context,token,(db,tx,body)=>
        {
            if(LuckyBoxes is null)throw new InvalidDataException("圣者遗物箱资源不可用，无法保存奖励覆盖。");
            var (scopeType,scopeId)=HotScoped(body);
            uint boxId=HotUInt(body,"boxItemId",1);
            if(!LuckyBoxes.Definitions.ContainsKey(boxId))
                throw new InvalidDataException($"物品 #{boxId} 不是已准备的圣者遗物箱。");
            if(!TryGet(body,"pools",out var poolArray)||poolArray.ValueKind!=JsonValueKind.Array)
                throw new InvalidDataException("需要奖池数组 pools（B/A/S/SS 级与限定奖励共 5 个奖池）。");
            var pools=new Dictionary<int,List<LocalHotLuckyBoxEntry>>();
            foreach(var poolNode in poolArray.EnumerateArray())
            {
                if(poolNode.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("奖池格式不正确。");
                int pool=(int)HotLong(poolNode,"pool",1,LocalHotUpdateRules.LuckyBoxPoolCount);
                if(pools.ContainsKey(pool))throw new InvalidDataException($"奖池 {pool} 重复提交。");
                if(!TryGet(poolNode,"entries",out var entryArray)||entryArray.ValueKind!=JsonValueKind.Array)
                    throw new InvalidDataException($"奖池 {pool} 缺少道具数组 entries。");
                var entries=new List<LocalHotLuckyBoxEntry>();
                foreach(var row in entryArray.EnumerateArray())
                {
                    if(row.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("奖励道具格式不正确。");
                    uint itemId=HotUInt(row,"itemId",1);
                    long count=HotLong(row,"count",1,1_000_000);
                    long weight=HotLong(row,"weight",0,100_000);
                    entries.Add(new(itemId,(uint)count,(uint)weight));
                }
                if(entries.Count is <1 or >512)throw new InvalidDataException($"奖池 {pool} 需要 1 至 512 条道具。");
                pools[pool]=entries;
            }
            for(int pool=1;pool<=LocalHotUpdateRules.LuckyBoxPoolCount;pool++)
                if(!pools.ContainsKey(pool))throw new InvalidDataException("需要同时提交 B级、A级、S级、SS级与限定奖励五个奖池。");
            foreach(int pool in Enumerable.Range(1,LocalHotUpdateRules.LuckyBoxPoolCount))
            {
                long total=pools[pool].Sum(entry=>entry.Weight);
                if(total!=100_000)throw new InvalidDataException($"{HotLuckyPoolLabel(pool)}池内道具概率合计须为 100%（当前 {(total/1000d).ToString("0.###",CultureInfo.InvariantCulture)}%）。");
            }
            if(!TryGet(body,"grades",out var gradeArray)||gradeArray.ValueKind!=JsonValueKind.Array||gradeArray.GetArrayLength()!=4)
                throw new InvalidDataException("需要奖池概率数组 grades（依次为 B、A、S、SS 级百分比权重，合计 100000）。");
            var gradeWeights=new uint[4];int gradeIndex=0;
            foreach(var cell in gradeArray.EnumerateArray())
            {
                if(cell.ValueKind!=JsonValueKind.Number||!cell.TryGetInt64(out long gradeWeight)||gradeWeight<0||gradeWeight>100_000)
                    throw new InvalidDataException("奖池概率 grades 每项须为 0 至 100000 的整数权重。");
                gradeWeights[gradeIndex++]=(uint)gradeWeight;
            }
            long gradeSum=gradeWeights.Sum(x=>(long)x);
            if(gradeSum!=100_000)
                throw new InvalidDataException($"B/A/S/SS 级奖池概率合计须为 100%（当前 {(gradeSum/1000d).ToString("0.###",CultureInfo.InvariantCulture)}%）。");
            if((long)gradeWeights[1]+gradeWeights[2]+gradeWeights[3]<=0)
                throw new InvalidDataException("A/S/SS 级奖池概率合计须大于 0%（十连保底至少需要一件 A 级以上奖励）。");
            long limitedWeight=HotLong(body,"limitedWeight",1,100_000);
            var ids=pools.Values.SelectMany(entries=>entries.Select(entry=>entry.ItemId)).Distinct().ToArray();
            items.Prepare(ids);
            foreach(uint itemId in ids)
            {
                if(itemId==boxId)throw new InvalidDataException("不能把圣者遗物箱本身作为奖励道具。");
                var template=items.Get(itemId)??throw new InvalidDataException($"奖励道具 #{itemId} 不存在或不可作为圣者遗物箱奖励。");
                if(template.TemplateId!=itemId||template.Kind!=LocalItemKind.Stackable||!LocalItemRules.ValidTemplate(template))
                    throw new InvalidDataException($"奖励道具 #{itemId} 不是可作为圣者遗物箱奖励的堆叠道具。");
            }
            var value=new LocalHotLuckyBoxOverride(pools.ToImmutableDictionary(pair=>pair.Key,pair=>pair.Value.ToImmutableArray()),
                gradeWeights.ToImmutableArray(),(uint)limitedWeight);
            LocalHotUpdateStore.SetLuckyBox(db,tx,scopeType,scopeId,boxId,value);
            int totalEntries=pools.Values.Sum(entries=>entries.Count);
            string gradeSummary=$"B {gradeWeights[0]/1000d:0.###}% / A {gradeWeights[1]/1000d:0.###}% / S {gradeWeights[2]/1000d:0.###}% / SS {gradeWeights[3]/1000d:0.###}%";
            return ($"圣者遗物箱奖励已保存（作用域：{HotScopeLabel(scopeType,scopeId)}）：奖池概率 {gradeSummary}，限定 {limitedWeight/1000d:0.###}%；5 个奖池共 {totalEntries} 条道具。",1);
        }));
        web.MapPost("/api/hot-update/lucky-box/clear",(HttpContext context,CancellationToken token)=>HotMutate(context,token,(db,tx,body)=>
        {
            uint boxId=TryGet(body,"boxItemId",out _)?HotUInt(body,"boxItemId",0):0;
            var scope=HotOptionalScope(body);
            if(scope is null)
            {
                LocalHotUpdateStore.ClearLuckyBox(db,tx,null,null,0);
                return ("已清空全部圣者遗物箱奖励覆盖。",0);
            }
            var (scopeType,scopeId)=scope.Value;
            LocalHotUpdateStore.ClearLuckyBox(db,tx,scopeType,scopeId,boxId);
            return (boxId==0?$"已清空{HotScopeLabel(scopeType,scopeId)}的圣者遗物箱奖励覆盖。":$"已删除{HotScopeLabel(scopeType,scopeId)}圣者遗物箱 #{boxId} 的奖励覆盖。",1);
        }));
    }

    private static (string ScopeType,string ScopeId) HotScoped(JsonElement body)
    {
        string type=(Text(body,"scopeType")??"").Trim().ToLowerInvariant();
        if(type.Length==0)throw new InvalidDataException("需要作用域 scopeType（global / account / character）。");
        if(type is not ("global" or "account" or "character"))throw new InvalidDataException("作用域只能是 global / account / character。");
        if(type=="global")return ("global","");
        string id=(Text(body,"scopeId")??"").Trim();
        if(type=="character")
        {
            if(!long.TryParse(id,NumberStyles.None,CultureInfo.InvariantCulture,out long cid)||cid is <1 or >ushort.MaxValue)
                throw new InvalidDataException("角色作用域的编号须为有效角色 ID（CID）。");
            id=cid.ToString(CultureInfo.InvariantCulture);
        }
        if(id.Length is <1 or >64)throw new InvalidDataException("需要 1 至 64 字符的账号名/编号 scopeId。");
        return (type,id);
    }

    private static (string ScopeType,string ScopeId)? HotOptionalScope(JsonElement body)
    {
        string? type=Text(body,"scopeType")?.Trim().ToLowerInvariant();
        if(string.IsNullOrEmpty(type))return null;
        if(type is not ("global" or "account" or "character"))throw new InvalidDataException("作用域只能是 global / account / character。");
        if(type=="global")return ("global","");
        string id=(Text(body,"scopeId")??"").Trim();
        if(type=="character")
        {
            if(!long.TryParse(id,NumberStyles.None,CultureInfo.InvariantCulture,out long cid)||cid is <1 or >ushort.MaxValue)
                throw new InvalidDataException("角色作用域的编号须为有效角色 ID（CID）。");
            id=cid.ToString(CultureInfo.InvariantCulture);
        }
        if(id.Length is <1 or >64)throw new InvalidDataException("需要 1 至 64 字符的账号名/编号 scopeId。");
        return (type,id);
    }

    private static (string ScopeType,string ScopeId) HotWisdomScope(JsonElement body)
    {
        string type=(Text(body,"scopeType")??"global").Trim().ToLowerInvariant();
        if(type is not ("global" or "account" or "character"))
            throw new InvalidDataException("作用域只能是 global / account / character。");
        if(type=="global")return ("global","");
        string id=(Text(body,"scopeId")??"").Trim();
        if(id.Length is <1 or >64)throw new InvalidDataException("需要 1 至 64 字符的作用域编号 scopeId。");
        return (type,id);
    }

    private static System.Collections.Immutable.ImmutableArray<double> HotWisdomRates(JsonElement body)
    {
        if(!TryGet(body,"rates",out var array)||array.ValueKind!=JsonValueKind.Array||array.GetArrayLength()!=LocalHotUpdateRules.WisdomRateColumns)
            throw new InvalidDataException("需要 4 个百分比组成的 rates 数组：史诗装备、神话装备、智慧产物、未命中。");
        var values=new List<double>();
        foreach(var cell in array.EnumerateArray())
        {
            if(cell.ValueKind!=JsonValueKind.Number||!cell.TryGetDouble(out double value)||double.IsNaN(value)||double.IsInfinity(value))
                throw new InvalidDataException("智慧引导概率的百分比必须是有效数字。");
            values.Add(value);
        }
        return LocalHotUpdateRules.NormalizeWisdomRates(values.ToArray());
    }

    private static string HotScopeLabel(string scopeType,string scopeId)=>scopeType switch
    {
        "global"=>"全局",
        "account"=>"账号 "+scopeId,
        _=>"角色 #"+scopeId
    };

    private IResult HotReadState()
    {
        if(!NativeEditing)return Error(FullOnly,501,true);
        if(!operators.LocalGmEnabled)return Error(AuthorizationMessage,403);
        var snapshot=LocalHotUpdateStore.Load(database);
        LocalHotUpdateOverrides.Set(snapshot);
        return JsonResult(new {success=true,state=HotUpdateState(snapshot)});
    }

    private static async Task<IResult> HotGuardAsync(Func<Task<IResult>> work)
    {
        try{return await work();}
        catch(InvalidDataException error){return Error(error.Message,409);}
        catch(Exception error) when(error is SqliteException or IOException or JsonException or InvalidOperationException)
        {
            return Error("热更新设置读取失败："+error.Message,503);
        }
    }

    private async Task<IResult> HotMutate(HttpContext context,CancellationToken token,
        Func<SqliteConnection,SqliteTransaction,JsonElement,(string Message,int Count)> apply)
    {
        if(!NativeEditing)return Error(FullOnly,501,true);
        if(!operators.LocalGmEnabled)return Error(AuthorizationMessage,403);
        var body=await ReadJsonAsync(context,token);
        if(body is not {ValueKind:JsonValueKind.Object} input)return Error("请求格式不正确。");
        try
        {
            var (result,_,_)=await EditSaveAsync<HotWriteResult>(null,(db,tx)=>
            {
                var (message,count)=apply(db,tx,input);
                return new HotWriteResult(message,count);
            },null,new HashSet<string>(),token);
            var snapshot=LocalHotUpdateStore.Load(database);
            LocalHotUpdateOverrides.Set(snapshot);
            return JsonResult(new {success=true,message=result.Message,count=result.Count,state=HotUpdateState(snapshot)});
        }
        catch(InvalidDataException error){return Error(error.Message,409);}
        catch(Exception error) when(error is SqliteException or IOException or JsonException or InvalidOperationException or OverflowException or ArgumentException)
        {
            log.LogWarning(error,"GmWebHotUpdateFailed");
            return Error("热更新设置没有保存："+error.Message,503);
        }
    }

    private sealed record HotWriteResult(string Message,int Count);

    private static object HotUpdateState(LocalHotUpdateSnapshot snapshot)=>new
    {
        sellOverrides=snapshot.SellPrices.OrderBy(pair=>pair.Key.ScopeType).ThenBy(pair=>pair.Key.ScopeId).ThenBy(pair=>pair.Key.ItemId)
            .Select(pair=>new{scopeType=pair.Key.ScopeType,scopeId=pair.Key.ScopeId,itemId=pair.Key.ItemId,sellGold=pair.Value}).ToArray(),
        upgradeSuccessOverrides=snapshot.UpgradeSuccess.OrderBy(pair=>pair.Key.ScopeType).ThenBy(pair=>pair.Key.ScopeId).ThenBy(pair=>pair.Key.Mode).ThenBy(pair=>pair.Key.TargetLevel)
            .Select(pair=>new{scopeType=pair.Key.ScopeType,scopeId=pair.Key.ScopeId,mode=pair.Key.Mode,level=pair.Key.TargetLevel,successWeight=pair.Value}).ToArray(),
        epicRateOverrides=snapshot.EpicMultipliers.OrderBy(pair=>pair.Key).Select(pair=>new{characterId=(int)pair.Key,multiplier=pair.Value}).ToArray(),
        wisdomRates=snapshot.WisdomRates.Values.OrderBy(row=>row.ScopeType).ThenBy(row=>row.ScopeId)
            .Select(row=>new{scopeType=row.ScopeType,scopeId=row.ScopeId,rates=row.Rates.ToArray()}).ToArray(),
        luckyBoxOverrides=snapshot.LuckyBoxes.OrderBy(pair=>pair.Key.ScopeType).ThenBy(pair=>pair.Key.ScopeId).ThenBy(pair=>pair.Key.BoxItemId).Select(pair=>new
        {
            scopeType=pair.Key.ScopeType,scopeId=pair.Key.ScopeId,boxItemId=pair.Key.BoxItemId,
            grades=(int[]?)(pair.Value.GradeWeights.IsDefaultOrEmpty?null:pair.Value.GradeWeights.Select(x=>(int)x).ToArray()),
            limitedWeight=(int)pair.Value.LimitedWeight,
            pools=pair.Value.Pools.OrderBy(p=>p.Key).Select(p=>new{pool=p.Key,
                entries=p.Value.Select(entry=>new{itemId=entry.ItemId,count=entry.Count,weight=entry.Weight}).ToArray()}).ToArray()
        }).ToArray()
    };

    private static string HotLuckyPoolLabel(int pool)=>pool switch
    {
        1=>"B级奖励",2=>"A级奖励",3=>"S级奖励",4=>"SS级奖励",_=>"限定奖励"
    };
    private static string HotLuckyPoolKey(int pool)=>pool switch{1=>"b",2=>"a",3=>"s",4=>"ss",_=>"limited"};

    private async Task<IResult> HotLuckyBoxCatalogAsync()
    {
        if(!NativeEditing)return Error(FullOnly,501,true);
        if(!operators.LocalGmEnabled)return Error(AuthorizationMessage,403);
        if(LuckyBoxes is null)throw new InvalidDataException("圣者遗物箱资源尚未准备。");
        var boxes=new List<object>();
        foreach(var definition in LuckyBoxes.Definitions.Values.OrderBy(row=>row.Source.TemplateId))
        {
            var ids=new HashSet<uint>{definition.Source.TemplateId};
            foreach(var reward in definition.Rewards.Values.SelectMany(rows=>rows))ids.Add(reward.Template.TemplateId);
            foreach(var reward in definition.LimitedRewards)ids.Add(reward.Template.TemplateId);
            var names=new Dictionary<uint,string>();
            foreach(uint id in ids)
            {
                var item=await CatalogItemAsync(id);
                names[id]=item is null?$"物品 #{id}":DisplayName(item);
            }
            uint[] limitedShares=LocalHotUpdateRules.ScaleWeights(definition.LimitedRewards.Select(row=>(long)row.Weight).ToArray(),100_000);
            object MakeEntry(LocalLuckyBoxReward reward,uint weight)=>new{itemId=reward.Template.TemplateId,
                name=names.GetValueOrDefault(reward.Template.TemplateId,$"物品 #{reward.Template.TemplateId}"),
                count=reward.Count,weight=weight,probability=weight/1000d};
            object[] MakePools(LocalAncientHeroLuckyBoxDefinition source)=>Enumerable.Range(1,LocalHotUpdateRules.LuckyBoxPoolCount).Select(pool=>new
            {
                id=pool,key=HotLuckyPoolKey(pool),label=HotLuckyPoolLabel(pool),kind=pool<=4?"ordinary":"limited",
                totalWeight=100_000,
                entries=pool<=4?source.Rewards.GetValueOrDefault((byte)pool,ImmutableArray<LocalLuckyBoxReward>.Empty).Select(row=>MakeEntry(row,row.Weight)).ToArray()
                    :source.LimitedRewards.Select((row,index)=>MakeEntry(row,limitedShares[index])).ToArray()
            }).ToArray();
            boxes.Add(new
            {
                boxItemId=definition.Source.TemplateId,
                name=names.GetValueOrDefault(definition.Source.TemplateId,$"物品 #{definition.Source.TemplateId}"),
                gaugeMaximum=definition.TreasureGaugeMaximum,
                multiOpenMultiplier=definition.MultiOpenMultiplier,
                grades=LocalAncientHeroLuckyBoxRules.OverallGradeWeights(definition).Select(x=>(int)x).ToArray(),
                limitedWeight=definition.LimitedRewards.Sum(row=>(long)row.Weight),
                pools=MakePools(definition)
            });
        }
        return JsonResult(new{success=true,boxes});
    }

    private static uint HotUInt(JsonElement body,string name,uint min)
    {
        if(!TryGet(body,name,out var value)||value.ValueKind!=JsonValueKind.Number||!value.TryGetInt64(out long number)||number<min||number>uint.MaxValue)
            throw new InvalidDataException($"字段 {name} 须为 {min} 至 {uint.MaxValue} 的整数。");
        return (uint)number;
    }
    private static long HotLong(JsonElement body,string name,long min,long max)
    {
        if(!TryGet(body,name,out var value)||value.ValueKind!=JsonValueKind.Number||!value.TryGetInt64(out long number)||number<min||number>max)
            throw new InvalidDataException($"字段 {name} 须为 {min} 至 {max} 的整数。");
        return number;
    }
    private static double HotDouble(JsonElement body,string name)
    {
        if(!TryGet(body,name,out var value)||value.ValueKind!=JsonValueKind.Number||!value.TryGetDouble(out double number)||double.IsNaN(number)||double.IsInfinity(number))
            throw new InvalidDataException($"字段 {name} 须为有效数字。");
        return number;
    }
    private static string HotText(JsonElement body,string name)
        =>Text(body,name)??throw new InvalidDataException($"需要文本字段 {name}。");
}
