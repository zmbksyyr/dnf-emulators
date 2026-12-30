#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

// Independent weekly-system evidence. A PVF entry or menu asset is not an entitlement.
public sealed class PvfChnWeeklyMissionCatalog
{
    public const string Path = "etc/chn_weeklymissionsystem.etc";
    public sealed record Entry(int Id,int Type,int[] Values,string[] Dungeons,int Target,int Item,int Quantity,
        int ClearQuest,int[] Npc,int[] Restrictions);
    public sealed record Group(int Category,int Slot,int[] Ids);
    public enum Gate { Level, MissingOpeningDefinition, OpeningIncomplete, MissingClearDefinition, ClearIncomplete, EligibleByTable }
    public int Level { get; }
    public int OpeningQuest { get; }
    public string[] Views { get; }
    public IReadOnlyDictionary<int,Entry> Missions { get; }
    public IReadOnlyList<Group> Groups { get; }
    private readonly HashSet<int> definitions;

    public Gate Evaluate(int id,int level,IReadOnlySet<int> completed)
    {
        var row=Missions[id];
        if (level<Level) return Gate.Level;
        if (!definitions.Contains(OpeningQuest)) return Gate.MissingOpeningDefinition;
        if (!completed.Contains(OpeningQuest)) return Gate.OpeningIncomplete;
        if (row.ClearQuest!=0 && !definitions.Contains(row.ClearQuest)) return Gate.MissingClearDefinition;
        if (row.ClearQuest!=0 && !completed.Contains(row.ClearQuest)) return Gate.ClearIncomplete;
        return Gate.EligibleByTable;
    }

    public PvfChnWeeklyMissionCatalog(PvfGameContent content)
    {
        var source=content.Source;
        var sections=PvfTokens.Sections(source.Read(Path),quotedLabels:false);
        var root=PvfSectionTree.Build(sections,new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {"mission data table","mission info","mission category"});
        static PvfSectionNode Field(PvfSectionNode p,string name)
            => p.All(name).SingleOrDefault() ?? throw new InvalidDataException("Missing weekly field: "+name);
        static int[] Numbers(PvfSectionNode p)
        {
            if (p.Tokens.Any(t=>!t.IsInteger)) throw new InvalidDataException("Invalid weekly integers: "+p.Name);
            return p.Tokens.Select(t=>t.Bits).ToArray();
        }
        static int One(PvfSectionNode p,string name)=>Numbers(Field(p,name)).Single();
        static int[] Optional(PvfSectionNode p,string name)=>p.All(name).SingleOrDefault() is {} value?Numbers(value):Array.Empty<int>();
        Level=One(root,"limit level");OpeningQuest=One(root,"open quest index");
        Views=new[]{"main ui path","status ui path","reward ui path"}.Select(k=>Field(root,k).Values.Single().ToLowerInvariant()).ToArray();
        if(Level<1 || OpeningQuest<=0 || Views.Distinct().Count()!=3 || Views.Any(p=>!p.StartsWith("ui/chn_weeklymissionsystem/",StringComparison.Ordinal)||!source.Contains(p)))
            throw new InvalidDataException("Invalid weekly views or admission");
        var info=root.All("mission info").ToDictionary(p=>One(p,"mission id"));
        var entries=new Dictionary<int,Entry>();
        foreach(var row in root.All("mission data table"))
        {
            int id=One(row,"id");var reward=Numbers(Field(row,"reward"));
            if(id<=0 || !info.TryGetValue(id,out var detail) || reward.Length!=2 || reward.Any(n=>n<=0))
                throw new InvalidDataException("Invalid weekly mission or reward");
            var value=row.Children.Single(n=>n.Name is "value" or "value list");
            var item=new Entry(id,One(row,"type"),Numbers(value),Field(row,"dungeon type").Values.ToArray(),One(row,"clear"),
                reward[0],reward[1],One(detail,"clear quest index"),Optional(detail,"npc info"),Optional(detail,"anti evil index"));
            if(item.Target<=0 || item.ClearQuest<0 || !entries.TryAdd(id,item)) throw new InvalidDataException("Weekly mission contract");
        }
        if(entries.Count==0 || entries.Count!=info.Count) throw new InvalidDataException("Weekly table/detail mismatch");
        var groups=new List<Group>();
        foreach(var category in root.All("mission category"))
        {
            int key=Numbers(category).Single();var fields=category.Children;
            if(fields.Count==0 || fields.Count%2!=0) throw new InvalidDataException("Unpaired weekly group");
            for(int i=0;i<fields.Count;i+=2)
            {
                if(fields[i].Name!="select group" || fields[i+1].Name!="mission id") throw new InvalidDataException("Weekly group order");
                int slot=Numbers(fields[i]).Single();var ids=Numbers(fields[i+1]);
                if(slot<=0 || ids.Length==0 || ids.Distinct().Count()!=ids.Length || ids.Any(x=>!entries.ContainsKey(x))
                    || groups.Any(g=>g.Category==key&&g.Slot==slot)) throw new InvalidDataException("Invalid weekly group");
                groups.Add(new Group(key,slot,ids));
            }
        }
        if(groups.Count==0) throw new InvalidDataException("No weekly categories");
        Missions=entries;Groups=groups;
        definitions=content.Items.QuestRecords().Select(q=>checked((int)q.Id)).ToHashSet();
    }
}
