using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

// Only the host prepares templates. The client supplies IDs, never an asset core, UID or product definition.
public sealed record LocalGmInventoryEdit(string Action,long AccountRevision,ImmutableArray<uint> ItemIds,
    byte Destination=0,ushort? Slot=null,uint? Count=null,byte? Upgrade=null,byte? Forge=null,ushort? Durability=null,
    uint? QualitySeed=null,byte? AmplificationType=null,ushort? AmplificationValue=null,uint? Enchantment=null,
    byte? Binding=null,string? PetName=null,byte? Satiety=null)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] public bool RaiseOnly {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] public bool AutoBag {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public uint? SkinWeapon {get;init;}
    // 附魔宝珠发放等级；宿主按 PVF 附魔卡等级集合校验，未指定时取最高等级。
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public byte? EnchantLevel {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] public byte GraduationMode {get;init;}
    [JsonIgnore] public ImmutableDictionary<uint,LocalGraduationEnchant> Graduation {get;init;}=ImmutableDictionary<uint,LocalGraduationEnchant>.Empty;
    [JsonIgnore] public DateTimeOffset Created {get;init;}=DateTimeOffset.UtcNow;
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public byte? AvatarAbility {get;init;}
    [JsonIgnore] public ImmutableDictionary<uint,LocalItemTemplate> Templates {get;init;}=ImmutableDictionary<uint,LocalItemTemplate>.Empty;
    [JsonIgnore] public ImmutableDictionary<uint,LocalGiftSpecialProduct> Products {get;init;}=ImmutableDictionary<uint,LocalGiftSpecialProduct>.Empty;
    [JsonIgnore] public bool Gear=>Upgrade!=null||Forge!=null||AmplificationType!=null||AmplificationValue!=null||Enchantment!=null;
}

