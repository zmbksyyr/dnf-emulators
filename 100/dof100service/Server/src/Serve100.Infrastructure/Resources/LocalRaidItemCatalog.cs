using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalRaidItemCatalog(PvfResourceProvider provider,LocalPvfItemTemplates items):ILocalRaidItemCatalog
{
    private readonly CommerceResourceTexts _resources=new(provider);
    private readonly ConcurrentDictionary<uint,(string Action,uint Value)> _actions=new();
    private readonly ConcurrentDictionary<uint,bool> _fallen=new();
    private readonly ConcurrentDictionary<uint,LocalQuestEpicRule?> _quests=new();
    private Lazy<ImmutableDictionary<uint,ImmutableArray<LocalSealCageSet>>> Cages=>_cages??=new(ReadCages);
    private Lazy<ImmutableDictionary<uint,ImmutableArray<LocalSealCageSet>>>? _cages;
    private LocalFallenTable? _table;

    public ImmutableArray<LocalSealCageSet> SealCage(uint ticket)=>Action(ticket) is ("epic converter select type",var group)
        ?Cages.Value.GetValueOrDefault(group,[]):[];
    public int? Pattern(uint item)=>Action(item) is ("add ozma dedicated option",<3 and var kind)?(int)kind:null;
    private (string Action,uint Value) Action(uint item)=>_actions.GetOrAdd(item,id=>
    {
        if(_resources.TryResolve("stackable",id) is not {} path)return ("",0);
        var script=new GiftResourceScript(_resources.Text(path));
        return script.Tags("action type") is [var tag]&&GiftResourceScript.Numbers(script.Section("action type")) is [>=0 and var value]
            ?(tag,(uint)value):("",0);
    });

    // epicitemconverter.etc 的 [select type] 组：每行为“套装号 (装备 权重)…”，权重 0 的只作材料。
    private ImmutableDictionary<uint,ImmutableArray<LocalSealCageSet>> ReadCages()
    {
        var result=ImmutableDictionary.CreateBuilder<uint,ImmutableArray<LocalSealCageSet>>();
        foreach(string text in Blocks(_resources.Text("etc/epicitemconverter.etc"),"group").Where(g=>g.Contains("[select type]",StringComparison.Ordinal)))
        {
            uint group=GiftResourceScript.Integers(text.Split('\n')[0].Trim())[0];
            result[group]=[..Blocks(text,"equipment").Select(row=>
            {
                uint[] values=GiftResourceScript.Integers(row);
                return new LocalSealCageSet(values[0],[..values.Skip(1).Chunk(2).Select(x=>new LocalRaidItemWeight(x[0],(int)x[1]))]);
            })];
        }
        return result.ToImmutable();
    }

    public LocalFallenTable Fallen=>_table??=ReadFallen();
    private LocalFallenTable ReadFallen()
    {
        string text=_resources.Text("etc/compoundblackpurgatory.etc");
        uint[] Row(string tag)=>GiftResourceScript.Integers(Blocks(text,tag).Single());
        return new([..Row("remodel gauge").Select(x=>(int)x)],[..Row("result item")]);
    }

    // [remodel group] 1 为智慧的引导，2 为堕落的遗影。转甲后的装备只写了词条来源。
    public bool IsFallen(uint equipment)=>_fallen.GetOrAdd(equipment,id=>
    {
        for(int depth=0;depth<2&&_resources.TryResolve("equipment",id) is {} path;depth++)
        {
            var script=new GiftResourceScript(_resources.Text(path));
            if(GiftResourceScript.Numbers(script.Section("remodel group")) is [var group,..])return group==2;
            if(GiftResourceScript.Numbers(script.Section("import ability script")) is not [>0 and var source,..])return false;
            id=(uint)source;
        }
        return false;
    });

    public LocalQuestEpicRule? QuestEpic(uint group)=>_quests.GetOrAdd(group,id=>
    {
        // 配置表只写了费用，三个能力组对应的礼盒由任务奖励确定。
        uint box=id switch {3=>10313457,4=>10316034,5=>490021465,_=>0};
        if(box==0||_resources.TryResolve("stackable",box) is not {} path)return null;
        string? text=Blocks(_resources.Text("etc/epicitemexchange.etc"),"ability group").SingleOrDefault(b=>b.Split('\n')[0].Trim()==id.ToString());
        if(text is null)return null;
        var script=new GiftResourceScript(text);
        var features=script.Tags("exchanged item feature");
        return new([..Blocks(_resources.Text(path),"equipment").SelectMany(b=>GiftResourceScript.Integers(b).Chunk(2)).Select(x=>x[0]).Distinct()],
            [..GiftResourceScript.Integers(script.Section("required item")).Chunk(2).Select(x=>(x[0],x[1]))],
            script.Scalar("require default gold",0),features.Contains("ban transport stone"),features.Contains("set disjoint instance type"));
    });

    public LocalItemTemplate Equipment(uint id)
    {
        items.PrepareGm(id);
        return items.GetGm(id) is {Kind:not LocalItemKind.Stackable} row?row:throw new InvalidDataException("缺少变换结果的装备资源。");
    }

    private static IEnumerable<string> Blocks(string text,string tag)=>Regex.Matches(text.Replace("\r",""),
        @"(?ms)^\["+Regex.Escape(tag)+@"\]\s*(.*?)^\[/"+Regex.Escape(tag)+@"\]").Select(m=>m.Groups[1].Value.Trim());
}
