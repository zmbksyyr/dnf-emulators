using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Host;

/// <summary>GM 页面的副本掉落预览、赠送活动和通关记录。</summary>
public sealed partial class GmWebService
{
    internal LocalDungeonCatalog? Dungeons {get;init;}
    internal LocalDungeonDropCatalog? Drops {get;init;}
    internal LocalAwakeningMaterialDropCatalog? WorldDrops {get;init;}
    private sealed record DungeonRow(uint Id,string Name,int MinimumLevel,int Level,byte[] Difficulties,LocalDungeonDefinition[] Definitions,int Monsters);
    private DungeonRow[]? dungeonRows;
    private ((uint,byte,uint,byte,byte) Key,LocalDropPreview Value)? lastPreview;

    private void MapOperations(WebApplication web)
    {
        web.MapGet("/api/drops/dungeons",(HttpContext context)=>Guard(()=>ListDungeons(context)));
        web.MapGet("/api/drops/dungeons/{id:long}/monsters",(long id,HttpContext context)=>Guard(()=>ListMonsters(id,context)));
        web.MapGet("/api/drops/dungeons/{id:long}/items",(long id,HttpContext context)=>GuardAsync(()=>ListDrops(id,context)));
        web.MapGet("/api/gifts",()=>GuardAsync(ListGifts));
        web.MapPost("/api/gifts",(HttpContext context,CancellationToken token)=>GuardAsync(()=>SaveGift(context,token)));
        web.MapPost("/api/gifts/{id:long}/delete",(long id)=>Guard(()=>{Operations.DeleteCampaign(id);return JsonResult(new {message="活动已删除。"});}));
        web.MapGet("/api/gifts/{id:long}/claims",(long id,HttpContext context)=>Guard(()=>
        {
            var (total,rows)=Operations.Claims(id,Offset(context),Limit(context));
            return JsonResult(new {total,items=rows});
        }));
        web.MapGet("/api/clears",(HttpContext context)=>Guard(()=>
        {
            var (total,rows)=Operations.Clears(ClearQuery(name=>context.Request.Query[name].FirstOrDefault()) with {Offset=Offset(context),Limit=Limit(context)});
            return JsonResult(new {total,items=rows});
        }));
        web.MapGet("/api/clears/settings",()=>Guard(()=>JsonResult(Operations.ClearSettings())));
        web.MapPost("/api/clears/settings",(HttpContext context,CancellationToken token)=>GuardAsync(()=>SaveClearSettings(context,token)));
        web.MapGet("/api/plugin/settings",()=>Guard(()=>PluginView(Operations.PluginSettings())));
        web.MapPost("/api/plugin/settings",(HttpContext context,CancellationToken token)=>GuardAsync(()=>SavePlugin(context,token)));
        web.MapPost("/api/clears/delete",(HttpContext context,CancellationToken token)=>GuardAsync(()=>DeleteClears(context,token)));
    }
    private IResult PluginView(GmPluginSettings settings,string? message=null)
    {
        using var db=Open();
        return JsonResult(new {settings.Enabled,settings.Accounts,known=AccountNames(db),message});
    }
    private static string[] AccountNames(SqliteConnection db)
    {
        using var command=db.CreateCommand();
        command.CommandText=$"SELECT account FROM ({AccountSource(db,LocalTablePrefix(db,null),null).Sql}) ORDER BY account";
        using var reader=command.ExecuteReader();var names=new List<string>();
        while(reader.Read())names.Add(reader.GetString(0));
        return names.ToArray();
    }
    private async Task<IResult> SavePlugin(HttpContext context,CancellationToken token)
    {
        if(await ReadJsonAsync(context,token) is not {ValueKind:JsonValueKind.Object} body)return Error("请求正文无效。");
        if(!TryGet(body,"accounts",out var list)||list.ValueKind!=JsonValueKind.Array)return Error("缺少授权名单。");
        var before=Operations.PluginSettings();string[] known;
        using(var db=Open())known=AccountNames(db);
        var accounts=new List<string>();
        foreach(var row in list.EnumerateArray())
        {
            string name=(row.ValueKind==JsonValueKind.String?row.GetString():null)?.Trim()??"";
            // 账号后来被删掉也允许留在名单里，不影响保存其他改动。
            string account=known.Concat(before.Accounts).FirstOrDefault(value=>value.Equals(name,StringComparison.OrdinalIgnoreCase))
                ??throw new InvalidDataException($"没有找到账号“{name}”，请检查拼写，或先用这个账号创建角色。");
            if(!accounts.Contains(account))accounts.Add(account);
        }
        var next=new GmPluginSettings(Flag(body,"enabled"),accounts.ToArray());
        Operations.SavePluginSettings(next);
        log.LogInformation("GmPluginSettingsSaved Enabled={Enabled} Accounts={Accounts}",next.Enabled,string.Join(',',next.Accounts));
        return PluginView(next,before.Enabled==next.Enabled?"白名单已保存，下次启动游戏时生效。"
            :next.Enabled?"内辅已打开，下次启动游戏时加载。":"内辅已关闭，下次启动游戏时不再加载。");
    }
    private GmOperationsStore Operations=>operators.Operations??throw new InvalidDataException("服务端没有启用这项功能。");
    private static int Offset(HttpContext context)=>Math.Max(0,ParseInt(context.Request.Query["offset"],0));
    private static int Limit(HttpContext context)=>Math.Clamp(ParseInt(context.Request.Query["limit"],30),1,200);
    private IResult Guard(Func<IResult> work)
    {
        try{return work();}
        catch(Exception error) when(Known(error)){return Failed(error);}
    }
    private async Task<IResult> GuardAsync(Func<Task<IResult>> work)
    {
        try{return await work();}
        catch(Exception error) when(Known(error)){return Failed(error);}
    }
    private static bool Known(Exception error)=>error is InvalidDataException or SqliteException or IOException or JsonException or InvalidOperationException or OverflowException;
    private IResult Failed(Exception error)
    {
        if(error is InvalidDataException)return Error(error.Message);
        log.LogWarning(error,"GmWebOperationFailed");
        return Error("操作没有完成："+error.Message,503);
    }

