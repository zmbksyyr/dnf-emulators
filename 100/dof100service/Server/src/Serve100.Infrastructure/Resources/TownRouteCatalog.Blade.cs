using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal sealed partial class TownRouteCatalog
{
    private static Permission BladePermission(ushort town,string text)
    {
        string limit=town==133?"[only event growth charac]":
            town==132?"[max grow up count] 0 [only event growth charac]":
            town==130?"[off quest] 12454 [/off quest] [offable quest] 12454 [/offable quest] [max grow up count] 0":
            "[off quest] 12461 [/off quest] [offable quest] 12461 [/offable quest] [max grow up count] 0";
        string expected="[need level] -1 [exceptional character] `at swordman` [first grow type] 5 [need level] 1 "
            +(town==133?"":"[max level] 99 ")
            +limit+" [event id] 368 [/event id] [/exceptional character]";
        return new Permission(1,[],[],[],Regex.Replace(text,@"\s+"," ").Trim()!=expected){BladeTown=town};
    }
    private static bool BladeTransfer(LocalCharacter character,AreaKey from,AreaKey to)
    {
        if(!LocalBladeStory.IsBlade(character)||to.Area!=0||from.Town!=character.Town||from.Area!=character.Area)return false;
        var cleared=character.Gameplay.Quests.Cleared;
        return (from.Town,to.Town) switch
        {
            (130,131)=>cleared.GetValueOrDefault((ushort)12454)!=0,
            (131,132)=>LocalBladeStory.ClearedPrologue(character),
            (132,38)=>cleared.GetValueOrDefault((ushort)12446)!=0,
            _=>false
        };
    }
}
