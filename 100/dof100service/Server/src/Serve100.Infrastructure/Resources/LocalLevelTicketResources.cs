using System.Collections.Immutable;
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
        if(!CanAcquire(script)||!LocalItemRules.ValidTemplate(template))throw new InvalidDataException("Level ticket has no level-up action");
        return new(template,(byte)script.Scalar("maximum level",99,99),script.Scalar("cool time",0,int.MaxValue))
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
        &&CanAcquire(new GiftResourceScript(text));
    internal static bool CanAcquire(GiftResourceScript script)=>script.Tags("action type").Contains("level up ticket");
}
