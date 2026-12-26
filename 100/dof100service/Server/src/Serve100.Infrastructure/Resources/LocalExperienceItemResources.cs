using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Frozen direct EXP definitions reached by the existing item preparation roots.</summary>
public sealed class LocalExperienceItemResources : ILocalExperienceItemCatalog
{
    private ImmutableDictionary<uint,LocalExperienceItemDefinition> _definitions=ImmutableDictionary<uint,LocalExperienceItemDefinition>.Empty;
    private static readonly string[] Jobs=["swordman","fighter","gunner","mage","priest","at gunner","thief","at fighter",
        "at mage","demonic swordman","creator mage","at swordman","knight","demonic lancer","at priest","gun blader"];
    private static readonly HashSet<string> Allowed=new(StringComparer.Ordinal)
    {
        "name","name2","explain","basic explain","flavor text","grade","rarity","usable job","attach type","minimum level",
        "maximum level","icon","icon mark","field image","weight","price","value","stackable type","item group name","move wav",
        "use wav","stack limit","increase status type","impossible jobs","item category","impossible contents","expiration date",
        "usable period","daily delete item","weekly delete item","cool time","cooltime group","action usable place","display exp up info",
        "need material","purchase limit"
    };
    public LocalExperienceItemDefinition? GetExperienceItem(uint template)=>_definitions.GetValueOrDefault(template);
    public bool Prepare(LocalItemTemplate template,string text)
    {
        if(!text.Contains("[exp bonus rate]",StringComparison.Ordinal)
            &&!LocalExperienceBookResources.IsBook(template.TemplateId)&&!text.Contains("[increase status type]",StringComparison.Ordinal)
            &&!text.Contains("`[quest_growth_drug]`",StringComparison.Ordinal))return false;
        LocalExperienceItemDefinition parsed;
        try{parsed=LocalExperienceBookResources.IsBook(template.TemplateId)?LocalExperienceBookResources.Parse(template,text):Parse(template,text);}catch(InvalidDataException){return false;}
        _definitions=_definitions.SetItem(template.TemplateId,parsed);return true;
    }
    public static LocalExperienceItemDefinition Parse(LocalItemTemplate template,string text)
    {
        var script=new GiftResourceScript(text);
        if(script.Section("exp bonus rate").Length!=0)return ClearGrowth(template,text,script);
        if(script.Section("action type")=="`[quest_growth_drug]`")return QuestGrowth(template,text,script);
        foreach(var field in script.Fields)
            if(!Allowed.Contains(field.Name.TrimStart('/')))
                throw new InvalidDataException("Experience item has unsupported effects or qualifications: "+field.Name);
        foreach(string field in new[]{"increase status type","usable job","impossible jobs","impossible contents","item category","action usable place","need material","purchase limit"})
        {
            int opens=script.Fields.Count(f=>f.Name==field),closes=script.Fields.Count(f=>f.Name=="/"+field);
            if(opens!=closes||opens>1||script.Section("/"+field).Length!=0)
                throw new InvalidDataException("Experience item block is incomplete or repeated: "+field);
        }
        if(!LocalItemRules.ValidTemplate(template)||template.Kind!=LocalItemKind.Stackable||template.FirstBagSlot!=65
            ||script.Section("stackable type")!="`[etc]` 0"||script.Section("item group name") is not ("" or "`potion`"))
            throw new InvalidDataException("Experience item requires the verified ordinary etc core");
        var acquired=LocalPvfGiftItemTemplates.Parse(template.TemplateId,false,text,template.ResourceHash);
        if(!LocalItemRules.SameBoxSourceTemplate(template,acquired))
            throw new InvalidDataException("Experience item differs from its complete acquisition template");
        var match=Regex.Match(script.Section("increase status type"),@"^`\[(expUp|expUpByPercent|expUpByTable)\]`\s+(\d+(?:\s+\d+)*)$");
        if(!match.Success)throw new InvalidDataException("Experience item has no verified direct EXP effect");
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
        else if(values.Length!=1)throw new InvalidDataException("Experience scalar effect has extra arguments");
        uint minimum=Number(script,"minimum level",1,100),maximum=Number(script,"maximum level",99,100);
        if(minimum!=template.MinimumLevel||minimum==0||maximum<minimum)
            throw new InvalidDataException("Experience item level qualification is inconsistent");
        if(Number(script,"display exp up info",0,1)>1)throw new InvalidDataException("Invalid EXP display flag");
        // This server creates ordinary characters only; hardcore is not an enabled mode.
        var contents=Tags(script.Section("impossible contents"),false);
        if(contents.Any(p=>p is not ("hardcore mode" or "gift" or "ban redeemitem" or "charac cargo")))
            throw new InvalidDataException("Experience item has an unsupported content restriction");
        if(Tags(script.Section("item category"),false).Any(p=>p!="event"))
            throw new InvalidDataException("Experience item has an unsupported category restriction");
        // Native resource +78 is read by the purchase price calculation, not C44 consumption.
        // Validate its shape without charging that purchase cost again on use.
        if(script.Fields.Any(f=>f.Name=="need material"))
        {
            uint[] cost=GiftResourceScript.Integers(script.Section("need material"));
            if(cost.Length==0||cost.Length%2!=0||cost.Any(n=>n is 0 or >int.MaxValue))
                throw new InvalidDataException("Experience item purchase material metadata is malformed");
        }
        if(script.Fields.Any(f=>f.Name=="purchase limit")&&!Regex.IsMatch(script.Section("purchase limit"),@"^`account` `weekly` [1-9]\d*$"))
            throw new InvalidDataException("Experience item purchase limit metadata is unsupported");
        return new(template,kind,kind==LocalExperienceItemKind.Table?0:values[0],bands,(byte)maximum,
            Number(script,"cool time",0,int.MaxValue),CooldownGroup(script),Places(script))
        {ImpossibleJobs=ImpossibleJobs(script)};
    }
    private static uint Number(GiftResourceScript script,string name,uint fallback,uint maximum=uint.MaxValue)
    {
        if(!script.Fields.Any(f=>f.Name==name))return fallback;
        return uint.TryParse(script.Section(name),NumberStyles.None,CultureInfo.InvariantCulture,out uint n)&&n<=maximum
            ?n:throw new InvalidDataException("Invalid experience item scalar: "+name);
    }
    private static uint? CooldownGroup(GiftResourceScript script)=>script.Fields.Any(f=>f.Name=="cooltime group")
        ?Number(script,"cooltime group",0):null;
    private static ImmutableArray<string> Places(GiftResourceScript script)
    {
        var places=Tags(script.Section("action usable place"),true);
        if(places.Any(p=>p is not ("village" or "seria room" or "dungeon")))
            throw new InvalidDataException("Experience item has an unsupported scene restriction");
        return places;
    }
    private static ushort ImpossibleJobs(GiftResourceScript script)
    {
        ushort denied=0;
        foreach(string job in Tags(script.Section("impossible jobs"),false))
        {
            int index=Array.IndexOf(Jobs,job);if(index<0)throw new InvalidDataException("Unknown prohibited experience item profession");
            denied|=(ushort)(1<<index);
        }
        return denied;
    }
    private static LocalExperienceItemDefinition ClearGrowth(LocalItemTemplate template,string text,GiftResourceScript script)
    {
        // 使用资格只看实际作用和限制标签。物品名称、说明、购买条件及展示字段不限制使用。
        var duration=Regex.Match(script.Section("stat change duration"),@"^([0-9]+)\s+`myself`$");
        if(script.Section("stackable type")!="`[waste]` 0"
            ||script.Fields.Any(f=>f.Name is "stackable can not be used" or "action type" or "increase status type")
            ||!duration.Success
            ||!uint.TryParse(duration.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint milliseconds)
            ||milliseconds is 0 or >int.MaxValue
            ||!decimal.TryParse(script.Section("exp bonus rate"),NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out decimal rate)
            ||rate<=0||rate>uint.MaxValue/100m||rate*100!=decimal.Truncate(rate*100)
            ||!LocalItemRules.SameBoxSourceTemplate(template,LocalPvfGiftItemTemplates.Parse(template.TemplateId,false,text,template.ResourceHash)))
            throw new InvalidDataException("Unsupported dungeon clear growth drug");
        byte maximum=(byte)Number(script,"maximum level",LocalProgressionRules.MaximumLevel,LocalProgressionRules.MaximumLevel);
        if(maximum<template.MinimumLevel)throw new InvalidDataException("Inconsistent clear growth drug level range");
        var dungeons=script.Fields.Any(f=>f.Name=="action usable dungeon")
            ?GiftResourceScript.Integers(script.Section("action usable dungeon")).ToImmutableArray():[];
        // 只有结算时的活动叠加、亡者峡谷加成差异未单列数值标签，不参与使用判断。
        string explain=script.Fields.FirstOrDefault(f=>f.Name=="explain")?.Value??"";
        bool stacks=explain.Contains("效果会重叠")||explain.Contains("效果可以叠加")||explain.Contains("效果会叠加");
        return new(template,LocalExperienceItemKind.ClearGrowth,(uint)(rate*100),[],maximum,
            Number(script,"cool time",0,int.MaxValue),CooldownGroup(script),Places(script))
        {DurationMilliseconds=milliseconds,DailyLimit=(byte)Number(script,"total usable count",0,byte.MaxValue),
            UsableDungeons=dungeons,ImpossibleJobs=ImpossibleJobs(script),StackWithEvent=stacks,ExcludeValley=explain.Contains("亡者峡谷")};
    }
    private static LocalExperienceItemDefinition QuestGrowth(LocalItemTemplate template,string text,GiftResourceScript script)
    {
        if(script.Fields.Any(f=>f.Name.TrimStart('/') is not ("name" or "explain" or "flavor text" or "grade" or "rarity"
            or "usable job" or "attach type" or "minimum level" or "maximum level" or "weight" or "cool time"
            or "icon" or "icon mark" or "stackable type" or "move wav" or "usable period" or "expiration date"
            or "action type" or "stack limit" or "cooltime group" or "effect maintenance" or "cooltime maintenance"
            or "quest exp bonus rate" or "quest exp bonus rate limit level" or "stat change duration"
            or "total usable count" or "disable level acceleration"))
            ||script.Fields.Count(f=>f.Name=="/action type")!=1||script.Section("stackable type")!="`[waste]` 0"
            ||script.Section("cooltime group")!="326"||script.Section("cool time")!="1800000"
            ||script.Section("stat change duration")!="1800000 `myself`"
            ||script.Section("effect maintenance")!="1 1 1 0"||script.Section("cooltime maintenance")!="1 1 1"
            ||script.Section("quest exp bonus rate limit level")!=script.Section("maximum level")
            ||script.Section("maximum level") is not ("94" or "99")
            ||script.Section("total usable count") is not ("" or "1")
            ||!LocalItemRules.SameBoxSourceTemplate(template,LocalPvfGiftItemTemplates.Parse(template.TemplateId,false,text,template.ResourceHash)))
            throw new InvalidDataException("Unsupported quest growth drug restrictions");
        uint percent=script.Section("quest exp bonus rate") switch {"0.1"=>10u,"0.2"=>20u,"0.5"=>50u,
            _=>throw new InvalidDataException("Unknown quest growth drug bonus")};
        return new(template,LocalExperienceItemKind.QuestGrowth,percent,[],byte.Parse(script.Section("maximum level"),
            CultureInfo.InvariantCulture),1800000,326,[]){DailyLimit=script.Section("total usable count")=="1"?(byte)1:(byte)0};
    }
    private static ImmutableArray<string> Tags(string text,bool bracketed)
    {
        if(text.Length==0)return [];
        var matches=Regex.Matches(text,bracketed?@"\G\s*`\[([^\]]+)\]`\s*":@"\G\s*`([^`]+)`\s*");
        if(matches.Count==0||matches[^1].Index+matches[^1].Length!=text.Length)
            throw new InvalidDataException("Experience item tag list is malformed");
        var values=matches.Select(m=>m.Groups[1].Value).ToImmutableArray();
        if(values.Distinct().Count()!=values.Length)throw new InvalidDataException("Experience item repeats a restriction");
        return values;
    }
}
