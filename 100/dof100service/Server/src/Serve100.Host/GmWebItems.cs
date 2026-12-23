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

    private void AttachEquipmentInstances(SqliteConnection db,SqliteTransaction tx,long local,Identity who,JsonObject body)
    {
        var issue=operators.WebItemIssue(who.Account,checked((ushort)local),who.Active);
        body["online"]=operators.IsCharacterOnline(who.Account,(ushort)local);
        bool missing=(bool?)body["catalogMissing"]==true;
        body["editable"]=!missing&&issue==null;
        if(!missing)body["refusal"]=issue;
        var rows=ReadInstances(db,tx,local);
        var guards=SqliteStateStore.NativeGmSlots(db,tx,who.Cid);
        var entries=body["items"]!.AsArray();
        for(int i=entries.Count-1;i>=0;i--)
        {
            var item=entries[i]!.AsObject();
            int list=(int)item["list"]!,slot=(int)item["slot"]!;
            var row=rows.GetValueOrDefault((list,slot));
            bool hasSaved=missing||item["savedOptions"]!=null;
            if(hasSaved&&row?.Kind is not (LocalItemKind.Equipment or LocalItemKind.Weapon))
            {
                entries.RemoveAt(i);
                continue;
            }
            item["instanceId"]=row?.Id;
            long template=(long)item["itemId"]!;
            if(row==null||row.Template!=template||!guards.TryGetValue((list,slot,template),out var guard)
                ||guard!=null||row.Attributes.Locked||row.Attributes.ExpiresAt is {} end&&end<=DateTimeOffset.UtcNow.ToUnixTimeSeconds())
                item["locked"]=true;
            if(hasSaved&&row!=null)
            {
                var saved=item["savedOptions"]!;
                saved["amplificationValue"]=row.Attributes.AmplificationValue;
                saved["forge"]=row.Attributes.Forge;
                saved["enchant"]=row.Attributes.Enchantment;
                saved["durability"]=row.Attributes.Durability;
                var categories=new JsonArray();
                if(row.Attributes.Mythology is {} myth)
                {
                    saved["mythology"]=JsonSerializer.SerializeToNode(myth.Bytes().Take(myth.Count).Select(n=>(int)n));
                    categories.Add("神话词条");
                }
                if(row.Attributes.MagicSeal is {} seal)saved["seal"]=JsonSerializer.SerializeToNode(seal.Options,Json);
                if((long)saved["option"]!>0||(long)saved["pending"]!>0)categories.Add("圣者遴选");
                if((long)saved["material"]!>0)categories.Add("残香词条");
                item["categories"]=categories;
            }
        }
    }

    // Load the whole view with one native-protection join rather than issuing 1 SELECT per slot.
    private object[] NativeInventory(CharacterRow row)
    {
        using var db=Open();using var tx=db.BeginTransaction(deferred:true);
        var who=Identify(db,tx,row.Id);
        var state=who.Revision!=row.Revision||who.Account!=row.Account?"背包已变化，请刷新。"
            :operators.WebItemIssue(who.Account,(ushort)row.Id,who.Active);
        using var account=Command(db,tx,"SELECT asset_revision FROM s9a1_local_entry_accounts WHERE account=@p0",who.Account);
        string accountRevision=Convert.ToString(account.ExecuteScalar(),CultureInfo.InvariantCulture)!;
        string revision=row.Revision.ToString(CultureInfo.InvariantCulture);
        var locks=new HashSet<(int List,int Slot,long Template)>();
        var guards=SqliteStateStore.NativeGmSlots(db,tx,who.Cid,locks);
        using var profile=JsonDocument.Parse(row.Gameplay);
        var assets=TryGet(profile.RootElement,"SpecialAssets",out var special)?special.Deserialize<LocalSpecialAssetsState>():null;
        var bagCapacity=32+Convert.ToInt32(Scalar(db,tx,"SELECT bag_expansion FROM s9a1_local_entry_characters WHERE id=@p0",row.Id),CultureInfo.InvariantCulture);
        var avatarCapacity=120+(assets?.AvatarExpansion??0);
        var result=new List<object>
        {
            new {itemId=0L,name="金币",listType=0,slot=0L,count=row.Gold,category="金币",quality=0,durability=0,
                instance="",revision,accountRevision,bagCapacity,avatarCapacity,wornManagement=true,equipment=false,deletable=false,manageable=false,refusal=state}
        };
        void Add(string instance,long itemId,int listType,int slot,long count,string kind,string category,
            LocalItemAttributes a,long maxDurability,long stackLimit,bool sealedTemplate,LocalSpecialAsset? special=null,
            long? firstBagSlot=null)
        {
            string? issue=state;
            bool shared=listType is 12 or 44 or 45||listType==0&&slot is >=363 and <=374;
            if(listType==44)issue="请通过活动管理收集栏。";
            if(issue==null&&special==null&&!shared)
                issue=guards.TryGetValue((listType,slot,itemId),out var value)?value:"存档格位已变化，请刷新。";
            bool locked=a.Locked||!shared&&special==null&&locks.Contains((listType,slot,itemId));
            bool expired=a.ExpiresAt is {} end&&end<=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if(locked&&special!=null)issue??="专用物品锁定中。";
            bool ordinaryGear=kind is "Equipment" or "Weapon";
            bool editable=issue==null;
            result.Add(new
            {
                itemId,name="",listType,slot,count,category,firstBagSlot,quality=0,a.Durability,instance,instanceId=instance,kind,
                revision,accountRevision,shared,manageable=editable,onlineEditable=editable,
                equipment=listType==3,deletable=editable&&!locked&&!expired&&listType==0&&!shared,refusal=issue,
                upgradeLevel=a.Reinforcement,forgingLevel=a.Forge,canForge=kind=="Weapon",
                upgradeEditable=editable&&!locked&&!expired&&ordinaryGear&&listType is 0 or 3&&!a.InitialAmplification&&a.AmplificationType==0,
                a.QualitySeed,maxDurability,stackLimit,a.AmplificationType,a.AmplificationValue,a.Enchantment,a.Binding,a.ExpiresAt,
                canSeal=sealedTemplate&&listType!=3,locked,expired,unlockable=editable&&locked&&special==null,
                growth=new {upgrade=a.Reinforcement,forge=a.Forge,amplifyType=a.AmplificationType,
                    amplifyValue=a.AmplificationValue,enchant=a.Enchantment},
                petName=special?.Pet?.Name,satiety=special?.Pet?.Satiety,petLevel=special?.Pet?.Level,
                wornSlot=special?.Template.WornSlot
            });
        }
        using(var cmd=Command(db,tx,"""
            SELECT instance_id,location,slot,count,template_json,attributes_json,0,0,0,0,NULL
              FROM s9a1_local_item_assets WHERE account=@p0 AND (character_id=@p1 OR location IN (12,44,45))
            UNION ALL
            SELECT instance_id,location,slot,1,NULL,attributes_json,template_id,quality_seed,durability,maximum_durability,raw119
              FROM s9a1_local_weapon_assets WHERE account=@p0 AND (character_id=@p1 OR location=12)
            UNION ALL
            SELECT instance_id,0,slot,count,template_json,attributes_json,0,0,0,0,NULL
              FROM s9a1_local_shared_material_assets WHERE account=@p0
            ORDER BY 2,3
            """,who.Account,row.Id))
        using(var r=cmd.ExecuteReader())
        {
            while(r.Read())
            {
                int list=r.GetInt32(1),slot=r.GetInt32(2);
                var attributes=JsonSerializer.Deserialize<LocalItemAttributes>(r.GetString(5));
                if(!r.IsDBNull(4))
                {
                    using var saved=JsonDocument.Parse(r.GetString(4));
                    var t=saved.RootElement;
                    int kind=(int)Number(t,"Kind",1);
                    long firstBagSlot=Number(t,"FirstBagSlot");
                    Add(r.GetString(0),Number(t,"TemplateId"),list,slot,r.GetInt64(3),((LocalItemKind)kind).ToString(),
                        Category(list,kind,firstBagSlot),attributes??new(0,0),Number(t,"MaximumDurability"),Number(t,"StackLimit",1),
                        TryGet(t,"InitialSealed",out var seal)&&seal.ValueKind==JsonValueKind.True,firstBagSlot:firstBagSlot);
                }
                else
                {
                    if(attributes==null&&r[10] is byte[] {Length:119} raw)
                        attributes=new((uint)r.GetInt64(7),(ushort)r.GetInt32(8),raw[10],raw[0x57],raw[19],
                            System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(20)),Binding:raw[13]);
                    using var saved=JsonDocument.Parse(r.GetString(5));
                    bool canSeal=TryGet(saved.RootElement,"FrozenWeaponTemplate",out var t)
                        &&TryGet(t,"InitialSealed",out var seal)&&seal.ValueKind==JsonValueKind.True;
                    Add(r.GetString(0),r.GetInt64(6),list,slot,1,"Weapon",Category(list,0),attributes??new(0,0),
                        r.GetInt32(9),1,canSeal);
                }
            }
        }
        if(assets!=null)
            foreach(var item in assets.Items.OrderBy(x=>x.Location).ThenBy(x=>x.Slot))
                Add(item.InstanceId.ToString("N"),item.Template.TemplateId,item.Location,item.Slot,1,item.Template.Kind.ToString(),
                    item.Location==3?"穿戴":item.Avatar!=null?"时装":"宠物",item.Attributes,item.Template.MaximumDurability,
                    1,item.Template.InitialSealed,item);
        return result.ToArray();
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
        string? backup=null;
        var op=new LocalGmItemCommand(row.Account,checked((ushort)local),request,revision,action,[..targets],
            (byte)level,(byte)forge,options?GmNativeItems.ParseOptions(input):null)
        {
            SavePrevious=action is LocalGmItemAction.Delete or LocalGmItemAction.Clear
                ?(db,tx)=>backup=SaveItemRestorePoint((SqliteConnection)db,(SqliteTransaction)tx,local,false):null
        };
        var (first,read)=await operators.RunWebItemsAsync(op,token);
        if(first.Result==LocalGmStatus.Unchanged)return JsonResult(new {success=true,message="物品属性没有变化。"});
        if(first.Result is not (LocalGmStatus.Granted or LocalGmStatus.Replay))
        {
            var error=first.Reason switch
            {
                "gm_revision_changed"=>"背包已变化，请刷新后重新选择。",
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
        if(backup!=null)message+=" 恢复点：runtime/gm-restore/"+backup;
        if(read?.Assets==null)message+="未能回读，请刷新核对，勿重复提交。";
        if(!replay&&first.Apply&&first.Assets is {} assets)
        {
            if(options)message+="重新选择角色后在装备上显示。";
            else if(!await operators.NotifyCommittedAsync(first.Account,
                (ctx,ct)=>LocalAssetsModule.ProjectGameplayAsync(ctx,0,first.Account,assets,ct),token))
                message+="游戏画面未确认刷新，请重新选择角色核对。";
        }
        return JsonResult(new {success=true,message,replay,readBack=read!=null});
    }
}
