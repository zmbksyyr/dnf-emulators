using System.Text.Json.Serialization;

namespace Serve100.Game;

// Keep the two independent effects on the character. A potion group cooldown
// alone cannot authorize a bonus (other consumables also use group 351).
public sealed partial record LocalGameplayProfile
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalActiveUpgradePotion? ReinforcementPotion {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalActiveUpgradePotion? AmplificationPotion {get;init;}
}

public sealed record LocalActiveUpgradePotion(int BonusWeight,long ExpiresAtMilliseconds);

public sealed record LocalUpgradePotion(LocalEquipmentCraftMethod Method,int BonusWeight,bool RequiresGuild)
{
    public uint Group=>Method==LocalEquipmentCraftMethod.Reinforce?351u:352u;
    public uint DurationMilliseconds=>BonusWeight==3000?180000u:1800000u;

    internal LocalGameplayProfile Activate(LocalGameplayProfile profile,LocalPotionDefinition definition,long now,bool guildMember)
    {
        if(Method is not (LocalEquipmentCraftMethod.Reinforce or LocalEquipmentCraftMethod.Amplify)
            ||BonusWeight is not (1000 or 3000)||RequiresGuild&&!guildMember
            ||definition.CooldownGroup!=Group||definition.CooldownMilliseconds!=DurationMilliseconds)
            throw new InvalidDataException("Equipment potion bonus, cooldown or guild membership is invalid");
        var current=Method==LocalEquipmentCraftMethod.Reinforce?profile.ReinforcementPotion:profile.AmplificationPotion;
        if(current?.ExpiresAtMilliseconds>now)throw new InvalidDataException("An equipment potion of this type is active");
        var effect=new LocalActiveUpgradePotion(BonusWeight,checked(now+DurationMilliseconds));
        return Method==LocalEquipmentCraftMethod.Reinforce
            ?profile with {ReinforcementPotion=effect}:profile with {AmplificationPotion=effect};
    }

    internal static LocalEquipmentCraftQuote Apply(LocalGameplayProfile profile,LocalEquipmentCraftMethod method,
        LocalEquipmentCraftQuote quote,long now)
    {
        var effect=method switch
        {
            LocalEquipmentCraftMethod.Reinforce=>profile.ReinforcementPotion,
            LocalEquipmentCraftMethod.Amplify=>profile.AmplificationPotion,
            _=>null
        };
        if(effect is null||effect.ExpiresAtMilliseconds<=now)return quote;
        if(effect.BonusWeight is not (1000 or 3000)||quote.FailureWeight is <0 or >100000)
            throw new InvalidDataException("Equipment potion or crafting probability is invalid");
        // The PVF argument uses the same 100,000-unit scale as the upgrade
        // tables. Subtract from failure once after any portable device modifier.
        return quote with {FailureWeight=Math.Max(0,quote.FailureWeight-effect.BonusWeight)};
    }
}
