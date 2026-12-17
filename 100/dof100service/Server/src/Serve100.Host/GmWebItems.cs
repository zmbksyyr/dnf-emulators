using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Host;

public sealed partial class GmWebService
{
    private sealed record Instance(string Id,long Template,LocalItemKind Kind,LocalItemAttributes Attributes);
    private static Dictionary<(int List,int Slot),Instance> ReadInstances(SqliteConnection db,SqliteTransaction tx,long local)
    {
        using var cmd=Command(db,tx,"""
            SELECT location,slot,instance_id,json_extract(template_json,'$.TemplateId'),json_extract(template_json,'$.Kind'),
                attributes_json,raw119 FROM s9a1_local_item_assets WHERE character_id=@p0 AND location IN (0,3)
            UNION ALL
            SELECT location,slot,instance_id,template_id,0,attributes_json,raw119 FROM s9a1_local_weapon_assets
            WHERE character_id=@p0 AND location IN (0,3)
            """,local);
        var result=new Dictionary<(int,int),Instance>();
        using var reader=cmd.ExecuteReader();
        while(reader.Read())
        {
            var attributes=JsonSerializer.Deserialize<LocalItemAttributes>(reader.GetString(5));
            if(attributes==null&&reader.GetValue(6) is byte[] {Length:119} raw)
                attributes=new(0,0,raw[10],raw[0x57],raw[19]);
            if(attributes!=null)result.Add((reader.GetInt32(0),reader.GetInt32(1)),
                new(reader.GetString(2),reader.GetInt64(3),(LocalItemKind)reader.GetInt32(4),attributes));
        }
        return result;
    }

