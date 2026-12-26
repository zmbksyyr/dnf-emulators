using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalAutumnTitleUpgradePlan(LocalAssetsSnapshot Assets,LocalItemAsset Title,ushort CubeSlot,uint Remaining);

public static class LocalAutumnTitleUpgrade
{
    public const uint Cube=490709593;
    public const string CubeHash="079E00E874B72145F5C1A12EBA5C3F883B10AF7D8EFDA14EC6AE1B6195B9D583";

    // chn_490709593.stk [condition vector info]：每行一件换一件，概率 100，材料 0 0。
    public static uint ResultId(uint source)=>source switch
    {
        400330397=>400330401,400330398=>400330402,400330399=>400330403,400330400=>400330404,_=>0
    };

    public static LocalAutumnTitleUpgradePlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        ushort cubeSlot,ushort titleSlot,ILocalItemTemplates templates)
    {
        if(!before.Current(account))throw new LocalEntryLeaseException();
        LocalEquipmentCraftRules.RequireTown(account);
        var inventory=LocalItemRules.All(before);
        LocalItemAsset Source(ushort slot)
        {
            var row=inventory.SingleOrDefault(v=>v.Location==0&&v.Slot==slot);
            if(row is null||!LocalItemQuickSlots.OpenInventory(row,before)||row.Attributes.Locked)
                throw new InvalidDataException("Autumn title upgrade requires unlocked bag items");
            LocalItemRules.Validate(row,before);
            return row;
        }
        var cube=Source(cubeSlot);
        var title=Source(titleSlot);
        if(cube.InstanceId==title.InstanceId||cube.Template is not {TemplateId:Cube,Kind:LocalItemKind.Stackable}
            ||templates.Get(Cube) is not {} ticket||!LocalItemRules.SameBoxSourceTemplate(cube.Template,ticket)
            ||ticket.ResourceHash!=CubeHash||!LocalItemRules.OrdinaryNew(cube))
            throw new InvalidDataException("Invalid autumn title upgrade cube");

        uint input=title.Template.TemplateId,output=ResultId(input);
        if(output==0||title.Count!=1||title.Attributes.Binding!=0||!LocalEquipmentCraftRules.Ordinary(title)
            ||title.Template is not {Kind:LocalItemKind.Equipment,WornSlotIsNative:true,WornSlot:13,InitialSealed:true}
            ||templates.Get(input) is not {} original||original.TemplateId!=input||original.ResourceHash!=title.Template.ResourceHash
            ||templates.Get(output) is not {Kind:LocalItemKind.Equipment,WornSlotIsNative:true,WornSlot:13,InitialSealed:false} result
            ||result.TemplateId!=output)
            throw new InvalidDataException("Autumn title upgrade requires its unsealed ordinary title and matching special title");

        // 标题不重新发放：原槽、实例、品级、附魔及附魔升级次数原样保留。
        var converted=title with {Template=result};
        LocalItemRules.Validate(converted,before);
        if(!LocalEquipmentCraftRules.Ordinary(converted)||!LocalItemQuickSlots.OpenInventory(converted,before))
            throw new InvalidDataException("Autumn title attributes cannot be transferred");
        string key=$"autumn-title-upgrade:{title.InstanceId:N}";
        if(before.Receipts.ContainsKey(key))throw new InvalidDataException("Autumn title was already upgraded");
        var receipt=new LocalRewardReceipt(key,
            JsonSerializer.Serialize(new {Cube,cubeSlot,CubeUid=cube.InstanceId,cube.Count,CubeHash,input,titleSlot,title.InstanceId,title.Template.ResourceHash}),
            JsonSerializer.Serialize(new {output,result.ResourceHash,Remaining=cube.Count-1}));
        var next=LocalAssetMutations.PlanChange(account,before,[new(cube.InstanceId,1,cube)],[],new(),receipt);
        next=LocalItemRules.WithItems(next,LocalItemRules.All(next).Select(row=>row.InstanceId==title.InstanceId?converted:row));
        LocalAssetCarryingRules.ValidateTransition(account,before,next);
        return new(next,converted,cubeSlot,cube.Count-1);
    }
}
