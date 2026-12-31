using System.Collections.Immutable;

namespace Serve100.Game;

public static class LocalBladeStory
{
    public static ImmutableArray<int> Region(ushort quest)
        =>quest is >=12443 and <=12445?Enumerable.Range(400001401+(quest-12443)*50,50).ToImmutableArray():[];

    public static bool IsBlade(LocalCharacter c)=>c.Job==11&&(c.Gameplay.Progression.GrowType&15)==5;
    public static bool ClearedPrologue(LocalCharacter c)=>c.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)12461)!=0;
    public static bool AllowsTown(LocalCharacter c,ushort town)
    {
        // 133 是满级活动入口，不继承 130–132 的未觉醒和序章限制。账号报名由切区时的存档校验。
        if(town==133)return c.Gameplay.Initialized&&c.Level==100&&IsBlade(c)&&LocalFestivalCalendar.Active(368);
        if(!c.Gameplay.Initialized||c.Job!=11||c.Gameplay.Progression.GrowType!=5||c.Level is 0 or >99)return false;
        bool moved=c.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)12454)!=0;
        return town switch
        {
            130=>!ClearedPrologue(c)&&(!moved||c.Town==130),
            131=>moved&&(!ClearedPrologue(c)||c.Town==131),
            132=>c.Level>=17&&ClearedPrologue(c),
            _=>false
        };
    }

    public static string? AcceptanceIssue(LocalCharacter c,ushort id)
    {
        if(id is not (>=12443 and <=12446 or >=12450 and <=12461 or 12463))return null;
        if(!IsBlade(c))return "The Blade scenario requires the female slayer's fifth branch";
        if(id is 12463 or >=12443 and <=12446&&!ClearedPrologue(c))
            return "The Blade scenario prologue has not been completed";
        if(id==12450&&c.Town!=130&&!c.Gameplay.Quests.Active.ContainsKey(id))
            return "The Blade prologue starts in Nameless Town";
        return null;
    }
}
