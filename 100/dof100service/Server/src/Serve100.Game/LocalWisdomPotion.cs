namespace Serve100.Game;

public sealed record LocalWisdomPotion(byte Entries);
public sealed record LocalWisdomPotionState(byte Remaining,long ResetAtMilliseconds);
public sealed partial record LocalGameplayProfile
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalWisdomPotionState? WisdomPotion {get;init;}
}

public static class LocalWisdomPotionRules
{
    // Match the 06:00 UTC+8 game day even on a host configured for another zone.
    public static LocalGameplayProfile Activate(LocalGameplayProfile profile,LocalWisdomPotion effect,long now)
    {
        if(effect.Entries is not (3 or 5 or 13))throw new InvalidDataException("Unknown Wisdom potion effect");
        if(profile.WisdomPotion is {Remaining:>0} active&&active.ResetAtMilliseconds>now)
            throw new InvalidDataException("Wisdom potion still has unused entries");
        var local=DateTimeOffset.FromUnixTimeMilliseconds(now).ToOffset(TimeSpan.FromHours(8));
        var reset=new DateTimeOffset(local.Year,local.Month,local.Day,6,0,0,local.Offset);
        if(reset<=local)reset=reset.AddDays(1);
        return profile with {WisdomPotion=new(effect.Entries,reset.ToUnixTimeMilliseconds())};
    }

    public static bool Applies(LocalGameplayProfile profile,uint dungeon,int partySize,long now)=>
        dungeon==LocalWisdomRules.Dungeon&&partySize==1&&profile.WisdomPotion is {Remaining:>0 and <=13} active
            &&active.ResetAtMilliseconds>now;

    public static LocalGameplayProfile SpendEntry(LocalGameplayProfile profile)
    {
        if(profile.WisdomPotion is not {Remaining:>0 and <=13} active)
            throw new InvalidDataException("Wisdom potion has no remaining entries");
        return profile with {WisdomPotion=active.Remaining==1?null:active with {Remaining=(byte)(active.Remaining-1)}};
    }
}
