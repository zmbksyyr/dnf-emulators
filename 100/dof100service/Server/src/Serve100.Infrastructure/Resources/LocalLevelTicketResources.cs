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
        var explain=script.Section("explain");
        return new(template,(byte)script.Scalar("maximum level",99,99),script.Scalar("cool time",0,int.MaxValue))
            {QuestGrades=QuestGrades(explain),LevelWeights=Weights(script),QuestGold=explain.Contains("只能获得金币奖励",StringComparison.Ordinal)};
    }
    private static ImmutableArray<(byte Levels,int Weight)> Weights(GiftResourceScript script)
    {
        if(!script.Has("levelup range"))return [];
        var range=GiftResourceScript.Integers(script.Section("levelup range"));
        if(range is not [>0 and <=LocalProgressionRules.MaximumLevel])
            throw new InvalidDataException("Invalid level ticket range");
        if(range[0]==1)return [];
        // 本版 [booster info] 中 [etc] 是 1 接多组 (1, 权重, 等级增量)。
        // 固定升多级的券也有整张表，只有目标等级的权重非零。
        var block=script.Fields.SkipWhile(f=>f.Name!="booster info").TakeWhile(f=>f.Name!="/booster info")
            .FirstOrDefault(f=>f.Name=="etc");
        var values=GiftResourceScript.Integers(block?.Value??"");
        if(values[0]!=1||values.Length!=1+3*range[0])throw new InvalidDataException("Invalid level ticket weight table");
        var choices=ImmutableArray.CreateBuilder<(byte,int)>();
        long total=0;
        for(int i=1;i<values.Length;i+=3)
        {
            uint weight=values[i+1],levels=values[i+2];
            if(values[i]!=1||levels!=1+i/3)throw new InvalidDataException("Invalid level ticket weight row");
            total+=weight;
            if(total>int.MaxValue)throw new InvalidDataException("Level ticket weight sum exceeds supported range");
            if(weight>0)choices.Add(((byte)levels,(int)weight));
        }
        if(total==0)throw new InvalidDataException("Level ticket has no weighted outcomes");
        return choices.ToImmutable();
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
