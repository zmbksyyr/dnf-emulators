using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>强化、增幅概率药剂。概率、持续时间、冷却和公会条件都取自 PVF。</summary>
internal static class LocalUpgradePotionCatalog
{
    internal static bool IsCandidate(string type)=>type.StartsWith("`[item upgrad buff ",StringComparison.Ordinal);

    internal static LocalPotionDefinition Parse(LocalItemTemplate template,GiftResourceScript script)
    {
        var effect=ReadEffect(script);
        return new(template.TemplateId,template.ResourceHash,template.MinimumLevel,byte.MaxValue,template.UsableJobs,
            null,null,script.Scalar("cool time",effect.DurationMilliseconds,int.MaxValue),script.Scalar("cooltime group",effect.Group))
            {AcquisitionTemplate=template,Upgrade=effect};
    }
    internal static LocalUpgradePotion ReadEffect(GiftResourceScript script)
    {
        var type=Regex.Match(script.Section("stackable type"),@"^`\[item upgrad buff (usual|amplify) upgrade\]`\s+(\d{1,6})$");
        if(!type.Success||int.Parse(type.Groups[2].Value) is not (>0 and <=100000 and var weight))
            throw new InvalidDataException("Unsupported equipment potion type or weight");
        var effect=new LocalUpgradePotion(type.Groups[1].Value=="usual"?LocalEquipmentCraftMethod.Reinforce:LocalEquipmentCraftMethod.Amplify,
            weight,script.Tags("action usable condition").Contains("guildmember"));
        return GiftResourceScript.Numbers(script.Section("stat change duration")) is [>0 and <=int.MaxValue and var duration,..]
            ?effect with {DurationMilliseconds=(uint)duration}:effect;
    }
}
