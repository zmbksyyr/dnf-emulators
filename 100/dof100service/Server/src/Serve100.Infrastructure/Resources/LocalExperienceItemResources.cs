using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>经验类道具的效果。只读取效果、等级、职业、冷却和使用场所，其余字段不影响使用。</summary>
public sealed class LocalExperienceItemResources : ILocalExperienceItemCatalog
{
    private ImmutableDictionary<uint,LocalExperienceItemDefinition> _definitions=ImmutableDictionary<uint,LocalExperienceItemDefinition>.Empty;
    public LocalExperienceItemDefinition? GetExperienceItem(uint template)=>_definitions.GetValueOrDefault(template);
    public bool Prepare(LocalItemTemplate template,string text)
    {
        if(!text.Contains("[exp bonus rate]",StringComparison.Ordinal)
            &&!LocalExperienceBookResources.IsBook(template.TemplateId)&&!text.Contains("[increase status type]",StringComparison.Ordinal)
            &&!text.Contains("[quest exp bonus rate]",StringComparison.Ordinal))return false;
        LocalExperienceItemDefinition parsed;
        try{parsed=LocalExperienceBookResources.IsBook(template.TemplateId)?LocalExperienceBookResources.Parse(template,text):Parse(template,text);}catch(InvalidDataException){return false;}
        _definitions=_definitions.SetItem(template.TemplateId,parsed);return true;
    }
    public static LocalExperienceItemDefinition Parse(LocalItemTemplate template,string text)
    {
        if(!LocalItemRules.ValidTemplate(template)||template.Kind!=LocalItemKind.Stackable||template.FirstBagSlot!=65)
            throw new InvalidDataException("Experience item is not in the consumable bag");
        var script=new GiftResourceScript(text);
        if(script.Has("exp bonus rate"))return ClearGrowth(template,script);
        if(script.Has("quest exp bonus rate"))return QuestGrowth(template,script);
        var match=Regex.Match(script.Section("increase status type"),@"^`\[(expUp|expUpByPercent|expUpByTable)\]`\s+(\d+(?:\s+\d+)*)$");
        if(!match.Success)throw new InvalidDataException("Experience item has no direct EXP effect");
        uint[] values=GiftResourceScript.Integers(match.Groups[2].Value);
        if(values.Any(n=>n==0||n>int.MaxValue))throw new InvalidDataException("Experience effect requires positive native I32 parameters");
        LocalExperienceItemKind kind=match.Groups[1].Value switch
        {"expUp"=>LocalExperienceItemKind.Fixed,"expUpByPercent"=>LocalExperienceItemKind.Percent,_=>LocalExperienceItemKind.Table};
        var bands=ImmutableArray<LocalExperienceBand>.Empty;
        if(kind==LocalExperienceItemKind.Table)
        {
            if(values.Length%3!=0||values.Length>300)throw new InvalidDataException("Experience level table is incomplete or too large");
            var rows=ImmutableArray.CreateBuilder<LocalExperienceBand>();uint last=0;
            for(int i=0;i<values.Length;i+=3)
            {
                if(values[i]<=last||values[i]>values[i+1]||values[i+1]>100)
                    throw new InvalidDataException("Experience level table is invalid or overlapping");
                rows.Add(new((byte)values[i],(byte)values[i+1],values[i+2]));last=values[i+1];
            }
            bands=rows.ToImmutable();
        }
        return new(template,kind,kind==LocalExperienceItemKind.Table?0:values[0],bands,
            Maximum(template,script,LocalProgressionRules.MaximumLevel-1),
            script.Scalar("cool time",0,int.MaxValue),CooldownGroup(script),script.Places())
        {ImpossibleJobs=script.JobMask("impossible jobs")};
    }
    private static byte Maximum(LocalItemTemplate template,GiftResourceScript script,int fallback)
        =>(byte)Math.Max(template.MinimumLevel,script.Scalar("maximum level",(uint)fallback,LocalProgressionRules.MaximumLevel));
    private static uint? CooldownGroup(GiftResourceScript script)=>script.Has("cooltime group")?script.Scalar("cooltime group",0):null;
    private static uint Duration(GiftResourceScript script)
        =>GiftResourceScript.Numbers(script.Section("stat change duration")) is [>0 and <=int.MaxValue and var value,..]?(uint)value
            :throw new InvalidDataException("Growth drug has no duration");
    private static uint Percent(GiftResourceScript script,string field)
    {
        if(!decimal.TryParse(script.Section(field),NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out decimal rate)||rate<=0||rate>10000)
            throw new InvalidDataException("Growth drug has no usable bonus");
        return Math.Max(1,(uint)(rate*100));
    }
    private static LocalExperienceItemDefinition ClearGrowth(LocalItemTemplate template,GiftResourceScript script)
    {
        // 只有结算时的活动叠加、亡者峡谷加成差异未单列数值标签，不参与使用判断。
        string explain=script.Section("explain");
        bool stacks=explain.Contains("效果会重叠")||explain.Contains("效果可以叠加")||explain.Contains("效果会叠加");
        return new(template,LocalExperienceItemKind.ClearGrowth,Percent(script,"exp bonus rate"),[],Maximum(template,script,LocalProgressionRules.MaximumLevel),
            script.Scalar("cool time",0,int.MaxValue),CooldownGroup(script),script.Places())
        {DurationMilliseconds=Duration(script),DailyLimit=(byte)script.Scalar("total usable count",0,byte.MaxValue),
            UsableDungeons=[..GiftResourceScript.Numbers(script.Section("action usable dungeon")).Where(id=>id is >0 and <uint.MaxValue).Select(id=>(uint)id)],
            ImpossibleJobs=script.JobMask("impossible jobs"),StackWithEvent=stacks,ExcludeValley=explain.Contains("亡者峡谷")};
    }
    private static LocalExperienceItemDefinition QuestGrowth(LocalItemTemplate template,GiftResourceScript script)
    {
        byte maximum=Maximum(template,script,LocalProgressionRules.MaximumLevel);
        uint duration=Duration(script);
        return new(template,LocalExperienceItemKind.QuestGrowth,Percent(script,"quest exp bonus rate"),[],
            (byte)Math.Min(maximum,script.Scalar("quest exp bonus rate limit level",maximum)),
            script.Scalar("cool time",0,int.MaxValue),CooldownGroup(script),script.Places())
        {DurationMilliseconds=duration,DailyLimit=(byte)script.Scalar("total usable count",0,byte.MaxValue),ImpossibleJobs=script.JobMask("impossible jobs")};
    }
}
