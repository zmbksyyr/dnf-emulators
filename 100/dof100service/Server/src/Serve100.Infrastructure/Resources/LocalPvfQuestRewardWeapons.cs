using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal static class LocalPvfQuestRewardWeapons
{
    public static bool Validate(uint id,bool equipment,string text)
    {
        if(!LocalQuestRewardWeapons.IsKnown(id))return false;
        string Field(string tag)=>Regex.Replace(CommerceResourceTexts.Section(text,tag).Trim(),@"\s+"," ");
        (string Jobs,string Skill,string JobSkill,int Type,int Durability) expected=id switch
        {
            101040193=>("`[swordman]` `[demonic swordman]` `[at swordman]`","","`[swordman]` 33 `[demonic swordman]` 33 `[at swordman]` 95",23,48),
            102030225=>("`[fighter]` `[at fighter]`","34","",23,48),
            106040148=>("`[mage]` `[at mage]` `[creator mage]`","91","",23,45),
            _=>("`[thief]`","83","",17,45)
        };
        if(!equipment||Field("usable job")!=expected.Jobs||Field("minimum level")!="25"
            ||Field("equipment type")!=$"`[weapon]` {expected.Type}"||Field("durability")!=expected.Durability.ToString(System.Globalization.CultureInfo.InvariantCulture)
            ||Field("attach type")!="`[free]`"||Field("required skill")!=expected.Skill||Field("required job skill")!=expected.JobSkill
            ||Regex.Matches(text,@"(?im)^\[required(?: job)? skill\][ \t]*$").Count!=1)
            throw new InvalidDataException("Quest weapon differs from its pinned skill permission and ordinary core");
        return true;
    }
}
