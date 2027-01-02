using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Host;

public sealed partial class GmWebService
{
    internal LocalWeaponSkinCatalog? WeaponSkinCatalog {get;init;}

    internal static LocalGmItemCommand ParseInventoryEdit(string account,ushort local,JsonElement body)
    {
        long Version(string field)=>long.TryParse(Text(body,field),NumberStyles.None,CultureInfo.InvariantCulture,out var v)
            ?v:Number(body,field,-1);
        long revision=Version("revision"),accountRevision=Version("accountRevision");
        if(revision<0||accountRevision<0||!Guid.TryParse(Text(body,"requestId"),out var request)||request==Guid.Empty)
            throw new InvalidDataException("缺少背包或账号版本、操作编号，请刷新后再试。");
        var action=Text(body,"action")??"";
        uint? Arg(string key,uint min=0,uint max=uint.MaxValue)
        {
            if(!TryGet(body,key,out var raw))return null;
            if(raw.ValueKind!=JsonValueKind.Number||!raw.TryGetUInt32(out var value)||value<min||value>max)
                throw new InvalidDataException($"{key} 应为 {min} 到 {max} 之间的整数。");
            return value;
        }
        var rows=ImmutableArray.CreateBuilder<LocalGmItemTarget>();
        if(TryGet(body,"items",out var selected))
        {
            if(selected.ValueKind!=JsonValueKind.Array||selected.GetArrayLength()>500)
                throw new InvalidDataException("一次最多选择 500 格。");
            foreach(var row in selected.EnumerateArray())
            {
                long list=Number(row,"listType",-1),slot=Number(row,"slot",-1),template=Number(row,"expectedItemId",-1);
                if(list is not (0 or 1 or 2 or 3 or 7 or 12 or 38 or 45)||slot is <0 or >32767||template is <1 or >uint.MaxValue
                    ||!Guid.TryParse(Text(row,"instanceId"),out var id)||id==Guid.Empty)
                    throw new InvalidDataException("所选物品实例或格位无效，请刷新后再试。");
                rows.Add(new((byte)list,(ushort)slot,(uint)template,id));
            }
        }
        ImmutableArray<uint> ids=[];
        if(TryGet(body,"itemIds",out var batch))
        {
            if(action!="add"||TryGet(body,"itemId",out _)||batch.ValueKind!=JsonValueKind.Array||batch.GetArrayLength() is <1 or >15)
                throw new InvalidDataException("搭配发放每次支持 1–15 件。");
            ids=[..batch.EnumerateArray().Select(item=>item.ValueKind==JsonValueKind.Number&&item.TryGetUInt32(out var id)&&id!=0
                ?id:throw new InvalidDataException("请检查搭配中的物品 ID。"))];
        }
        else if(Arg("itemId",1) is {} item)ids=[item];
        var edit=new LocalGmInventoryEdit(action,accountRevision,ids,(byte)(Arg("destination",0,12)??0),
            (ushort?)Arg("slot",0,32767),Arg("count",1),(byte?)Arg("upgradeLevel",0,31),(byte?)Arg("forgingLevel",0,8),
            (ushort?)Arg("durability",0,65535),Arg("qualitySeed",1,999999998),(byte?)Arg("amplificationType",0,4),
            (ushort?)Arg("amplificationValue",0,65535),Arg("enchantment"),(byte?)Arg("binding",0,1),Text(body,"petName"),
            (byte?)Arg("satiety",0,100));
        if(Arg("raiseOnly",0,1)==1)edit=edit with {RaiseOnly=true};
        if(Arg("skinWeapon",1) is {} weapon)
        {
            if(action!="add"||ids.Length!=1||LocalWeaponSkinRules.RecipeFor(ids[0])==0
                ||edit.Destination!=0||edit.Count!=1||TryGet(body,"avatarAbility",out _))
                throw new InvalidDataException("请选择一件武器和一张外观卡，直接发到背包。");
            edit=edit with {SkinWeapon=weapon};
        }
        if(Arg("avatarAbility",0,254) is {} ability)edit=edit with {AvatarAbility=(byte)ability};
        if(Arg("enchantLevel",0,255) is {} enchantLevel)edit=edit with {EnchantLevel=(byte)enchantLevel};
        if(action=="graduate")
        {
            if(Arg("graduationMode",1,4) is not {} mode||rows.Count is <1 or >13||rows.Any(row=>row.List!=3)
                ||edit.Destination!=0||edit.Slot!=null||edit.EnchantLevel!=null)
                throw new InvalidDataException("请选择伤害类型及穿戴中的装备。");
            edit=edit with {GraduationMode=(byte)mode};
        }
        if(action is not ("add" or "replace" or "update" or "move" or "copy" or "delete" or "unlock" or "unequip" or "graduate")
            ||action=="add"&&rows.Count!=0||action!="add"&&rows.Count==0
            ||(action is "add" or "replace")!=(!ids.IsEmpty)
            ||action is not ("add" or "replace" or "update")&&edit.Count!=null
            ||action!="update"&&(edit.Gear||edit.PetName!=null||edit.Satiety!=null||edit.Durability!=null
                ||edit.QualitySeed!=null||edit.Binding!=null)
            ||edit.Destination is not (0 or 2 or 12))
            throw new InvalidDataException("请重新选择操作、物品和目标栏。");
        if(TryGet(body,"autoBag",out var autoBag))
            edit=edit with {AutoBag=autoBag.ValueKind switch
            {
                JsonValueKind.True=>true,JsonValueKind.False=>false,
                _=>throw new InvalidDataException("自动入包参数无效。")
            }};
        if(TryGet(body,"equipment",out var gear))
        {
            if(gear.ValueKind!=JsonValueKind.Object||action!="add"||ids.Length!=1||edit.AutoBag||edit.Destination!=0||edit.Slot!=null
                ||edit.SkinWeapon!=null||edit.AvatarAbility!=null||edit.Count>1)
                throw new InvalidDataException("请向背包发放单件普通装备。");
            if(ParseMailGrant(body,out var grant) is {} error)throw new InvalidDataException(error);
            edit=edit with {Upgrade=grant.Reinforcement,Forge=grant.Forging,AmplificationType=grant.Amplification};
        }
        return new(account,local,request,revision,LocalGmItemAction.Manage,rows.ToImmutable()){Edit=edit};
    }

