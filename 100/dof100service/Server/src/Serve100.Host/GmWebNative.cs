using System.Collections.Specialized;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Microsoft.Extensions.Logging;

namespace Serve100.Host;

public sealed partial class GmWebService
{
    internal LocalWisdomEquipmentCatalog? WisdomEquipment {get;init;}
    private const string UnsupportedOperation="当前服务端暂不支持这项操作。";
    private static readonly HashSet<string> NativeCaps=new(StringComparer.Ordinal)
    {
        "account.premium","adventure.exp","adventure.mercenary","adventure.view","character.creatures",
        "character.equipment-options","character.talismans","drop.catalog","dungeon.difficulty-catalog",
        "dungeon.unlock","guild.hall","raid.quotas-reset","give.weiyang",
        "tool.health","tool.capabilities","account.list","account.cera","account.premiums","account.black-diamond",
        "account.cargo","character.list","character.progress","character.level","character.exp","character.unlock",
        "character.pvp-exp","character.pvp-rank","character.expertjob.view","character.expertjob",
        "character.wedding.view","character.wedding.edit","inventory.view","inventory.clear","market.view","inventory.delete","inventory.gold",
        "give.item","give.mail","give.equipment","give.stackable","give.categories","give.weiyang-catalog","give.avatar","give.creature","give.icon","give.skin-card",
        "give.weiyang-direct","give.talisman","give.title","give.creature-effect","character.creature-effect","mail.list","quest.list",
        "quest.edit","raid.progress","raid.quotas","drop.rates","drop.rates-save","drop.preview",
        "dungeon.difficulty-details","dungeon.unlock-view","event-center.view","event-center.pc-room",
        "event-center.pc-room-reset","event-center.activities","event-center.activities-reset",
        "save.values","guild.hall-edit","guild.hall-finish-upgrade","character.equipment-options-edit"
    };
    private static object[] CapabilitiesFor(bool native,bool advancement,bool mainQuests)
    {
        var map=CapabilityRows.ToDictionary(x=>x.Key,x=>x.Implemented);
        map["quest.complete"]=mainQuests;
        if(native)
        {
            foreach(var key in NativeCaps)map[key]=true;
            map["character.growtype"]=advancement;
            map["market.edit"]=true;
        }
        return map.Select(pair=>(object)new{key=pair.Key,implemented=pair.Value,note=pair.Value?"":UnsupportedOperation}).ToArray();
    }

    private static JsonObject ObjectOf(object value)=>JsonSerializer.SerializeToNode(value,Json)!.AsObject();
    private static JsonObject PlayerDoc(SqliteConnection db,SqliteTransaction tx,long cid,string domain)
    {
        using var cmd=Command(db,tx,"SELECT payload FROM native_character_doc WHERE character_id=@p0 AND domain=@p1",cid,domain);
        return JsonNode.Parse(cmd.ExecuteScalar() as string??"{}")!.AsObject();
    }
    private static NameValueCollection Query(HttpContext context)
    {
        var q=new NameValueCollection();
        foreach(var kv in context.Request.Query)q[kv.Key]=kv.Value.ToString();
        return q;
    }

    // 改完后除角色本身外还要刷新哪些面板。
    private static HashSet<string> LiveTopics(string route,JsonElement input=default)=>route switch
    {
        "dungeon-quotas/reset"=>["quotas"],
        "premium" or "black-diamond"=>["premium"],
        "set-sp" or "set-tp" or "grow"=>["skills"],
        "expertjob"=>["expertjob"],
        "talisman"=>["talisman"],
        "weiyang"=>["weiyang"],
        "delete-item" when Number(input,"listType")==LocalMedalInventory.Location=>["medal"],
        "accounts/weekly-bindings"=>["weekly_mission"],
        "event-center/activities/reset" when Number(input,"eventId")==387=>["period_connection"],
        "mercenary" or "adventure-exp"=>["adventure"],
        _=>[]
    };

