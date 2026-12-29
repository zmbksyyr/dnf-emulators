namespace Serve100.Game;

// C99、C1113、C1787 按背包中实际选中的格子核对材料。交易属性不代替合成资格。
internal static class LocalAvatarCraftMaterials
{
    internal static LocalItemAsset Source(LocalAssetsSnapshot before,int slot)
        =>LocalItemRules.All(before).SingleOrDefault(x=>x.Location==0&&x.Slot==slot)
            ??throw new InvalidDataException("Avatar craft source is absent");

    internal static LocalAssetDebit Debit(LocalCharacter c,LocalAssetsSnapshot before,LocalItemAsset item,
        LocalItemTemplate expected,uint count,long time)
    {
        if(item.InstanceId==Guid.Empty||item.Template.Kind!=LocalItemKind.Stackable
            ||!LocalItemRules.SameBoxSourceTemplate(item.Template,expected)||!LocalItemQuickSlots.OpenInventory(item,before)
            ||!item.Detail.IsEmpty||c.Level<Math.Max(item.Template.MinimumLevel,expected.MinimumLevel)
            ||(item.Template.UsableJobs&expected.UsableJobs&(1<<c.Job))==0)
            throw new InvalidDataException("Avatar craft source is invalid");
        if(item.Attributes.Locked)throw new InvalidDataException("Avatar craft source is locked");
        if(!LocalItemRules.OrdinaryNew(item))throw new InvalidDataException("Avatar craft source is invalid");
        if(item.Attributes.ExpiresAt is {} end&&end<=time)throw new InvalidDataException("Avatar craft source has expired");
        if(count==0||item.Count<count)throw new InvalidDataException("Avatar craft source quantity is insufficient");
        return new(item.InstanceId,count,item);
    }

    internal static LocalSpecialAsset Avatar(LocalCharacter c,int slot,uint? templateId,
        Func<uint,LocalAvatarCompoundInput?> resolve,long time,byte? requiredGrade=null)
    {
        var row=c.Gameplay.SpecialAssets.Items.SingleOrDefault(x=>x.Location==1&&x.Slot==slot)
            ??throw new InvalidDataException("Compound avatar is absent from its bag");
        if(row.InstanceId==Guid.Empty||templateId is {} id&&row.Template.TemplateId!=id)
            throw new InvalidDataException("Avatar craft material changed");
        if(row.Attributes.Locked)throw new InvalidDataException("Compound avatar is locked");
        // LocalBindingOnWearRules.Unseal 只清实例封装位，模板仍保留取得时的 InitialSealed。
        if(row.Template.InitialSealed&&row.Attributes.Binding==1)
            throw new InvalidDataException("Avatar craft material is sealed");
        if(row.Attributes.ExpiresAt is {} end&&end<=time)throw new InvalidDataException("Compound avatar has expired");
        var input=resolve(row.Template.TemplateId)??throw new InvalidDataException("Compound avatar resource is unavailable");
        if(!input.Allowed||row.Template.TemplateId!=input.Template.TemplateId
            ||row.Template.Kind!=LocalSpecialItemKind.Avatar||row.Template.WornSlot>7||row.Avatar is null
            ||row.Template.WornSlot!=input.Template.WornSlot||input.Template.Kind!=LocalSpecialItemKind.Avatar
            ||(row.Template.UsableJobs&input.Template.UsableJobs&(1<<c.Job))==0)
            throw new InvalidDataException("Avatar craft material is not permitted");
        if(row.Template.ResourceExpiration is not null||row.Template.DailyDeletion||row.Template.WeeklyDeletionDay is not null
            ||row.Template.RelativeLifetimeSeconds!=0&&row.Attributes.ExpiresAt is null)
            throw new InvalidDataException("Avatar craft material duration is invalid");
        if(requiredGrade is {} grade)
        {
            if(row.Attributes.ExpiresAt is not null)throw new InvalidDataException("Avatar craft requires permanent material");
            if(input.Grade!=grade)throw new InvalidDataException(grade switch
            {
                1=>"Avatar craft requires normal material",
                2=>"Avatar craft requires advanced material",
                _=>"Avatar craft requires rare material"
            });
        }
        else if(input.Grade is not (1 or 2))
            throw new InvalidDataException("Compound material grade or permission is invalid");
        return row;
    }

    internal static byte Ability(LocalAvatarBoxProduct product,byte job,int choice)
    {
        if(choice is <0 or >=255||(product.Template.UsableJobs&(1<<job))==0
            ||!product.Abilities.TryGetValue((byte)choice,out ushort jobs)||(jobs&(1<<job))==0)
            throw new InvalidDataException("Compound output ability or job is unavailable");
        return (byte)choice;
    }
}
