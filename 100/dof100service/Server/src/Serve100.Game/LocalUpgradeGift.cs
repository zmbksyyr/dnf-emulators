namespace Serve100.Game;

// 普通强化直播的两种耗材。只在本场直播内可用，不进入主播的背包。
public readonly record struct LocalUpgradeFunds(uint Gold,uint Cubes)
{
    // 100CN event/upgraderoom/upgraderoom.info [give item info]，单次输入上限。
    [System.Text.Json.Serialization.JsonIgnore]
    public bool ValidGift=>this!=default&&Gold<=5_000_000&&Cubes<=1_000;
    public static LocalItemAsset? Crystal(LocalAssetsSnapshot assets)
        =>assets.Items.SingleOrDefault(i=>i.Template.TemplateId==3037&&LocalSharedMaterialRules.IsShared(i));
}

public sealed record LocalUpgradeGiftCommand(ushort Actor,LocalUpgradeFunds Gift) : SessionCommand
{
    public LocalAssetsSnapshot Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before)
    {
        if(!Gift.ValidGift||before.Gold<Gift.Gold)throw new InvalidDataException("Invalid donation or insufficient gold");
        var crystal=Gift.Cubes==0?null:LocalUpgradeFunds.Crystal(before);
        if(Gift.Cubes!=0&&(crystal is null||crystal.Count<Gift.Cubes||!LocalSharedMaterialRules.Plain(crystal)
            ||crystal.Attributes is not {Binding:0,ExpiresAt:null,Locked:false}))
            throw new InvalidDataException("Insufficient available clear cube fragments");
        return LocalAssetsRules.PlanChange(account,before,crystal==null?[]:[new(crystal.InstanceId,Gift.Cubes,crystal)],
            [],new(Gold:-(long)Gift.Gold));
    }
}
