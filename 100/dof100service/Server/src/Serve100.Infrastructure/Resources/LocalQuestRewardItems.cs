using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

// Acquisition only: throwing the item and its scripted encounter effect have a
// separate owner. Never reinterpret arbitrary throw/subtype2 items as materials.
internal static class LocalQuestRewardItems
{
    internal static LocalItemTemplate AlicesSpice(bool equipment,string text,string hash)
    {
        var script=new GiftResourceScript(text);
        string[] allowed=["name","explain","flavor text","grade","rarity","usable job","attach type",
            "minimum level","weight","price","cool time","icon","field image","stackable type",
            "move wav","unlimited waste","int data","stack limit","/usable job","/int data"];
        if(equipment || script.Fields.Any(f=>!allowed.Contains(f.Name))
            ||script.Fields.GroupBy(f=>f.Name).Any(g=>g.Count()!=1)
            ||script.Section("stackable type")!="`[throw]` 2"
            ||script.Section("usable job")!="`[all]`" ||script.Section("attach type")!="`[trade]`"
            ||script.Section("minimum level")!="0" ||script.Section("unlimited waste")!="1"
            ||script.Section("cool time")!="1500" ||script.Section("weight")!="0" ||script.Section("price")!="0"
            ||Regex.Replace(script.Section("int data"),@"\s+"," ")!="76328 0 0 450 0 100")
            throw new InvalidDataException("Quest spice acquisition resource is unsupported");
        string limit=script.Section("stack limit");
        if(limit.Length!=0)throw new InvalidDataException("Quest spice stack limit differs from the verified resource");
        // Resource minimum0 admits every playable level; the ordinary template
        // minimum is1. Keep the source hash and ordinary consumption core.
        var result=new LocalItemTemplate(10162711,LocalItemKind.Stackable,65,120,ushort.MaxValue,
            uint.MaxValue,0,1,ushort.MaxValue,hash){WeaponQualification=LocalWeaponQualification.None};
        if(!LocalItemRules.ValidTemplate(result))throw new InvalidDataException("Quest spice template is invalid");
        return result;
    }
}
