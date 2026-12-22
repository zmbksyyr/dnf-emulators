using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalLevelTicketResources:ILocalLevelTicketCatalog
{
    private ImmutableDictionary<uint,LocalLevelTicketDefinition> _definitions=ImmutableDictionary<uint,LocalLevelTicketDefinition>.Empty;
    public LocalLevelTicketDefinition? GetLevelTicket(uint template)=>_definitions.GetValueOrDefault(template);
    public void Prepare(LocalItemTemplate template,string text)
    {
        if(!IsTicket(text))return;
        try{_definitions=_definitions.SetItem(template.TemplateId,Parse(template,text));}
        catch(InvalidDataException){/* Acquisition does not imply a supported use contract. */}
    }
    public static LocalLevelTicketDefinition Parse(LocalItemTemplate template,string text)
    {
        var script=new GiftResourceScript(text);
        RequireMetadata(script);
        var acquired=LocalPvfGiftItemTemplates.Parse(template.TemplateId,false,text,template.ResourceHash);
        if(!LocalItemRules.ValidTemplate(template)||!LocalItemRules.SameBoxSourceTemplate(template,acquired))
            throw new InvalidDataException("Level ticket differs from its complete acquisition identity");
        return new(template,(byte)Number(script,"maximum level",99,99),Number(script,"cool time",0,int.MaxValue))
            {QuestGrades=QuestGrades(script.Section("explain"))};
    }
    // The use description is the only per-ticket statement of which quests the
    // level-up completes (Lv10~19: 外传, Lv10~29: 主线, event 1~40: 主线及普通).
    internal static ImmutableArray<string> QuestGrades(string explain)
    {
        var grades=new List<string>();
        if(explain.Contains("主线",StringComparison.Ordinal))grades.Add("epic");
        if(explain.Contains("普通任务",StringComparison.Ordinal))grades.Add("normal");
        if(explain.Contains("外传",StringComparison.Ordinal)||grades.Count==0)grades.Add("side");
        return [..grades];
    }
    internal static bool IsTicket(string text)=>text.Contains("[level up ticket]",StringComparison.Ordinal)
        &&new GiftResourceScript(text).Section("action type")=="`[level up ticket]`";
    internal static bool CanAcquire(GiftResourceScript script)
    {
        if(script.Section("action type")!="`[level up ticket]`")return false;
        try{RequireMetadata(script);return true;}catch(InvalidDataException){return false;}
    }
    internal static void RequireMetadata(GiftResourceScript script)
    {
        string[] fields=["name","explain","flavor text","grade","rarity","usable job","attach type","cool time","icon","icon mark",
            "stackable type","move wav","minimum level","maximum level","action type","usable game server type","levelup range","stack limit","impossible contents",
            "expiration date","usable period","daily delete item","weekly delete item","resent day","item category",
            // Shop/gift metadata only: never charged or enforced on use.
            "price","need material","npc gift disallowance","action usable place"];
        if(script.Fields.Any(f=>!fields.Contains(f.Name.TrimStart('/'),StringComparer.Ordinal))
            ||script.Fields.GroupBy(f=>f.Name).Any(g=>g.Count()!=1&&g.Key is not ("impossible contents" or "/impossible contents")))
            throw new InvalidDataException("Level ticket has unsupported or repeated fields");
        // Some one-day tickets split their restrictions across two blocks. Validate each
        // block separately so a later restriction cannot be hidden by the first one.
        foreach(string field in new[]{"usable job","action type","impossible contents","item category","need material","action usable place"})
        {
            var blocks=script.Fields.Where(f=>f.Name==field).ToArray();
            if(blocks.Length!=script.Fields.Count(f=>f.Name=="/"+field)
                ||blocks.Any(b=>!script.Fields.Any(end=>end.Start==b.End&&end.Name=="/"+field&&end.Value.Length==0)))
                throw new InvalidDataException("Level ticket block is incomplete");
        }
        if(script.Section("stackable type")!="`[etc]` 1"
            ||script.Section("action type")!="`[level up ticket]`"||script.Section("levelup range")!="1"
            ||script.Section("usable game server type") is not ("" or "-1")
            // `event` is a shop/inventory display category; PC-bang tickets stay closed.
            ||script.Section("item category") is not ("" or "`event`")
            ||script.Fields.Any(f=>f.Name=="action usable place"&&!Regex.IsMatch(f.Value,@"^(?:`\[(?:village|seria room|dont use assult)\]`\s*)+$"))
            ||script.Fields.Any(f=>f.Name=="resent day"&&f.Value!="1")
            ||script.Fields.Any(f=>f.Name=="impossible contents"&&!Regex.IsMatch(f.Value,@"^(?:`(?:hardcore mode|gift|ban redeemitem)`\s*)*$")))
            throw new InvalidDataException("Level ticket requires an unsupported action, range or server qualification");
        uint minimum=Number(script,"minimum level",1,99),maximum=Number(script,"maximum level",99,99);
        if(minimum==0||maximum<minimum)throw new InvalidDataException("Level ticket level range is invalid");
        Number(script,"cool time",0,int.MaxValue);
    }
    private static uint Number(GiftResourceScript script,string field,uint fallback,uint maximum)
        =>!script.Fields.Any(f=>f.Name==field)?fallback:uint.TryParse(script.Section(field),NumberStyles.None,CultureInfo.InvariantCulture,out uint n)&&n<=maximum
            ?n:throw new InvalidDataException("Level ticket scalar is invalid: "+field);
}