    private static string? InstanceIssue(SqliteConnection db,SqliteTransaction tx,long cid,int list,int slot,long template,Instance? row)
    {
        if(row==null||row.Template!=template)return "该格物品已变化或属于共享栏，请刷新后重试。";
        if(row.Attributes.Locked||row.Attributes.ExpiresAt is {} end&&end<=DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            return "物品已锁定或已过期。";
        return SqliteStateStore.NativeGmItemIssue(db,tx,cid,list,slot,template);
    }

    private void AttachEquipmentInstances(SqliteConnection db,SqliteTransaction tx,long local,Identity who,JsonObject body)
    {
        var issue=operators.WebItemIssue(who.Account,checked((ushort)local),who.Active);
        body["online"]=operators.IsCharacterOnline(who.Account,(ushort)local);
        body["editable"]=issue==null;
        body["refusal"]=issue;
        var rows=ReadInstances(db,tx,local);
        foreach(var value in body["items"]!.AsArray())
        {
            var item=value!.AsObject();
            int list=(int)item["list"]!,slot=(int)item["slot"]!;
            var row=rows.GetValueOrDefault((list,slot));
            item["instanceId"]=row?.Id;
            if(InstanceIssue(db,tx,who.Cid,list,slot,(long)item["itemId"]!,row)!=null)item["locked"]=true;
        }
    }

    private object[] NativeInventory(CharacterRow row,List<object> list)
    {
        using var db=Open();using var tx=db.BeginTransaction(deferred:true);
        var who=Identify(db,tx,row.Id);
        var state=who.Revision!=row.Revision?"背包已变化，请刷新。":operators.WebItemIssue(who.Account,(ushort)row.Id,who.Active);
        var rows=ReadInstances(db,tx,row.Id);
        return list.Select(v=>{
            var obj=ObjectOf(v);
            int location=(int)obj["listType"]!,slot=(int)obj["slot"]!;
            long template=(long)obj["itemId"]!;
            if(location is 0 or 3&&template!=0)
            {
                var instance=rows.GetValueOrDefault((location,slot));
                var problem=state??InstanceIssue(db,tx,who.Cid,location,slot,template,instance);
                if(instance?.Id!=obj["instance"]?.ToString())problem="物品实例已变化，请刷新。";
                obj["instanceId"]=instance?.Id;
                obj["onlineEditable"]=problem==null;
                obj["deletable"]=problem==null&&location==0;
                obj["refusal"]=problem??(location==3?"请先卸下装备再删除。":null);
                if(instance is {Kind:LocalItemKind.Weapon or LocalItemKind.Equipment})
                {
                    var a=instance.Attributes;
                    obj["upgradeLevel"]=a.Reinforcement;
                    obj["forgingLevel"]=a.Forge;
                    obj["canForge"]=instance.Kind==LocalItemKind.Weapon;
                    obj["upgradeEditable"]=problem==null&&a.AmplificationType==0&&a.AmplificationValue==0&&!a.InitialAmplification;
                }
            }
            else
            {
                var issue=GmNativeItems.DeleteIssue(db,tx,who.Cid,location,slot,template);
                obj["deletable"]=!who.Active&&issue==null;
                obj["refusal"]=issue??(who.Active?"该专栏需要退出账号后操作。":null);
            }
            return (object)obj;
        }).ToArray();
    }

    private async Task<IResult> EditWebItems(long local,string route,JsonElement input,CancellationToken token)
    {
        if(!Guid.TryParse(Text(input,"requestId"),out var request)||request==Guid.Empty
            ||!long.TryParse(Text(input,"revision"),NumberStyles.None,CultureInfo.InvariantCulture,out var revision))
            return Error("操作缺少请求编号或背包版本，请刷新重试。");
        var row=ReadCharacter(local);
        if(row==null)return NotFound();
        var action=route switch
        {
            "upgrade-item"=>LocalGmItemAction.Upgrade,"equipment-options"=>LocalGmItemAction.Options,
            "clear-inventory"=>LocalGmItemAction.Clear,"delete-item"=>LocalGmItemAction.Delete,
            _=>throw new NotSupportedException()
        };
        bool options=action==LocalGmItemAction.Options;
        LocalGmItemTarget ParseItem(JsonElement item)
        {
            long list=Number(item,options?"list":"listType",-1),slot=Number(item,"slot",-1),
                template=Number(item,options?"itemId":"expectedItemId",-1);
            if(!Guid.TryParse(Text(item,"instanceId"),out var id)||id==Guid.Empty||list is not (0 or 3)
                ||slot is <0 or >32767||template is <1 or >uint.MaxValue)
                throw new InvalidDataException("物品实例或格位无效，请刷新背包后重新选择。");
            return new((byte)list,(ushort)slot,(uint)template,id);
        }
        var targets=action==LocalGmItemAction.Clear
            ?TryGet(input,"items",out var entries)&&entries.ValueKind==JsonValueKind.Array&&entries.GetArrayLength() is >0 and <=500
                ?entries.EnumerateArray().Select(ParseItem).ToArray():throw new InvalidDataException("请勾选 1 至 500 格背包物品。")
            :new[]{ParseItem(input)};
        bool upgrade=action==LocalGmItemAction.Upgrade;
        long level=upgrade?Number(input,"upgradeLevel",-1):0,forge=upgrade?Number(input,"forgingLevel",-1):0;
        if(level is <0 or >31||forge is <0 or >8)return Error("强化范围为 0–31，武器锻造范围为 0–8。");
        var op=new LocalGmItemCommand(row.Account,checked((ushort)local),request,revision,action,[..targets],
            (byte)level,(byte)forge,options?GmNativeItems.ParseOptions(input):null);
        var (first,read)=await operators.RunWebItemsAsync(op,token);
        if(first.Result==LocalGmStatus.Unchanged)return JsonResult(new {success=true,message="物品属性没有变化。"});
        if(first.Result is not (LocalGmStatus.Granted or LocalGmStatus.Replay))
        {
            var error=first.Reason switch
            {
                "gm_revision_changed"=>"背包已变化，请刷新后重新选择。",
                "gm_account_online"=>"同账号正在使用其他角色，请切换到目标角色。",
                _ when first.Result==LocalGmStatus.PersistenceFailure=>"存档写入未确认，请刷新核对。",
                _=>first.Reason??"修改未完成，请刷新核对。"
            };
            return JsonResult(new {error,reason=first.Reason},first.Result==LocalGmStatus.Forbidden?403:first.Result==LocalGmStatus.PersistenceFailure?503:409);
        }
        bool replay=first.Result==LocalGmStatus.Replay;
        string message=replay?"该操作已处理，没有重复执行。":action switch
        {
            LocalGmItemAction.Options=>"装备遴选和残香已保存。",
            LocalGmItemAction.Upgrade=>"装备属性已保存。",
            _=>$"已删除所选的 {targets.Length} 格物品。"
        };
        if(read?.Assets==null)message+="未能回读，请刷新核对，勿重复提交。";
        if(!replay&&first.Apply&&first.Assets is {} assets)
        {
            if(options)message+="词条为原生存档字段，当前游戏服暂不推送词条效果。";
            else if(!await operators.NotifyCommittedAsync(first.Account,
                (ctx,ct)=>LocalAssetsModule.ProjectGameplayAsync(ctx,0,first.Account,assets,ct),token))
                message+="游戏画面未确认刷新，请重新选择角色核对。";
        }
        return JsonResult(new {success=true,message,replay,readBack=read!=null});
    }
}