    private static IEnumerable<(LocalDungeonRoom Room,LocalDungeonMonster Monster)> Hostile(LocalDungeonDefinition definition)
        =>LocalDungeonNavigation.OrderedRooms(definition).SelectMany(room=>room.Monsters.Select(monster=>(room,monster)))
            .Where(row=>row.monster.BlocksRoom&&!row.monster.Dummy);
    private DungeonRow[] DungeonRows()
    {
        if(dungeonRows is {} known)return known;
        if(Dungeons is null)throw new InvalidDataException("副本目录没有加载。");
        return dungeonRows=Dungeons.PreparedDefinitions().GroupBy(row=>row.Id).Select(rows=>
        {
            var all=rows.ToArray();
            return new DungeonRow(rows.Key,Dungeons.DungeonName(rows.Key),all.Min(row=>row.MinimumLevel),all.Max(row=>row.BasisLevel),
                all.SelectMany(row=>row.SelectableDifficulties.Append(row.Difficulty)).Where(value=>value<5).Distinct().Order().ToArray(),all,
                all.SelectMany(Hostile).Select(row=>(row.Monster.Code,row.Monster.Level,row.Monster.Type)).Distinct().Count());
        }).Where(row=>row.Monsters>0).OrderBy(row=>row.MinimumLevel).ThenBy(row=>row.Id).ToArray();
    }
    private IResult ListDungeons(HttpContext context)
    {
        string query=context.Request.Query["q"].FirstOrDefault()?.Trim()??"";
        int minimum=ParseInt(context.Request.Query["minLevel"],0),maximum=ParseInt(context.Request.Query["maxLevel"],0);
        var rows=DungeonRows().Where(row=>(query.Length==0||row.Name.Contains(query,StringComparison.OrdinalIgnoreCase)
                ||row.Id.ToString(CultureInfo.InvariantCulture).Contains(query,StringComparison.Ordinal))
            &&(minimum<=0||row.MinimumLevel>=minimum)&&(maximum<=0||row.MinimumLevel<=maximum)).ToArray();
        return JsonResult(new {total=rows.Length,difficultyNames=LocalGmOperatorService.DifficultyNames,
            items=rows.Skip(Offset(context)).Take(Limit(context)).Select(row=>new {row.Id,row.Name,row.MinimumLevel,row.Level,
                difficulties=row.Difficulties.Select(value=>(int)value),row.Monsters})});
    }
    // 同一副本可能有主线、任务等多张地图，合在一起看；选不到指定难度的地图不参与。
    private (DungeonRow Dungeon,LocalDungeonDefinition[] Definitions,byte Difficulty) Dungeon(long id,HttpContext context)
    {
        var row=DungeonRows().FirstOrDefault(value=>value.Id==id)??throw new InvalidDataException("副本不存在，请刷新列表。");
        byte difficulty=(byte)Math.Clamp(ParseInt(context.Request.Query["difficulty"],row.Difficulties[0]),0,4);
        var definitions=row.Definitions.Select(value=>value.SelectDifficulty(difficulty)).OfType<LocalDungeonDefinition>().ToArray();
        return (row,definitions,difficulty);
    }
    private IResult ListMonsters(long id,HttpContext context)
    {
        var (row,definitions,difficulty)=Dungeon(id,context);
        var monsters=definitions.SelectMany(Hostile).GroupBy(value=>(value.Monster.Code,value.Monster.Level,Type:Math.Min(value.Monster.Type,(byte)3)))
            .Select(group=>new {code=group.Key.Code,level=group.Key.Level,type=group.Key.Type,name=Dungeons!.MonsterName(group.Key.Code),
                rooms=group.Select(value=>value.Room.MapId).Distinct().Count(),apc=group.First().Monster.AiScriptIndex is not null})
            .OrderByDescending(value=>value.type).ThenByDescending(value=>value.level).ThenBy(value=>value.code).ToArray();
        return JsonResult(new {row.Id,row.Name,difficulty,difficulties=row.Difficulties.Select(value=>(int)value),total=monsters.Length,items=monsters});
    }
    private async Task<IResult> ListDrops(long id,HttpContext context)
    {
        if(Drops is null)throw new InvalidDataException("掉落目录没有加载。");
        var (row,definitions,difficulty)=Dungeon(id,context);
        uint code=(uint)Math.Max(0,ParseInt(context.Request.Query["code"],0));
        byte level=(byte)Math.Clamp(ParseInt(context.Request.Query["level"],0),0,255),type=(byte)Math.Clamp(ParseInt(context.Request.Query["type"],0),0,3);
        var key=((uint)id,difficulty,code,level,type);
        LocalDropPreview preview;
        if(lastPreview is {} last&&last.Key==key)preview=last.Value;
        else
        {
            // 通关首领掉落只在首领房生效，同一怪物优先取首领房那一只。
            var source=definitions.SelectMany(value=>Hostile(value).Select(spawn=>(Definition:value,spawn.Room,spawn.Monster)))
                .Where(value=>value.Monster.Code==code&&value.Monster.Level==level&&Math.Min(value.Monster.Type,(byte)3)==type)
                .OrderByDescending(value=>value.Room.X==value.Definition.BossX&&value.Room.Y==value.Definition.BossY).FirstOrDefault();
            if(source.Definition is null)throw new InvalidDataException("这个难度下没有该怪物，请刷新列表。");
            preview=Drops.Preview(source.Definition,source.Room,source.Monster);
            if(WorldDrops is not null)preview=preview with {Items=preview.Items.AddRange(WorldDrops.Preview(source.Definition,source.Monster))};
            lastPreview=(key,preview);
        }
        string query=context.Request.Query["q"].FirstOrDefault()?.Trim()??"",from=context.Request.Query["source"].FirstOrDefault()??"";
        int rarity=ParseInt(context.Request.Query["rarity"],-1);
        var rows=new List<(LocalDropPreviewItem Drop,GmCatalogItem? Item)>();
        foreach(var drop in preview.Items)
        {
            if(from.Length!=0&&drop.Source!=from)continue;
            var item=await CatalogItemAsync(drop.Item);
            if(rarity>=0&&item?.Rarity!=rarity)continue;
            if(query.Length!=0&&!(item?.Name.Contains(query,StringComparison.OrdinalIgnoreCase)==true
                ||drop.Item.ToString(CultureInfo.InvariantCulture).Contains(query,StringComparison.Ordinal)))continue;
            rows.Add((drop,item));
        }
        return JsonResult(new
        {
            total=rows.Count,all=preview.Items.Length,goldChance=preview.GoldChance,preview.GoldMinimum,preview.GoldMaximum,preview.Channels,
            sources=preview.Items.Select(value=>value.Source).Distinct(),
            items=rows.Skip(Offset(context)).Take(Limit(context)).Select(value=>new {id=value.Drop.Item,
                name=value.Item is null?$"物品 #{value.Drop.Item}":DisplayName(value.Item),rarity=value.Item?.Rarity??0,level=value.Item?.Level??0,
                type=value.Item is null?"":value.Item.Kind=="equipment"?EquipmentType(value.Item.Path):value.Item.Group,
                value.Drop.Source,value.Drop.Chance,value.Drop.Maximum})
        });
    }