internal static class LocalGmInventory
{
    internal static LocalAssetsSnapshot Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalGmItemCommand op,out LocalCharacter character)
    {
        character=account.Selected!;
        var edit=op.Edit??throw new InvalidDataException("缺少操作内容。");
        if(before.AccountRevision!=edit.AccountRevision)throw new InvalidDataException("gm_revision_changed");
        bool create=edit.Action is "add" or "replace";
        if(op.OperationId==Guid.Empty||op.Items.IsDefault||op.Items.Length>500||op.Options!=null||op.Upgrade!=0||op.Forge!=0
            ||edit.Action is not ("add" or "delete" or "move" or "copy" or "replace" or "update" or "unlock" or "unequip" or "graduate")
            ||edit.Action=="graduate"&&(edit.GraduationMode is <1 or >4||op.Items.Length>13)
            ||edit.RaiseOnly&&(edit.Action!="update"||edit.Upgrade==null&&edit.Forge==null&&edit.AmplificationValue==null)
            ||edit.ItemIds.IsDefault||edit.ItemIds.Length>15||create!=(!edit.ItemIds.IsEmpty)
            ||edit.Destination is not (0 or 2 or 12)||edit.Count==0
            ||(edit.Action=="add")!=op.Items.IsEmpty
            ||edit.Action=="replace"&&(op.Items.Length!=1||edit.ItemIds.Length!=1)
            ||edit.Slot!=null&&(edit.ItemIds.Length>1||op.Items.Length>1)
            ||edit.ItemIds.Length>1&&edit.Count>1
            ||edit.Action is "unlock" or "unequip"&&(edit.Destination!=0||edit.Slot!=null||edit.Count!=null))
            throw new InvalidDataException("操作参数错误，请重新选择物品及目标格。");
        if(edit.AvatarAbility is {} choice&&(!create||edit.ItemIds.Length!=1
            ||!edit.Products.TryGetValue(edit.ItemIds[0],out var chosenAvatar)||chosenAvatar.Template.Kind!=LocalSpecialItemKind.Avatar
            ||choice==255||!chosenAvatar.Abilities.TryGetValue(choice,out ushort jobs)||(jobs&chosenAvatar.Template.UsableJobs)==0))
            throw new InvalidDataException("请选择该时装支持的属性。");

        // 自动入包共用游戏的叠加、分格和共享材料固定栏规则。物品管理中添加新实例仍走原路径。
        if(edit.AutoBag)
        {
            uint quantity=edit.Count??1;
            if(edit is not {Action:"add",Destination:0,Slot:null,SkinWeapon:null,ItemIds.Length:1}
                ||!edit.Templates.TryGetValue(edit.ItemIds[0],out var stack)||stack.TemplateId!=edit.ItemIds[0]
                ||stack.Kind!=LocalItemKind.Stackable||edit.Gear||stack.FateCollection||quantity>500L*LocalItemRules.StackCapacity(stack))
                throw new InvalidDataException("该道具不支持当前发放方式或数量超过上限。");
            if(edit.EnchantLevel is {} beadLevel && beadLevel!=0)
            {
                var leveled=ImmutableArray.CreateBuilder<LocalAssetGrant>(checked((int)quantity));
                for(uint i=0;i<quantity;i++)
                    leveled.Add(LocalMonsterCardRules.RankedGrant(LocalGiftBoxRules.Grant(stack,1,edit.Created),
                        beadLevel,stack.EnchantStageLimit));
                return LocalAssetMutations.PlanGrant(account,before,leveled.ToArray());
            }
            return LocalAssetMutations.PlanGrant(account,before,LocalGiftBoxRules.Grant(stack,quantity,edit.Created));
        }

        var old=LocalItemRules.All(before);
        var rows=old.ToList();
        var state=character.Gameplay.SpecialAssets;
        var special=state.Items.ToList();
        var occupied=rows.Select(x=>(x.Location,x.Slot)).Concat(special.Select(x=>(x.Location,x.Slot))).ToHashSet();
        var seen=new HashSet<Guid>();
        ushort Free(byte list,int first,int last,ushort? slot)
        {
            if(slot is {} s)
            {
                if(s<first||s>last||!occupied.Add((list,s)))throw new InvalidDataException("目标格已占用、未开启或与物品类别不匹配。");
                return s;
            }
            for(int i=first;i<=last;i++)if(occupied.Add((list,(ushort)i)))return (ushort)i;
            if(edit.Action=="add"&&edit.Destination==0)throw new InvalidDataException(LocalAssetMutations.DestinationFullReason);
            throw new InvalidDataException("目标栏位未开通或已满，请先扩容或清理。");
        }
        void Place(LocalItemAsset item,byte destination,ushort? slot)
        {
            var t=item.Template;
            if(destination==3&&slot is {} worn)
            {
                var equipped=item with {Location=3,Slot=worn};
                if(!LocalItemRules.WearSlot(equipped)||!LocalAssetsRules.WearerAllows(account,equipped,worn,edit.Created.ToUnixTimeSeconds(),true))
                    throw new InvalidDataException("新装备与原穿戴部位、职业或等级不符。原装备已保留。");
                LocalItemRules.Validate(equipped,before,pending:true);
                rows.Add(equipped);
                return;
            }
            if(t.FateCollection||destination is 2 or 12&&(t.AccountCommonInventory||t.PetConsumable)
                ||destination==12&&t.TemplateId==LocalWeaponSkinRules.CharacterSkin)
                throw new InvalidDataException("该道具不支持放入所选容器。");
            byte list=destination==0?t.AccountCommonInventory?(byte)45:LocalItemRules.BagLocation(t):destination;
            int first=list is 2 or 12 or 45?0:LocalItemRules.BagFirstSlot(t);
            int last=list switch {2=>before.PersonalCargoCapacity-1,12=>before.AccountCargoCapacity-1,
                45=>LocalItemRules.CommonInventorySlotCount-1,_=>LocalItemRules.BagLastSlot(t,before)};
            if(LocalSharedMaterialRules.TrySlot(t.TemplateId,out var fixedSlot))
            {
                if(list!=0||!LocalSharedMaterialRules.Plain(item))
                    throw new InvalidDataException("共享材料只能放入背包固定栏。");
                first=last=fixedSlot;
            }
            var placed=item with {Location=list,Slot=Free(list,first,last,slot)};
            if(edit.Action=="add"&&edit.Gear)placed=Update(placed,edit,before);
            else LocalItemRules.Validate(placed,before,pending:true);
            rows.Add(placed);
        }
        void PlaceSpecial(LocalSpecialAsset item,byte destination,ushort? slot)
        {
            if(destination==3&&slot is {} worn)
            {
                var t=item.Template;
                if(!LocalSpecialAssetsRules.FitsWornSlot(t,worn)||(t.UsableJobs&(1<<account.Selected!.Job))==0
                    ||!LocalPremiumRules.AllowsLevel(account,t.MinimumLevel,t.Kind==LocalSpecialItemKind.Avatar,edit.Created)
                    ||worn==11&&!account.Selected.Gameplay.AuraSkinUnlocked||worn==33&&!account.Selected.Gameplay.PetSkinUnlocked)
                    throw new InvalidDataException("新物品与穿戴部位、职业或等级不符。原物品已保留。");
                special.Add(item with {Location=3,Slot=worn});
                return;
            }
            var bag=LocalSpecialAssetsRules.Bag(item.Template.Kind,state.AvatarExpansion);
            if(destination!=0&&destination!=bag.List)throw new InvalidDataException("时装、宠物和宠物装备只能放入对应专用栏。");
            special.Add(item with {Location=bag.List,Slot=Free(bag.List,bag.First,bag.Last,slot)});
        }
        var moved=before;
        foreach(var target in op.Items)
        {
            const string changed="所选物品已变化、重复选择或不在原格位，请刷新后重试。";
            if(target.InstanceId==Guid.Empty||!seen.Add(target.InstanceId))throw new InvalidDataException(changed);
            var row=old.FirstOrDefault(x=>x.InstanceId==target.InstanceId);
            var sp=state.Items.FirstOrDefault(x=>x.InstanceId==target.InstanceId);
            if((row?.Template.TemplateId??sp?.Template.TemplateId)!=target.Template
                ||(row?.Location??sp?.Location)!=target.List||(row?.Slot??sp?.Slot)!=target.Slot)
                throw new InvalidDataException(changed);
            if(target.List==44)throw new InvalidDataException("活动收集栏请在对应活动中管理。");
            var a=row?.Attributes??sp!.Attributes;
            if(edit.Action=="graduate")
            {
                if(row is not {Location:3}||row.Template.Kind==LocalItemKind.Stackable)
                    throw new InvalidDataException("毕业附魔只能用于穿戴中的装备。");
                if(!edit.Graduation.TryGetValue(target.Template,out var preset)
                    ||preset.Equipment.TargetEquipmentSlot!=row.Slot||preset.Equipment.ResourceHash!=row.Template.ResourceHash
                    ||preset.Bead.BeadTemplateId!=LocalGraduationEnchant.BeadFor(row.Slot,edit.GraduationMode)
                    ||!preset.Bead.Allows(preset.Equipment,character.Level)||a.PinnedForSort||a.ExpiresAt<=edit.Created.ToUnixTimeSeconds()
                    ||a.PendingChangeAbility!=0||!LocalEquipmentCraftRules.UpgradeShape(row))continue;
                rows[rows.IndexOf(row)]=Update(row,edit with {Enchantment=preset.Bead.CardTemplateId,
                    EnchantLevel=preset.Bead.UpgradeLevels.Max()},before);
                continue;
            }
            if(a.PinnedForSort&&(row==null||edit.Action is not ("update" or "unlock")))
                throw new InvalidDataException("请先选择「解锁」解除物品保护。修改属性无需解锁。");
            if(a.ExpiresAt is {} end&&end<=edit.Created.ToUnixTimeSeconds()&&edit.Action is not ("delete" or "unlock" or "unequip" or "replace"))
                throw new InvalidDataException("该物品已过期，可以直接删除或替换。");
            switch(edit.Action)
            {
                case "unlock":
                    if(row==null||!a.PinnedForSort)throw new InvalidDataException("物品未锁定或锁状态已更新，请刷新。");
                    rows[rows.IndexOf(row)]=row with {Attributes=a with {Locked=false,NativeSortLocked=false,NativeLockOverlay=false}};
                    break;
                case "unequip":
                    if(target.List!=3)throw new InvalidDataException("请选择正在穿戴的物品。");
                    if(row!=null){rows.Remove(row);Place(row,0,null);}
                    else {special.Remove(sp!);PlaceSpecial(sp!,0,null);}
                    break;
                case "replace":
                case "delete":
                    occupied.Remove((target.List,target.Slot));
                    if(row!=null)rows.Remove(row);else special.Remove(sp!);
                    break;
                case "update":
                    if(row!=null)rows[rows.IndexOf(row)]=Update(row,edit,before);
                    else special[special.IndexOf(sp!)]=UpdateSpecial(sp!,edit);
                    break;
                case "copy":
                    if(row!=null)Place(row with {InstanceId=Guid.Empty},edit.Destination,edit.Slot);
                    else PlaceSpecial(sp! with {InstanceId=Guid.Empty,
                        Avatar=sp!.Avatar is {} avatar?avatar with {DetailId=Guid.Empty}:null,
                        Pet=sp.Pet is {} pet?pet with {DetailId=Guid.Empty,NativeSerial=0}:null,
                        Artifact=sp.Artifact is {} artifact?artifact with {DetailId=Guid.Empty}:null},edit.Destination,edit.Slot);
                    break;
                case "move":
                    if(row==null||target.List is not (0 or 2 or 12)||LocalSharedMaterialRules.IsShared(row))
                        throw new InvalidDataException("请选择背包、仓库或金库中的普通物品。");
                    if(row.Location==edit.Destination&&edit.Slot==null)throw new InvalidDataException("同栏移动请指定目标格。");
                    moved=LocalAssetsRules.PlanContainerMove(account,moved,new(0,row.Location,row.Slot,
                        row.Template.TemplateId,0,edit.Destination,edit.Slot??ushort.MaxValue,0,0,uint.MaxValue,0,0)).Next
                        with {Revision=before.Revision,LastMove=null};
                    break;
            }
        }
        if(edit.Action=="move")return moved;

        uint seed=BitConverter.ToUInt32(op.OperationId.ToByteArray(),0);
        uint NextQuality()=>1+seed++%999_999_998;
        foreach(var id in edit.ItemIds)
        {
            byte destination=edit.Action=="replace"?op.Items[0].List:edit.Destination;
            ushort? slot=edit.Action=="replace"?op.Items[0].Slot:edit.Slot;
            uint count=edit.Count??1;
            if(edit.Templates.TryGetValue(id,out var t)&&t.TemplateId==id)
            {
                if(destination==1)throw new InvalidDataException("替换物品不属于原栏位。");
                uint capacity=LocalItemRules.StackCapacity(t);
                if(capacity==0||slot!=null&&count>capacity||count>500L*capacity)
                    throw new InvalidDataException("数量超过单格或单次发放上限。");
                while(count>0)
                {
                    uint take=Math.Min(count,capacity);
                    var grant=LocalGiftBoxRules.Grant(t,take,edit.Created,NextQuality());
                    var item=LocalBindingOnWearRules.Acquire(new LocalItemAsset(Guid.Empty,t,take,0,0,grant.Attributes,grant.Raw119,[]));
                    if(edit.EnchantLevel is {} beadLevel && beadLevel!=0 && t.Kind==LocalItemKind.Stackable)
                        item=item with {Attributes=item.Attributes with {EnchantUpgradeCount=beadLevel},Raw119=item.Raw119.SetItem(18,beadLevel)};
                    if(edit.SkinWeapon is {} weapon)
                    {
                        if(weapon==0||LocalWeaponSkinRules.RecipeFor(id)==0||take!=1||edit.ItemIds.Length!=1||edit.Action!="add")
                            throw new InvalidDataException("武器外观卡的模板或数量不正确。");
                        item=LocalWeaponSkinRules.SetAppearance(item,weapon);
                    }
                    Place(item,destination,slot);
                    count-=take;
                }
            }
            else if(edit.Products.TryGetValue(id,out var product)&&product.Template.TemplateId==id)
            {
                if(count>255||count>1&&slot!=null)throw new InvalidDataException("专用物品最多 255 件，指定位置时限 1 件。");
                byte ability=product.Template.Kind==LocalSpecialItemKind.Avatar
                    ?edit.AvatarAbility??product.Abilities.Where(x=>x.Key!=255&&(x.Value&product.Template.UsableJobs)!=0)
                        .Select(x=>x.Key).Order().FirstOrDefault((byte)255):(byte)0;
                for(int i=0;i<count;i++)
                {
                    var g=LocalGiftSpecialRewards.Create(product,ability,edit.Created,NextQuality());
                    PlaceSpecial(LocalBindingOnWearRules.Unseal(new LocalSpecialAsset(Guid.Empty,g.Template,0,0,
                        g.Attributes,g.Core153,g.Avatar,g.Pet,g.Artifact)),destination,slot);
                }
            }
            else throw new InvalidDataException($"未准备物品 {id} 的完整模板。");
        }
        var nextState=state with {Items=[..special]};
        LocalSpecialAssetsRules.Validate(nextState,pending:true);
        var next=LocalItemRules.WithItems(before,rows);
        if(LocalSpecialAssetsRules.SameState(state,nextState))
        {
            if(LocalItemRules.SameAssets(before,next))return before;
        }
        else character=character with {Gameplay=character.Gameplay with {SpecialAssets=nextState}};
        LocalAssetCarryingRules.ValidateTransition(account,before,next,character);
        return next;
    }

    private static LocalItemAsset Update(LocalItemAsset row,LocalGmInventoryEdit edit,LocalAssetsSnapshot before)
    {
        var a=row.Attributes;
        var t=row.Template;
        if(edit.Satiety!=null||edit.PetName!=null||edit.Binding>1||edit.Binding==1&&(!t.InitialSealed||row.Location==3))
            throw new InvalidDataException("所选物品不支持该属性或封装状态。");
        if(t.Kind==LocalItemKind.Stackable)
        {
            if(edit.Gear||edit.QualitySeed!=null||edit.Durability!=null||edit.Count>LocalItemRules.StackCapacity(t))
                throw new InvalidDataException("堆叠数量超过模板上限，或包含不适用的装备属性。");
            row=row with {Count=edit.Count??row.Count};
        }
        else
        {
            if(edit.Count>1||edit.Upgrade>31||edit.Forge>8||edit.Forge>0&&t.Kind!=LocalItemKind.Weapon
                ||edit.Durability>t.MaximumDurability||edit.QualitySeed is 0 or >=999999999)
                throw new InvalidDataException("请检查强化、锻造、耐久度和品级种子范围。");
            if(edit.RaiseOnly)
            {
                if(edit.Upgrade<=a.Reinforcement)edit=edit with {Upgrade=null};
                if(edit.Forge<=a.Forge)edit=edit with {Forge=null};
                if(edit.AmplificationValue<=a.AmplificationValue||edit.AmplificationValue==null)
                    edit=edit with {AmplificationType=null,AmplificationValue=null};
            }
            bool amplify=edit.AmplificationType!=null||edit.AmplificationValue!=null;
            byte type=edit.AmplificationType??a.AmplificationType;
            ushort value=edit.AmplificationValue??a.AmplificationValue;
            if(amplify&&(type>4||!LocalItemAmplificationRules.Complete(type,value)))
                throw new InvalidDataException("增幅类型为 0 时数值须为 0，类型 1–4 须设置正数。");
            a=a with {Reinforcement=edit.Upgrade??a.Reinforcement,Forge=edit.Forge??a.Forge,
                Durability=edit.Durability??a.Durability,QualitySeed=edit.QualitySeed??a.QualitySeed,
                AmplificationType=type,AmplificationValue=value,
                InitialAmplification=edit.Action=="add"?type!=0:!amplify&&a.InitialAmplification,
                Enchantment=edit.Enchantment??a.Enchantment,
                EnchantUpgradeCount=edit.Action=="graduate"?edit.EnchantLevel!.Value:
                    edit.Enchantment!=null&&edit.Enchantment!=a.Enchantment?(byte)0:a.EnchantUpgradeCount,
                RandomTitleEnchant=edit.Enchantment is >0?0:a.RandomTitleEnchant};
        }
        var raw=row.Raw119.ToArray();
        if(edit.Binding is {} seal){a=a with {Binding=seal};raw[13]=seal;}
        if(edit.Upgrade!=null)raw[10]=a.Reinforcement;
        if(edit.Forge!=null)raw[0x57]=a.Forge;
        if(edit.Enchantment!=null){BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(14),a.Enchantment);raw[18]=a.EnchantUpgradeCount;
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(97),a.RandomTitleEnchant);}
        if(edit.AmplificationType!=null||edit.AmplificationValue!=null)
        {
            raw[19]=a.VisibleAmplificationType;
            BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(20),a.VisibleAmplificationValue);
        }
        var result=row with {Attributes=a,Raw119=[..raw]};
        LocalItemRules.Validate(result,before,pending:edit.Action=="add");
        return result;
    }

    private static LocalSpecialAsset UpdateSpecial(LocalSpecialAsset row,LocalGmInventoryEdit edit)
    {
        if(edit.Gear||edit.Count>1||edit.Binding>1||edit.Binding==1&&(!row.Template.InitialSealed||row.Location==3)
            ||edit.QualitySeed is 0 or >=999999999||edit.Durability>row.Template.MaximumDurability
            ||edit.Durability!=null&&row.Artifact==null||edit.QualitySeed!=null&&row.Pet!=null
            ||edit.Satiety>100||(edit.PetName!=null||edit.Satiety!=null)&&row.Pet==null)
            throw new InvalidDataException("专用栏属性无效，请检查物品类型和数值。");
        var pet=row.Pet;
        if(pet!=null)
        {
            if(edit.PetName!=null)LocalPetRenameRules.RequireName(edit.PetName);
            pet=pet with {Name=edit.PetName??pet.Name,Satiety=edit.Satiety??pet.Satiety};
        }
        var a=row.Attributes with {QualitySeed=edit.QualitySeed??row.Attributes.QualitySeed,
            Durability=edit.Durability??row.Attributes.Durability,Binding=edit.Binding??row.Attributes.Binding};
        var core=row.Core153.ToArray();
        if(edit.Binding!=null)core[13]=a.Binding;
        if(edit.QualitySeed!=null)BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(6),a.QualitySeed);
        if(edit.Durability!=null)BinaryPrimitives.WriteUInt16LittleEndian(core.AsSpan(11),a.Durability);
        return row with {Pet=pet,Attributes=a,Core153=[..core]};
    }
}
