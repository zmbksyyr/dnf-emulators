using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalBlackCrowTools(LocalBlackCrowFee? Select, int TransferGold, ImmutableDictionary<uint,string> Blessings);
public interface ILocalBlackCrowToolsCatalog:ILocalBlackCrowRemodelCatalog
{
    void PrepareTools(uint target);
    LocalBlackCrowTools? Tools(uint target);
}

public static partial class LocalEquipmentCraftRules
{
    public static bool BlackCrowVoucher(uint id)=>id is 490709590 or 490709415 or 490023505;
    // 仅在准备事务前访问 PVF。复验使用同一份资源、原始实例和输入。
    internal static void PrepareBlackCrowTools(LocalAssetsSnapshot before,LocalEquipmentCraftCommand command,
        ILocalEquipmentCraftCatalog catalog)
    {
        if(catalog is not ILocalBlackCrowToolsCatalog tools)throw new InvalidDataException("Black Crow catalog unavailable");
        var items=LocalItemRules.All(before);
        void Prepare(byte list,ushort slot)
        {
            if(list is not (0 or 3)||items.SingleOrDefault(i=>i.Location==list&&i.Slot==slot) is not {} row
                ||row.Template.Kind==LocalItemKind.Stackable)throw new InvalidDataException("Black Crow equipment not found");
            tools.PrepareTools(row.Template.TemplateId);
        }
        Prepare(command.List,command.Slot);
        if(command.Method==LocalEquipmentCraftMethod.BlackCrowTransfer)Prepare(command.SourceList,command.SourceSlot);
    }

    private static LocalEquipmentCraftPlan PlanBlackCrowTools(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalEquipmentCraftCommand command,ILocalEquipmentCraftCatalog catalog)
    {
        if(catalog is not ILocalBlackCrowToolsCatalog tools)throw new InvalidDataException("Black Crow catalog unavailable");
        var inventory=LocalItemRules.All(before);
        var (target,definition,rule)=Equipment(command.List,command.Slot);
        if(command.TemplateId!=0&&command.TemplateId!=target.Template.TemplateId)
            throw new InvalidDataException("Black Crow equipment changed");
        var costs=tools.Tools(target.Template.TemplateId)??throw new InvalidDataException("Black Crow tool fees missing");
        uint current=target.Attributes.ChangeAbility;
        byte option;
        LocalItemAsset? source=null,payment=null;
        LocalBlackCrowFee fee;
        if(command.Method==LocalEquipmentCraftMethod.BlackCrowTransfer)
        {
            var (from,resource,sourceRule)=Equipment(command.SourceList,command.SourceSlot);
            if(from.InstanceId==target.InstanceId||from.Attributes.ChangeAbility==0||costs.TransferGold<=0
                ||sourceRule.Type!=rule.Type||resource.EquipmentType!=definition.EquipmentType
                ||resource.TargetEquipmentSlot!=definition.TargetEquipmentSlot
                ||definition.TargetEquipmentSlot==12&&(string.IsNullOrEmpty(resource.WeaponFamily)||resource.WeaponFamily!=definition.WeaponFamily))
                throw new InvalidDataException("Incompatible Black Crow equipment");
            var original=sourceRule.Options.Single(o=>o.Id==from.Attributes.ChangeAbility);
            if(!rule.Options.Contains(original))throw new InvalidDataException("Black Crow option unavailable on destination");
            source=from;
            option=original.Id;
            fee=new(0,0,costs.TransferGold);
        }
        else
        {
            if(current==0||command.MaterialSlot<0)throw new InvalidDataException("No applied Black Crow ability or invalid payment slot");
            bool max=command.Selection==byte.MaxValue;
            if(max)option=rule.Maximum(current);
            else
            {
                var applied=rule.Options.Single(o=>o.Id==current);
                if(costs.Select==null||rule.Options.FirstOrDefault(o=>o.Id==command.Selection) is not {} selected
                    ||selected.Tier!=applied.Tier||selected.Group==applied.Group)
                    throw new InvalidDataException("Black Crow selection must retain the tier and change group");
                option=selected.Id;
            }
            long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            payment=inventory.SingleOrDefault(row=>row.Template.Kind==LocalItemKind.Stackable&&LocalItemQuickSlots.OpenInventory(row,before)
                &&row.Slot==command.MaterialSlot&&!row.Attributes.Locked
                &&(row.Attributes.ExpiresAt==null||row.Attributes.ExpiresAt>now)
                &&(max?costs.Blessings.GetValueOrDefault(row.Template.TemplateId)==row.Template.ResourceHash
                    :row.Template.TemplateId==costs.Select!.Material)
                &&LocalItemRules.OrdinaryNew(row))
                ??throw new InvalidDataException("Black Crow payment unavailable");
            fee=max?new(payment.Template.TemplateId,1,0):costs.Select!;
        }
        ImmutableArray<LocalAssetDebit> debits=payment==null?[]:[new(payment.InstanceId,fee.Count,payment)];
        var next=LocalAssetMutations.PlanChange(account,before,debits,[],new(Gold:-fee.Gold));
        next=LocalItemRules.WithItems(next,LocalItemRules.All(next).Select(item=>item.InstanceId==target.InstanceId
            ?item with {Attributes=item.Attributes with {ChangeAbility=option}}
            :item.InstanceId==source?.InstanceId?item with {Attributes=item.Attributes with {ChangeAbility=0}}:item));
        var quote=new LocalEquipmentCraftQuote(fee.Gold,fee.Material,fee.Count,0,0,0,ImmutableDictionary<uint,uint>.Empty){ResourceHash=rule.Hash};
        var frozen=new LocalEquipmentCraftInput(command,source?.InstanceId??target.InstanceId,0,quote,
            source?.Template.ResourceHash??target.Template.ResourceHash,payment?.Template.ResourceHash??"")
            {Inheritance=source==null?null:new(target.InstanceId,Guid.Empty,target.Template.ResourceHash)};
        var result=new LocalEquipmentCraftResult(true,(byte)current,option,0,payment==null?(short)-1:checked((short)payment.Slot),
            payment==null?0:payment.Count-fee.Count,fee.Material);
        string key=Key(before);
        return new(next with {Receipts=next.Receipts.Add(key,new(key,JsonSerializer.Serialize(frozen),JsonSerializer.Serialize(result)))},result);

        (LocalItemAsset,LocalEquipmentCraftEquipmentDefinition,LocalBlackCrowRule) Equipment(byte list,ushort slot)
        {
            var row=inventory.SingleOrDefault(x=>x.Location==list&&x.Slot==slot);
            if(list is not (0 or 3)||row is not {Count:1}||row.InstanceId==Guid.Empty||!Ordinary(row)||row.Attributes.Binding!=0
                ||row.Attributes.PendingChangeAbility!=0||list==0&&!LocalItemQuickSlots.OpenInventory(row,before)
                ||catalog.FindEquipment(row.Template.TemplateId) is not {MinimumLevel:100,Rarity:4,TargetEquipmentSlot:12 or 16 or 21 or 22} equ
                ||equ.TargetEquipmentSlot!=row.Template.WornSlot||equ.ResourceHash!=row.Template.ResourceHash
                ||tools.BlackCrow(row.Template.TemplateId) is not {Type:"change epic" or "spring festival"} selected
                ||row.Attributes.ChangeAbility!=0&&!selected.Options.Any(o=>o.Id==row.Attributes.ChangeAbility))
                throw new InvalidDataException("Black Crow equipment is unavailable or has unsupported attributes");
            return(row,equ,selected);
        }
    }
}