    private async Task<IResult> ListGifts()
    {
        var counts=Operations.ClaimCounts();var rows=new List<object>();
        async Task<object> Mail(GmGiftMail mail)
        {
            var list=new List<object>();
            foreach(var item in mail.Items)
            {
                var known=await CatalogItemAsync(item.Template);
                list.Add(new {id=item.Template,item.Count,name=known is null?$"物品 #{item.Template}":DisplayName(known),rarity=known?.Rarity??0});
            }
            return new {mail.Enabled,mail.Title,mail.Body,mail.Gold,items=list};
        }
        foreach(var row in Operations.Campaigns())
            rows.Add(new {row.Id,row.Name,row.Enabled,row.PerAccount,row.Starts,row.Ends,active=row.Active(DateTimeOffset.UtcNow),
                delivered=counts.GetValueOrDefault(row.Id),newMail=await Mail(row.NewMail),oldMail=await Mail(row.OldMail)});
        return JsonResult(rows);
    }
    private static string Limited(JsonElement value,string name,string label,int bytes)
    {
        string text=(Text(value,name)??"").Replace("\r\n","\n").Trim();
        int size;
        try{size=Encoding.GetEncoding(936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback).GetByteCount(text);}
        catch(EncoderFallbackException){throw new InvalidDataException(label+"里有游戏不能显示的字符（例如表情）。");}
        if(size>bytes)throw new InvalidDataException($"{label}太长，最多 {bytes/2} 个汉字。");
        return text;
    }
    private static bool Flag(JsonElement value,string name)=>TryGet(value,name,out var found)&&found.ValueKind==JsonValueKind.True;
    private static DateTimeOffset? Moment(JsonElement value,string name)
        =>Text(value,name) is {Length:>0} text?DateTimeOffset.TryParse(text,CultureInfo.InvariantCulture,DateTimeStyles.AssumeLocal,out var time)
            ?time:throw new InvalidDataException("时间格式不正确。"):null;
    private GmGiftMail GiftMail(JsonElement body,string name,string label)
    {
        if(!TryGet(body,name,out var value)||value.ValueKind!=JsonValueKind.Object)throw new InvalidDataException(label+"内容缺失。");
        bool enabled=Flag(value,"enabled");
        string title=Limited(value,"title",label+"标题",60),text=Limited(value,"body",label+"正文",480);
        long gold=Number(value,"gold");
        if(gold is <0 or >2_000_000_000)throw new InvalidDataException(label+"金币须为 0–20 亿。");
        var rows=new List<LocalGiftMailItem>();ulong stacks=0;
        if(TryGet(value,"items",out var list)&&list.ValueKind==JsonValueKind.Array)
            foreach(var item in list.EnumerateArray())
            {
                long id=Number(item,"id"),count=Number(item,"count");
                if(id is <=0 or >uint.MaxValue||PrepareTemplate((uint)id) is not {} template)throw new InvalidDataException($"{label}里的物品 {id} 不能通过邮件发放。");
                uint maximum=LocalMailboxRules.GmMailMaximumCount(template);
                if(count<1||count>maximum)throw new InvalidDataException($"{label}里的物品 {id} 数量须为 1–{maximum}。");
                stacks+=(ulong)(count+template.StackLimit-1)/Math.Max(1,template.StackLimit);
                rows.Add(new((uint)id,(uint)count));
            }
        if(stacks>30)throw new InvalidDataException(label+"附件太多，一封最多 30 格。");
        if(enabled&&(title.Length==0||text.Length==0))throw new InvalidDataException(label+"需要填写标题和正文。");
        return new(enabled,title,text,(uint)gold,rows.ToArray());
    }
    private async Task<IResult> SaveGift(HttpContext context,CancellationToken token)
    {
        if(await ReadJsonAsync(context,token) is not {ValueKind:JsonValueKind.Object} body)return Error("请求正文无效。");
        string name=Limited(body,"name","活动名称",60);
        if(name.Length==0)throw new InvalidDataException("请填写活动名称。");
        var starts=Moment(body,"starts")??DateTimeOffset.UtcNow;var ends=Moment(body,"ends");
        if(ends<=starts)throw new InvalidDataException("结束时间必须晚于开始时间。");
        var row=new GmGiftCampaign(Number(body,"id"),name,Flag(body,"enabled"),Flag(body,"perAccount"),starts,ends,
            GiftMail(body,"newMail","新角色邮件"),GiftMail(body,"oldMail","老角色邮件"));
        if(row.Enabled&&!row.NewMail.Enabled&&!row.OldMail.Enabled)throw new InvalidDataException("新角色和老角色邮件至少启用一封。");
        long id=Operations.SaveCampaign(row);
        return JsonResult(new {id,message=row.Enabled?"已保存，符合条件的角色在城镇里几秒内就会收到。":"已保存，活动未启用。"});
    }