    private async Task<LocalGmInventoryEdit> PrepareInventoryProducts(LocalGmInventoryEdit edit,CancellationToken token)
    {
        if(edit.ItemIds.IsEmpty)return edit;
        await prepareGate.WaitAsync(token);
        try
        {
            foreach(uint id in edit.ItemIds.Distinct())
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if(edit.SkinWeapon is {} weapon)
                    {
                        var recipe=WeaponSkinCatalog?.Prepare(weapon,LocalWeaponSkinRules.RecipeFor(id)).Recipe;
                        if(recipe is null||recipe.Product.TemplateId!=id)throw new InvalidDataException();
                        edit=edit with {Templates=edit.Templates.Add(id,recipe.Product)};
                        continue;
                    }
                    items.PrepareGm(id);
                    if(items.GetGm(id) is {} template)
                        edit=edit with {Templates=edit.Templates.Add(id,template)};
                    else if(commerce is LocalCommerceCatalog catalog)
                    {
                        catalog.PrepareGmSpecialItem(id);
                        if(catalog.FindGmSpecialItem(id) is not {} product)throw new InvalidDataException();
                        edit=edit with {Products=edit.Products.Add(id,product)};
                    }
                    else throw new InvalidDataException();
                }
                catch(Exception e) when(e is IOException or KeyNotFoundException or OverflowException or InvalidDataException)
                {
                    if(edit.SkinWeapon is {} weapon)
                        throw new InvalidDataException($"武器 #{weapon} 不在本服可用外观目录内，或外观卡模板不完整。",e);
                    throw new InvalidDataException($"找不到物品 #{id} 的完整模板，整批未发放。",e);
                }
            }
            if(edit.Gear)
            {
                var t=edit.Templates.GetValueOrDefault(edit.ItemIds[0]);
                if(t is null||t.Kind==LocalItemKind.Stackable
                    ||(t.PvfGiftItem||t.CashPackage||t.CashPackageReward)&&(edit.Upgrade>0||edit.Forge>0))
                    throw new InvalidDataException("仅普通装备支持打造属性。");
                if(edit.AmplificationType is >0)
                {
                    if(operators.AmplificationRefusal(t,edit.AmplificationType.Value,out var value) is {} reason)
                        throw new InvalidDataException(reason);
                    edit=edit with {AmplificationValue=value};
                }
            }
            if(equipmentCraft is not null && edit.Action=="add" && edit.ItemIds.Length==1
                && edit.Templates.TryGetValue(edit.ItemIds[0],out var candidate) && candidate.Kind==LocalItemKind.Stackable)
            {
                var enchant=equipmentCraft.FindEnchant(candidate.TemplateId);
                if(enchant is not null && !enchant.UpgradeLevels.IsDefaultOrEmpty)
                {
                    byte level=edit.EnchantLevel ?? enchant.UpgradeLevels.Max();
                    if(!enchant.UpgradeLevels.Contains(level))
                        throw new InvalidDataException("宝珠等级不在可用范围内。");
                    var template=candidate;
                    if(level>0)template=template with {StackLimit=1,EnchantStageLimit=enchant.UpgradeLevels.Max()};
                    edit=edit with {EnchantLevel=level,Templates=edit.Templates.SetItem(candidate.TemplateId,template)};
                }
                else if(edit.EnchantLevel is not null)
                    throw new InvalidDataException("该物品不支持附魔等级。");
            }
            else if(edit.EnchantLevel is not null)
                throw new InvalidDataException("仅单件发放的附魔宝珠支持宝珠等级。");
            return edit;
        }
        finally{prepareGate.Release();}
    }

    private async Task<IResult> ManageItems(long id,HttpContext context,CancellationToken token)
    {
        if(!NativeEditing)return Error(UnsupportedOperation,501,true);
        try
        {
            if(id is <1 or >ushort.MaxValue||ReadCharacter(id) is not {} row)return NotFound();
            if(await ReadJsonAsync(context,token) is not {ValueKind:JsonValueKind.Object} input)return Error("物品操作参数无效。");
            var op=ParseInventoryEdit(row.Account,(ushort)id,input);
            var edit=await PrepareInventoryProducts(op.Edit!,token);
            if(edit.Action=="graduate")
            {
                if(equipmentCraft==null)return Error("当前服务端未加载附魔目录。");
                edit=edit with {Graduation=LocalGraduationEnchant.Prepare(equipmentCraft,op.Items,edit.GraduationMode)};
            }
            string? backup=null;
            bool shared=edit.Destination==12||op.Items.Any(x=>x.List is 12 or 45||x.List==0&&x.Slot is >=363 and <=374)
                ||edit.Templates.Values.Any(x=>x.AccountCommonInventory||LocalSharedMaterialRules.TrySlot(x.TemplateId,out _));
            op=op with {Edit=edit,SavePrevious=edit.Action is "add" or "copy" or "graduate"?null:
                (db,tx)=>backup=SaveItemRestorePoint((SqliteConnection)db,(SqliteTransaction)tx,id,shared)};
            var (first,read)=await operators.RunWebValueAsync(op,token);
            if(first.Result==LocalGmStatus.Unchanged)return JsonResult(new {success=true,message=edit.Action=="graduate"
                ?"没有需要更换附魔的合格装备。":"物品属性未变化。"});
            if(first.Result==LocalGmStatus.PersistenceFailure)return Error("未能确认存档写入，请刷新核对。",503);
            if(first.Result is not (LocalGmStatus.Granted or LocalGmStatus.Replay))
            {
                string? reason=first.Result==LocalGmStatus.LeaseLost?"gm_revision_changed":first.Reason;
                if(reason=="Asset destination category is full")
                    return JsonResult(new {error="对应栏位空间不足，整笔未发放。",reason="cargo_full"},409);
                if(edit.Action=="add"&&reason=="Carried inventory weight would exceed the character limit")
                    return JsonResult(new {error="超过角色负重上限，整笔未发放。",reason="weight_limit"},409);
                if(reason is "gm_revision_changed" or "Carried inventory weight would exceed the character limit"
                    or "Destination container is full")return CargoError(reason);
                string error=reason is {Length:>0}&&reason[0]>127?reason:"未通过物品规则校验，请核对类别、目标格、数量及属性。";
                return JsonResult(new {error,reason},409);
            }
            bool replay=first.Result==LocalGmStatus.Replay;
            string message=replay?"该操作已处理，没有重复执行。":edit.Action switch
            {
                "add"=>$"已添加 {(long)(edit.Count??1)*edit.ItemIds.Length} 件物品。",
                "update"=>$"已修改 {op.Items.Length} 格物品。",
                "graduate"=>"已为符合条件的穿戴装备应用毕业附魔。锁定、过期或不支持附魔的装备已跳过。",
                "unlock"=>$"已解除 {op.Items.Length} 格物品的装备锁及位置锁。",
                "unequip"=>$"已卸下 {op.Items.Length} 件物品，放回对应背包。",
                "delete"=>$"已删除 {op.Items.Length} 格物品。",
                "copy"=>$"已复制 {op.Items.Length} 格物品。",
                "move"=>$"已转移 {op.Items.Length} 格物品。",
                _=>"已替换原格物品。"
            };
            if(backup!=null)message+=" 恢复点：runtime/gm-restore/"+backup;
            if(read?.Assets==null)message+=" 回读未确认，请刷新核对。";
            if(!replay&&!await operators.ProjectItemsAsync(op,shared))
                message+="物品已保存，游戏界面刷新未确认。";
            return JsonResult(new {success=true,message,backup,replay,readBack=read?.Assets!=null});
        }
        catch(InvalidDataException ex){return Error(ex.Message,409);}
        catch(Exception ex) when(ex is IOException or InvalidOperationException or JsonException or SqliteException or OverflowException)
        {
            log.LogWarning(ex,"GmInventoryWriteFailed {Character}",id);
            return Error("未能确认物品操作，请刷新核对。",503);
        }
    }
}
