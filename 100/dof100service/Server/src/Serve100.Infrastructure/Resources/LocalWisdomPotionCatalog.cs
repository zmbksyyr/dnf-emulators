using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal sealed class LocalWisdomPotionCatalog
{
    private readonly Dictionary<uint,LocalWisdomPotion> _effects=[];
    private LocalWisdomPotionCatalog(){}
    private static readonly HashSet<string> Allowed=new(StringComparer.Ordinal)
    {
        "name","explain","flavor text","grade","rarity","usable job","/usable job","attach type","minimum level",
        "cool time","cooltime maintenance","icon","icon mark","stackable type","move wav","stack limit",
        "expiration date","fatiguetime monthly delete","usable event","action usable place","/action usable place",
        "impossible contents","/impossible contents","purchase limit","/purchase limit","need material","/need material"
    };
    private static bool IsCandidate(GiftResourceScript script)=>
        script.Section("stackable type")=="`[expert town potion]` 0"&&script.Section("minimum level")=="96";
    public static bool IsCandidate(string definition)
    {
        if(!definition.Contains("`[expert town potion]`",StringComparison.Ordinal))return false;
        try{return IsCandidate(new GiftResourceScript(definition));}
        catch(InvalidDataException){return false;}
    }
    private static IEnumerable<(uint Id,string Body)> Rows(string text)
    {
        foreach(Match row in Regex.Matches(text,@"(?ms)^\[index\]\s*(\d+)\s+(.*?)^\[/index\]",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)))
            yield return(uint.Parse(row.Groups[1].Value,CultureInfo.InvariantCulture),row.Groups[2].Value);
    }
    public static LocalWisdomPotionCatalog From(CommerceResourceTexts resources)
    {
        var catalog=new LocalWisdomPotionCatalog();
        var buffs=new Dictionary<uint,LocalWisdomPotion>();
        foreach(var (id,body) in Rows(resources.OptionalText("etc/variousbufflist.etc")??""))
        {
            if(!body.Contains("`guidance_of_wisdom_drop_Buff`",StringComparison.Ordinal))continue;
            var row=new GiftResourceScript(body);
            var effect=new GiftResourceScript(CommerceResourceTexts.Block(body,"effect"));
            var apply=new GiftResourceScript(CommerceResourceTexts.Block(body,"apply type"));
            // The 100 PVF stores the ordinary double-epic variant as 50000. The
            // one-entry 500000 variant has no verified multiplier. "dugeon" is literal.
            if(row.Section("system group")!="`guidance_of_wisdom_drop_Buff`"
                ||effect.Section("name")!="`guidance_of_wisdom_epic_drop_rate_up`"||effect.Section("param")!="50000"
                ||row.Section("overlap")!="1"||row.Section("overlap max")!="1"
                ||row.Section("is save buff")!="1"||row.Section("is delete daily")!="1"
                ||row.Section("apply dungeon type")!=$"`dugeon index` {LocalWisdomRules.Dungeon}"
                ||row.Section("party member count")!="1 1"||apply.Section("type")!="`effect_apply`")continue;
            if(GiftResourceScript.Integers(apply.Section("param")) is [3 or 5 or 13,0] counts)
                buffs.Add(id,new((byte)counts[0]));
        }
        foreach(var (item,body) in Rows(resources.OptionalText("etc/variousbuffstackablelist.etc")??""))
        {
            var list=new GiftResourceScript(body).Section("buff list");
            if(uint.TryParse(list,NumberStyles.None,CultureInfo.InvariantCulture,out uint id)&&buffs.TryGetValue(id,out var effect))
                catalog._effects.Add(item,effect);
        }
        return catalog;
    }
    public LocalPotionDefinition? TryParse(LocalItemTemplate template,string definition)
    {
        if(!_effects.TryGetValue(template.TemplateId,out var effect)||template.Kind!=LocalItemKind.Stackable||template.FirstBagSlot!=65)return null;
        try
        {
            var script=new GiftResourceScript(definition);
            if(!IsCandidate(script)||script.Fields.Any(f=>!Allowed.Contains(f.Name))
                ||script.Section("usable event") is not ("" or "2284")||script.Section("usable job")!="`[all]`"
                ||script.Section("action usable place") is not ("`[village]` `[seria room]`" or "`[seria room]` `[village]` `[dont use assult]`")
                ||script.Section("cool time")!="60000"||script.Section("cooltime maintenance")!="1 1 1"
                ||script.Section("impossible contents")!="`ban redeemitem`")return null;
            return new(template.TemplateId,template.ResourceHash,96,255,ushort.MaxValue,null,null,60000,null)
                {AcquisitionTemplate=template,Wisdom=effect};
        }
        catch(InvalidDataException){return null;}
    }
}