    private static GmClearQuery ClearQuery(Func<string,string?> value)
    {
        DateTimeOffset? Time(string name)=>DateTimeOffset.TryParse(value(name),CultureInfo.InvariantCulture,DateTimeStyles.AssumeLocal,out var time)?time:null;
        double seconds=double.TryParse(value("maxSeconds"),NumberStyles.Float,CultureInfo.InvariantCulture,out double parsed)?Math.Clamp(parsed,0,86400):0;
        return new(value("q")?.Trim()??"",uint.TryParse(value("dungeon"),out uint dungeon)?dungeon:0,
            int.TryParse(value("difficulty"),out int difficulty)?difficulty:-1,(uint)(seconds*1000),Time("from"),Time("to"),value("sort")??"time",
            Abandoned:value("result") switch{"clear"=>false,"abandoned"=>true,_=>null});
    }
    private async Task<IResult> SaveClearSettings(HttpContext context,CancellationToken token)
    {
        if(await ReadJsonAsync(context,token) is not {ValueKind:JsonValueKind.Object} body)return Error("请求正文无效。");
        var rules=new Dictionary<(string,string),GmClearRule>();
        if(TryGet(body,"rules",out var list)&&list.ValueKind==JsonValueKind.Array)
            foreach(var row in list.EnumerateArray())
            {
                string kind=Text(row,"kind")??"",value=(Text(row,"value")??"").Trim();
                if(kind is not ("dungeon" or "character" or "account")||value.Length is 0 or >64)throw new InvalidDataException("名单里有无效的条目。");
                // 同一对象只能在黑名单或白名单其中之一，后加的为准。
                rules[(kind,value.ToLowerInvariant())]=new(kind,value,Text(row,"label")??value,Flag(row,"white"));
            }
        if(rules.Count>2000)throw new InvalidDataException("名单最多 2000 条。");
        var settings=new GmClearSettings(Flag(body,"broadcast"),Flag(body,"dungeonWhitelist"),Flag(body,"playerWhitelist"),rules.Values.ToArray());
        Operations.SaveClearSettings(settings);
        return JsonResult(new {settings,message="播报设置已保存，立即生效。"});
    }
    private async Task<IResult> DeleteClears(HttpContext context,CancellationToken token)
    {
        if(await ReadJsonAsync(context,token) is not {ValueKind:JsonValueKind.Object} body)return Error("请求正文无效。");
        int count;
        if(TryGet(body,"ids",out var ids)&&ids.ValueKind==JsonValueKind.Array)
            count=Operations.DeleteClears(ids.EnumerateArray().Select(value=>value.GetInt64()).ToArray());
        else if(TryGet(body,"filter",out var filter)&&filter.ValueKind==JsonValueKind.Object)
            count=Operations.DeleteClears(ClearQuery(name=>TryGet(filter,name,out var value)?value.ToString():null));
        else return Error("没有指定要清理的记录。");
        return JsonResult(new {count,message=$"已清理 {count} 条记录。"});
    }
}