    private async Task<IResult> DispatchNative(HttpContext context,CancellationToken token,JsonElement? parsed=null)
    {
        if(!NativeEditing)return Error(UnsupportedOperation,501,true);
        string path=context.Request.Path.Value![5..].Trim('/');
        bool post=HttpMethods.IsPost(context.Request.Method);
        if(!post&&path=="skin-cards")
            return JsonResult(new[]{
                new {itemId=LocalWeaponSkinRules.AccountSkin,name="武器外观（账号绑定）",attachType="[account]"},
                new {itemId=LocalWeaponSkinRules.CharacterSkin,name="武器外观（无法交易）",attachType="[trade]"}
            });
        if(!post&&path is ("dungeon-difficulty/catalog" or "dungeon-difficulty/details"
            or "weiyang/catalog" or "creature-effects")&&GmNativeCatalog.Get(path) is {} catalog)
            return JsonResult(catalog);
        if(!post&&path is ("dungeon-difficulty/catalog" or "dungeon-difficulty/details"))
            return Guard(()=>PreparedDungeonDirectory(path));
        var parts=path.Split('/',3);
        string route=path;
        long local=0,account=0;
        if(parts.Length==3&&parts[0] is "characters" or "accounts")
        {
            if(!long.TryParse(parts[1],NumberStyles.None,CultureInfo.InvariantCulture,out var id)||id<=0)return NotFound();
            if(parts[0]=="characters"){local=id;route=parts[2];}
            else{account=id;route="accounts/"+parts[2];}
        }
        var query=Query(context);
        try
        {
            // 游戏里的公会由运行中的公会服务持有，不在原生存档表里。
            if(Guilds is {} guilds&&(route=="guild-hall"||post&&route is ("guild-hall/finish-upgrade" or "guild-hall/ranking"
                or "guild-hall/facility" or "guild-hall/contribution" or "guild-hall/trainer")))
                return JsonResult(await GuildHallAsync(guilds,context,route,token));
            if(!post)
            {
                using var db=Open();
                using var tx=db.BeginTransaction(deferred:true);
                object? value;
                if(local>0)
                {
                    var identity=Identify(db,tx,local);
                    var action=route=="dungeon-difficulty"?route+context.Request.QueryString.Value:route;
                    value=route=="dungeon-difficulty"&&GmNativeCatalog.Get("dungeon-difficulty/catalog")==null
                        ?PreparedDungeonStatus(db,tx,identity,action)
                        :route=="dungeon-quotas"?ReadQuotas(db,tx,local):route=="market"?ReadMarket(db,tx,identity.Cid,identity.Uid,query,true):GmNativeCharacter.Handle(db,tx,identity.Cid,identity.Uid,action,null)
                        ??GmNativeItems.Handle(db,tx,identity.Cid,identity.Uid,route,null,items);
                    if(value!=null)
                    {
                        var body=ObjectOf(value);
                        DescribeTarget(body,local,identity);
                        if(route=="equipment-options")AttachEquipmentInstances(db,tx,local,identity,body);
                        value=body;
                    }
                }
                else if(route=="drop-catalog")value=ReadDropCatalog(db,tx);
                else if(route=="drop-preview"&&int.TryParse(query["dungeonId"],out var dungeon)&&int.TryParse(query["difficulty"],out var difficulty))
                    value=GmDropPreview.Read(db,tx,dungeon,difficulty);
                else
                {
                    value=GmNativeGlobal.Handle(db,tx,account,route,null,query,WisdomEquipment);
                    if(value!=null&&route is "event-center" or "accounts/adventure" or "accounts/weekly-bindings")
                    {
                        var info=ObjectOf(value);
                        var uid=info["accountId"]?.GetValue<long>()??account;
                        var session=AccountKey(db,tx,uid) is string key?operators.FindWebOwner(key):null;
                        info[route=="event-center"?"accountOnline":"online"]=session!=null;
                        if(route=="event-center"&&session?.Snapshot.Get<LocalAccountSnapshot>() is {Selected:not null} player
                            &&info["pcRoom"]?["accountProgress"] is JsonObject pc)
                        {
                            var liveRoom=store!.ProjectPcRoom(db,tx,uid,player);
                            pc["onlineSeconds"]=liveRoom.Seconds;
                            pc["reachedQqStages"]=liveRoom.Grade?LocalPcRoomRules.ReachedQqStages(liveRoom.Seconds):0;
                            pc["timePointReachedStages"]=liveRoom.Reached;
                            pc["legendaryRentalClaimedToday"]=liveRoom.Rental;
                            if(info["activities"] is JsonArray list&&list.FirstOrDefault(row=>row?["eventId"]?.GetValue<int>()==228) is JsonObject row)
                                row["accountProgressSummary"]=$"今日在线 {liveRoom.Seconds/60} 分钟，累计 {liveRoom.Progress} 步";
                        }
                        value=info;
                    }
                }
                return value==null?Error(UnsupportedOperation,501,true):JsonResult(value);
            }
            var request=parsed??await ReadJsonAsync(context,token);
            if(request is not {ValueKind:JsonValueKind.Object} input)return Error("请求格式不正确。");
            if(context.Request.ContentLength>1024*1024)return Error("请求太大。",413);
            if(local>0&&route=="market")return await EditMarket(local,input,token);
            if(local>0&&(route is "upgrade-item" or "clear-inventory" or "equipment-options"
                ||route=="delete-item"&&Number(input,"listType",-1)==0))
                return await EditWebItems(local,route,input,token);
            if(route is "event-center/activities/reset" or "event-center/pc-room/reset")
                account=GmNativeGlobal.ResetAccount(input);
            string? owner=null;
            using(var db=Open())using(var tx=db.BeginTransaction(deferred:true))
                owner=local>0?Identify(db,tx,local).Account:account>0
                    ?AccountKey(db,tx,account):null;
            LocalAssetsSnapshot? priorReceipts=null,receipts=null;
            var quotas=route=="dungeon-quotas/reset"?QuotaSelection.Read(input):null;
            var topics=LiveTopics(route,input);
            var (result,online,shown)=await EditSaveAsync(owner,(db,tx)=>
            {
                var identity=local>0?Identify(db,tx,local):null;
                string? requestId=Text(input,"requestId");
                if(identity!=null||requestId!=null||route=="accounts/weekly-bindings")
                {
                    if(!Guid.TryParse(requestId,out var id)||id==Guid.Empty)throw new InvalidDataException("操作缺少有效请求编号。");
                    requestId=id.ToString("N");
                }
                string key=path+"|"+identity?.Uid+"|"+identity?.Cid+"|"+identity?.Creation+"|"+input.GetRawText();
                string hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
                if(requestId!=null)
                {
                    using(var setup=Command(db,tx,"""
                        CREATE TABLE IF NOT EXISTS s9a1_gm_receipts(
                          request TEXT PRIMARY KEY, fingerprint TEXT NOT NULL, result TEXT NOT NULL, committed_utc TEXT NOT NULL)
                        """))setup.ExecuteNonQuery();
                    using var prior=Command(db,tx,"SELECT fingerprint,result FROM s9a1_gm_receipts WHERE request=@p0",requestId);
                    using var row=prior.ExecuteReader();
                    if(row.Read())
                    {
                        if(row.GetString(0)!=hash)throw new InvalidDataException("同一个请求编号不能用于其他操作。");
                        var saved=JsonNode.Parse(row.GetString(1))!.AsObject();
                        saved["replay"]=true;return saved;
                    }
                }
                object? change;
                if(identity is {} i)
                {
                    if(Text(input,"revision")!=i.Revision.ToString(CultureInfo.InvariantCulture))
                        throw new InvalidDataException("gm_revision_changed");
                    if(quotas!=null)(priorReceipts,receipts,change)=PlanQuotaReset(db,tx,local,quotas);
                    else change=route=="grow"?ChangeAdvancement(db,tx,i,local,input)
                        :GmNativeCharacter.Handle(db,tx,i.Cid,i.Uid,route,input)
                        ??GmNativeItems.Handle(db,tx,i.Cid,i.Uid,route,input,items)
                        ??ChangeStatistics(db,tx,i,local,route,input);
                    if(change!=null&&quotas==null)
                    {
                        using var bump=Command(db,tx,"UPDATE s9a1_local_entry_characters SET revision=revision+1 WHERE id=@p0",local);
                        bump.ExecuteNonQuery();
                    }
                }
                else change=GmNativeGlobal.Handle(db,tx,account,route,input,query,WisdomEquipment,store!.RebaseOnlineTime);
                if(change==null)throw new NotSupportedException(UnsupportedOperation);
                var answer=ObjectOf(change);
                answer["success"]=true;
                answer["replay"]=false;
                answer["message"]??="已保存到原生存档。";
                if(requestId!=null)
                {
                    using var insert=Command(db,tx,"INSERT INTO s9a1_gm_receipts VALUES(@p0,@p1,@p2,@p3)",requestId,hash,answer.ToJsonString(),DateTimeOffset.UtcNow.ToString("O"));
                    insert.ExecuteNonQuery();
                }
                return answer;
            },quotas!=null?(db,tx)=>{if(receipts is not null)LocalReceiptEditor.Write(db,tx,priorReceipts!,receipts);}:null,
                topics,token,quotas!=null?s=>s.Get<LocalAccountSnapshot>()?.Selected?.Id==local?LocalEntryQuotas.Busy(s,quotas.Contains):null:null,
                target:topics.Contains("premium")||topics.Contains("adventure")?0:local);
            if(route is "event-center/activities" or "event-center/pc-room")await store!.ReloadFestivalCalendarAsync(token);
            if(route=="drop-rates")
            {
                LocalPlayPolicy.Current=LocalPlayPolicyStore.Load(database);
                lastPreview=null;
            }
            result["online"]=online;
            result["live"]=shown&&result["gameplayApplied"]?.GetValue<bool>()!=false;
            if(online&&!shown)result["message"]=result["message"]?.ToString()+"存档已提交，画面刷新未确认，请先核对当前状态。";
            return JsonResult(result);
        }
        catch(NotSupportedException){return Error(UnsupportedOperation,501,true);}
        catch(InvalidDataException e)
        {
            bool conflict=e.Message.Contains("changed",StringComparison.Ordinal)||e.Message.Contains("请求编号不能")||e.Message.Contains("正在登录");
            string error=e.Message switch{"gm_revision_changed"=>"数据已改变，请刷新后重试。","gm_guild_hall_changed"=>"公会大厅已改变，请刷新后重试。",_=>e.Message};
            return JsonResult(new {error,reason=e.Message},conflict?409:e.Message=="gm_guild_not_found"?404:400);
        }
        catch(Exception e) when(e is SqliteException or JsonException or InvalidOperationException or ArgumentException or OverflowException or IOException or FormatException or KeyNotFoundException)
        {
            log.LogWarning("GM native operation rejected {Action} {Type}",route,e.GetType().Name);
            return Error("原生存档、请求或本服规则不兼容，未确认保存。请刷新后检查。",409);
        }
    }
}
