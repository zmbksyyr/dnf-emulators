using System.Globalization;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal static class LocalUpgradePotionCatalog
{
    internal static bool IsCandidate(string type)=>type.StartsWith("`[item upgrad buff ",StringComparison.Ordinal);

    internal static LocalPotionDefinition Parse(LocalItemTemplate template,string definition,GiftResourceScript script)
    {
        var effect=ReadEffect(script);
        var acquired=LocalPvfGiftItemTemplates.Parse(template.TemplateId,false,definition,template.ResourceHash);
        if(template!=acquired)throw new InvalidDataException("Equipment potion differs from its acquisition template");
        return new(template.TemplateId,template.ResourceHash,template.MinimumLevel,byte.MaxValue,template.UsableJobs,
            null,null,effect.DurationMilliseconds,effect.Group){AcquisitionTemplate=acquired,Upgrade=effect};
    }

    // Acquisition and use share this check. The parameter is an effect weight,
    // not the inventory subtype. Keep the guild condition for use-time checks.
    internal static LocalUpgradePotion ReadEffect(GiftResourceScript script)
    {
        string condition=script.Section("action usable condition");
        bool guild=condition=="`[guildmember]`";
        LocalUpgradePotion effect=script.Section("stackable type") switch
        {
            "`[item upgrad buff usual upgrade]` 1000"=>new(LocalEquipmentCraftMethod.Reinforce,1000,guild),
            "`[item upgrad buff amplify upgrade]` 1000"=>new(LocalEquipmentCraftMethod.Amplify,1000,guild),
            "`[item upgrad buff usual upgrade]` 3000"=>new(LocalEquipmentCraftMethod.Reinforce,3000,guild),
            "`[item upgrad buff amplify upgrade]` 3000"=>new(LocalEquipmentCraftMethod.Amplify,3000,guild),
            _=>throw new InvalidDataException("Unsupported equipment potion type or weight")
        };
        string duration=effect.DurationMilliseconds.ToString(CultureInfo.InvariantCulture);
        if(script.Section("usable job")!="`[all]`"||script.Section("minimum level") is not ("" or "1")
            ||script.Section("cool time")!=duration||script.Section("cooltime group")!=effect.Group.ToString(CultureInfo.InvariantCulture)
            ||script.Section("cooltime maintenance")!="1 1 1"||script.Section("effect maintenance")!="1 1 1 0"
            ||script.Section("stat change duration")!=duration+" `myself`"
            ||script.Section("action usable place") is not ("`[village]` `[seria room]`" or "`[village]` `[seria room]` 0")
            ||script.Section("impossible contents") is not ("" or "`charac cargo`" or "`ban redeemitem`")
            ||script.Section("item category") is not ("" or "`using limit info`")
            ||condition.Length!=0&&!guild
            ||script.Fields.Any(f=>f.Name is not ("name" or "explain" or "flavor text" or "grade" or "rarity"
                or "usable job" or "/usable job" or "attach type" or "minimum level" or "cool time" or "cooltime group"
                or "icon" or "field image" or "stackable type" or "item group name" or "move wav" or "expiration date"
                or "stack limit" or "expert type" or "cooltime maintenance" or "effect maintenance" or "stat change duration"
                or "action usable place" or "/action usable place" or "action usable condition" or "icon mark" or "need material"
                or "/need material" or "price" or "value" or "usable period" or "impossible contents" or "/impossible contents"
                or "item category" or "/item category" or "daily purchase limit" or "reset daily purchase item"
                or "daily delete item" or "purchase limit" or "/purchase limit")))
            throw new InvalidDataException("Equipment potion effect, duration or permissions are unsupported");
        foreach(string block in new[]{"usable job","action usable place","impossible contents","item category","need material","purchase limit"})
        {
            int opens=script.Fields.Count(f=>f.Name==block);
            if(opens>1||opens!=script.Fields.Count(f=>f.Name=="/"+block)||script.Section("/"+block).Length!=0)
                throw new InvalidDataException("Incomplete equipment potion block: "+block);
        }
        return effect;
    }
}
