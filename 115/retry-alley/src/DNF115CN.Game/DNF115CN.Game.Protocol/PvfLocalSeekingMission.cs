using System;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class PvfLocalSeekingMission
{
    public const ushort Quest=7989;
    public const string Policy="local-cn562170-seeking7989-once-r1";
    public const string Path="n_quest/quest_renewal/adventure/00_timothy/adventure_timothy_7989.qst";
    public const string Sha256="a36f9bd7fc5d30f81a944800a3b4825bac6c61b07f65663f439ad690739fc3c4";
    // [SERVER_POLICY] The fixed mission uses its authored collection and prerequisite.
    // Expose it once per character with no item reward. Existing eligibility remains in force.
    public static bool Allows(PvfContentRecord record)
    {
        if(record.Id!=Quest || record.Path!=Path || !record.Sha256.Equals(Sha256,StringComparison.OrdinalIgnoreCase))return false;
        return Text("[grade]","[mission]") && Text("[type]","[seeking]") && Text("[difficulty]","B")
            && Numbers("[level]",86,10000) && Numbers("[pre required quest]",7988)
            && Numbers("[dungeon info]",291100268,-1) && Numbers("[int data]",10162991,15)
            && Text("[reward type]","[item]") && Numbers("[reward int data]",0,0)
            && PvfQuestMaterialDrops.Read(record.Sections) is {Length:9} drops
            && drops.All(d=>d.Dungeon==291100268 && d.Item==10162991 && d.Count==1 && d.Limit==15 && d.Chance is 50 or 70 or 100);
        JsonElement[] Values(string tag)=>record.Sections.TryGetProperty(tag,out var rows) && rows.ValueKind==JsonValueKind.Array
            && rows.GetArrayLength()==1 && rows[0].ValueKind==JsonValueKind.Array?rows[0].EnumerateArray().ToArray():Array.Empty<JsonElement>();
        bool Text(string tag,string expected){var row=Values(tag);return row.Length==1 && row[0].ValueKind==JsonValueKind.String && row[0].GetString()==expected;}
        bool Numbers(string tag,params int[] expected){var row=Values(tag);return row.Length==expected.Length && row.Where((v,i)=>v.ValueKind!=JsonValueKind.Number || !v.TryGetInt32(out int n) || n!=expected[i]).Any()==false;}
    }
}
