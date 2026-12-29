using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>按副本和次数生效的掉落药水。Bonus 是追击药水给每个目标怪物增加的出现权重，智慧药水为 0。</summary>
public sealed record LocalWisdomPotion(byte Entries)
{
    public uint Dungeon {get;init;}=LocalWisdomRules.Dungeon;
    public uint Bonus {get;init;}
    /// <summary>客户端状态图标，即 PVF 增益编号。</summary>
    public uint Buff {get;init;}
}
public sealed record LocalWisdomPotionState(byte Remaining,long ResetAtMilliseconds);
public sealed record LocalPursuitPotionState(byte Remaining,long ResetAtMilliseconds,uint Bonus,uint Buff);
public sealed partial record LocalGameplayProfile
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalWisdomPotionState? WisdomPotion {get;init;}
    /// <summary>普利昂追击药水，裂缝注视者单人进图时生效。</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalPursuitPotionState? WatcherPotion {get;init;}
    /// <summary>希洛克追击药水，终末引导者单人进图时生效。</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalPursuitPotionState? EndGuidePotion {get;init;}
}

public static class LocalWisdomPotionRules
{
    // Match the 06:00 UTC+8 game day even on a host configured for another zone.
    public static LocalGameplayProfile Activate(LocalGameplayProfile profile,LocalWisdomPotion effect,long now)
    {
        if(effect.Dungeon==LocalWisdomRules.Dungeon?effect.Entries is not (3 or 5 or 13)
            :!LocalWisdomRules.IsWatcher(effect.Dungeon)||effect.Entries is 0 or >13||effect.Bonus is 0 or >=LocalWisdomRules.Denominator)
            throw new InvalidDataException("Unknown Wisdom potion effect");
        var held=Pursuit(profile,effect.Dungeon);
        if(effect.Dungeon==LocalWisdomRules.Dungeon?profile.WisdomPotion is {Remaining:>0} active&&active.ResetAtMilliseconds>now
            :held is {Remaining:>0}&&held.ResetAtMilliseconds>now)
            throw LocalUseItemRules.Refuse($"还剩 {(effect.Dungeon==LocalWisdomRules.Dungeon?profile.WisdomPotion!.Remaining:held!.Remaining)} 次没用完，单人进入{LocalWisdomRules.Name(effect.Dungeon)}才会扣次，用完后才能再次使用。");
        var local=DateTimeOffset.FromUnixTimeMilliseconds(now).ToOffset(TimeSpan.FromHours(8));
        var reset=new DateTimeOffset(local.Year,local.Month,local.Day,6,0,0,local.Offset);
        if(reset<=local)reset=reset.AddDays(1);
        if(effect.Dungeon==LocalWisdomRules.Dungeon)return profile with {WisdomPotion=new(effect.Entries,reset.ToUnixTimeMilliseconds())};
        return WithPursuit(profile,effect.Dungeon,new(effect.Entries,reset.ToUnixTimeMilliseconds(),effect.Bonus,effect.Buff));
    }

    public static bool Applies(LocalGameplayProfile profile,uint dungeon,int partySize,long now)=>
        dungeon==LocalWisdomRules.Dungeon&&partySize==1&&profile.WisdomPotion is {Remaining:>0 and <=13} active
            &&active.ResetAtMilliseconds>now;

    private static LocalPursuitPotionState? Pursuit(LocalGameplayProfile profile,uint dungeon)
        =>dungeon==LocalWisdomRules.Watcher?profile.WatcherPotion:dungeon==LocalWisdomRules.EndGuide?profile.EndGuidePotion:null;
    private static LocalGameplayProfile WithPursuit(LocalGameplayProfile profile,uint dungeon,LocalPursuitPotionState? state)
        =>dungeon==LocalWisdomRules.Watcher?profile with {WatcherPotion=state}:profile with {EndGuidePotion=state};

    /// <summary>本次进图增加的目标怪物权重，没有药水、组队或过了重置时间为 0。</summary>
    public static uint PursuitBonus(LocalGameplayProfile profile,uint dungeon,int partySize,long now)
        =>partySize==1&&Pursuit(profile,dungeon) is {Remaining:>0 and <=13} active&&active.ResetAtMilliseconds>now?active.Bonus:0;

    public static LocalGameplayProfile SpendPursuit(LocalGameplayProfile profile,uint dungeon)
    {
        if(Pursuit(profile,dungeon) is not {Remaining:>0 and <=13} active)
            throw new InvalidDataException("Pursuit potion has no remaining entries");
        return WithPursuit(profile,dungeon,active.Remaining==1?null:active with {Remaining=(byte)(active.Remaining-1)});
    }

    /// <summary>要显示的状态图标和剩余次数。智慧药水各档共用 1301。</summary>
    public static ImmutableDictionary<uint,uint> Icons(LocalGameplayProfile profile,long now)
    {
        var icons=ImmutableDictionary<uint,uint>.Empty;
        if(profile.WisdomPotion is {Remaining:>0} wisdom&&wisdom.ResetAtMilliseconds>now)icons=icons.SetItem(1301,wisdom.Remaining);
        foreach(var state in new[]{profile.WatcherPotion,profile.EndGuidePotion})
            if(state is {Remaining:>0,Buff:not 0}&&state.ResetAtMilliseconds>now)icons=icons.SetItem(state.Buff,state.Remaining);
        return icons;
    }

    public static LocalGameplayProfile SpendEntry(LocalGameplayProfile profile)
    {
        if(profile.WisdomPotion is not {Remaining:>0 and <=13} active)
            throw new InvalidDataException("Wisdom potion has no remaining entries");
        return profile with {WisdomPotion=active.Remaining==1?null:active with {Remaining=(byte)(active.Remaining-1)}};
    }
}
