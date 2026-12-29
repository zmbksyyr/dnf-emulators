using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal sealed class LocalWisdomPotionCatalog
{
    private readonly Dictionary<uint,LocalWisdomPotion> _effects=[];
    private LocalWisdomPotionCatalog(){}
    private static bool IsCandidate(GiftResourceScript script)=>
        script.Section("stackable type")=="`[expert town potion]` 0"&&script.Section("minimum level")=="96";
    /// <summary>满级城镇药水里还有别的效果，只有确认属于追击药水的才由这里处理。</summary>
    public bool Handles(uint template)=>_effects.TryGetValue(template,out var effect)&&effect.Bonus!=0;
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
            if(body.Contains("`the_watcher_of_crack_break_in_rate_up`",StringComparison.Ordinal))
            {
                if(Pursuit(id,body) is {} pursuit)buffs.Add(id,pursuit);
                continue;
            }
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
    // 参数为每个目标怪物增加的权重和怪物编号。目标必须与该副本的常规乱入怪物一致。
    private static LocalWisdomPotion? Pursuit(uint id,string body)
    {
        var row=new GiftResourceScript(body);
        var effect=new GiftResourceScript(CommerceResourceTexts.Block(body,"effect"));
        var apply=new GiftResourceScript(CommerceResourceTexts.Block(body,"apply type"));
        uint dungeon=row.Section("apply dungeon type") switch
        {
            "`dugeon index` 100002511"=>LocalWisdomRules.Watcher,
            "`dugeon index` 100002512"=>LocalWisdomRules.EndGuide,_=>0
        };
        uint[] targets=dungeon==LocalWisdomRules.Watcher?[109013261]:[109013265,109013266,109013267,109013268,109013269];
        if(dungeon==0||row.Section("party member count")!="1 1"||apply.Section("type")!="`effect_apply`"
            ||GiftResourceScript.Integers(effect.Section("param")) is not [>0 and <LocalWisdomRules.Denominator,..] param
            ||!param.Skip(1).Order().SequenceEqual(targets)
            ||GiftResourceScript.Integers(apply.Section("param")) is not [>0 and <=13,0] counts)return null;
        return new((byte)counts[0]){Dungeon=dungeon,Bonus=param[0],Buff=id};
    }
    public LocalPotionDefinition? TryParse(LocalItemTemplate template,string definition)
    {
        if(!_effects.TryGetValue(template.TemplateId,out var effect)||template.Kind!=LocalItemKind.Stackable||template.FirstBagSlot!=65)return null;
        try
        {
            var script=new GiftResourceScript(definition);
            return new(template.TemplateId,template.ResourceHash,byte.Parse(script.Section("minimum level")??"96",CultureInfo.InvariantCulture),255,template.UsableJobs,null,null,script.Scalar("cool time",60000,int.MaxValue),
                script.Has("cooltime group")?script.Scalar("cooltime group",0):null)
                {AcquisitionTemplate=template,Wisdom=effect};
        }
        catch(InvalidDataException){return null;}
    }
}
