#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>Current client compound, generated rare and absolute bind tables, not a list of hard-coded grants.</summary>
public sealed class PvfAvatarCompoundCatalog
{
    public sealed record Candidate(uint Item,int Weight);
    public sealed record Pool(Candidate[] Normal, Candidate[] Rare, int Rate, int Plus, int Goal);
    private readonly PvfContentStore items;
    private readonly PvfAvatarAbilityCatalog abilities;
    private readonly Dictionary<string,JsonElement> jobs = new(StringComparer.Ordinal);
    private readonly Dictionary<string,HashSet<uint>> specials = new(StringComparer.Ordinal);
    private readonly JsonElement common;
    private readonly Dictionary<string,int[]> steps = new();
    private readonly Dictionary<string,int[]> goals = new();
    public int JobCount => jobs.Count;
    public int SpecialCount => specials.Values.Sum(x=>x.Count);

    public PvfAvatarCompoundCatalog(PvfGameContent live)
    {
        const string root = "etc/chn_compound/";
        items=live.Items;
        abilities=new PvfAvatarAbilityCatalog(live.Documents.Tokens("skill/abilitydatas.dat"));
        JsonElement Sections(string path)=>PvfDocuments.Sections(live.Documents.Tokens(path));
        common=Sections(root+"compoundavatarcommon.etc");
        foreach(string name in PvfTokens.List(live.Source.Read(root+"compoundavatar.etc")).Values)
        {
            var doc=Sections(root+name.ToLowerInvariant());
            var job=Values(doc,"[character type]").FirstOrDefault().GetString();
            if(!string.IsNullOrWhiteSpace(job)) jobs.Add(job,doc);
        }
        var absolute=Sections("etc/chn_absolute_bind_cube.etc");
        steps=Pairs(absolute,"[absolute bind plus value]",3);
        goals=Pairs(absolute,"[output avatar goal value]",1);
        foreach(var row in absolute.GetProperty("[absolute bind plus rare]").EnumerateArray())
        {
            string? job=null;
            foreach(var token in row.EnumerateArray())
            {
                if(token.ValueKind==JsonValueKind.String && token.GetString()!.StartsWith('[')) job=token.GetString();
                else if(job!=null && token.ValueKind==JsonValueKind.Number && token.TryGetUInt32(out var id)) Add(job,id);
            }
        }
        var active=new List<string>();
        string section="";
        foreach(var token in live.Documents.Tokens("etc/chn_bindcuberareavatarlist.etc").EnumerateArray())
        {
            JsonElement value=token[1];
            if(token[0].GetInt32()==3)
            {
                section=value.GetString() ?? "";
                if(section=="[job group]" || section=="[/job group]") active.Clear();
            }
            else if(section=="[usable job]" && value.ValueKind==JsonValueKind.String) active.Add(value.GetString()!);
            else if(section=="[item index]" && value.ValueKind==JsonValueKind.Number && value.TryGetUInt32(out var id))
                foreach(string job in active) Add(job,id);
        }
        if(jobs.Count==0 || steps.Count==0 || goals.Count==0 || specials.Count==0)
            throw new InvalidDataException("Empty avatar compound table");
    }

    private void Add(string job,uint item)
    {
        if(item==0 || !jobs.ContainsKey(job)) return;
        if(!specials.TryGetValue(job,out var group)) specials.Add(job,group=new());
        group.Add(item);
    }
    private static JsonElement[] Values(JsonElement doc,string field) =>
        doc.TryGetProperty(field,out var list) && list.GetArrayLength()!=0 ? list[0].EnumerateArray().ToArray() : Array.Empty<JsonElement>();
    private static Dictionary<string,int[]> Pairs(JsonElement doc,string field,int width)
    {
        var tokens=Values(doc,field);
        var result=new Dictionary<string,int[]>();
        if(tokens.Length%(width+1)!=0) throw new InvalidDataException("Invalid part row "+field);
        for(int i=0;i<tokens.Length;i+=width+1)
            result.Add(tokens[i].GetString()!,tokens.Skip(i+1).Take(width).Select(t=>t.GetInt32()).ToArray());
        return result;
    }
    public static string Part(string type) => type switch
    {
        "[breast avatar]" => "neck", "[waist avatar]" => "belt",
        "[hat avatar]" or "[hair avatar]" or "[face avatar]" or "[coat avatar]" or "[pants avatar]" or "[shoes avatar]" => type[1..^8],
        _ => throw new InvalidDataException("Not a compoundable part")
    };
    public Pool Resolve(string job, string type, byte level, int grade, byte option, uint left, uint right)
    {
        string part=Part(type);
        if(!jobs.TryGetValue(job,out var doc) || !steps.TryGetValue(part,out var plus) || !goals.TryGetValue(part,out var goal)
           || grade is <1 or >3 || goal[0]<=0 || plus[grade-1]<=0) throw new InvalidDataException("No compound rule");
        var key=grade>=2?"[upper rare rate]":"[rare rate]";
        if(!Pairs(doc,key,1).TryGetValue(part,out var rates) && !Pairs(common,key,1).TryGetValue(part,out rates))
            throw new InvalidDataException("Missing compound rate");
        var normal=new Dictionary<uint,int>(); var rare=new Dictionary<uint,int>();
        void Consider(uint id,int weight,bool rareOnly)
        {
            if (id is 0 or >int.MaxValue || id==left || id==right || weight<=0) return;
            var item=items.FindEquipment(id);
            if (item==null) return;
            var rule=PvfEquipmentRules.Read(item);
            if(rule==null || rule.Type!=type || !PvfEquipmentRules.MeetsBaseRequirements(rule,level,job,type)) return;
            if(!item.Sections.TryGetProperty("[grade]",out _)) return;
            int tier=PvfAvatarRecastCatalog.Number(item,"[grade]");
            if(tier<grade || tier>3 || (rareOnly && tier!=3) || !PvfAvatarOptions.Allows(item,option,abilities,job)) return;
            (tier==3 ? rare : normal).TryAdd(id,weight);
        }
        var list=Values(doc,"["+part+" avatar]");
        // Element zero is a group parameter, not an equipment ID. The remaining pairs are ID/relative weight.
        for(int i=1;i+1<list.Length;i+=2)
            if(list[i].TryGetUInt32(out uint id) && list[i+1].TryGetInt32(out int weight)) Consider(id,weight,false);
        if(specials.TryGetValue(job,out var pool)) foreach(uint id in pool.Order()) Consider(id,1,true);
        static Candidate[] ArrayOf(Dictionary<uint,int> rows)=>rows.Select(x=>new Candidate(x.Key,x.Value)).ToArray();
        if(rare.Count==0) throw new InvalidDataException("No compatible rare target or option");
        return new Pool(ArrayOf(normal),ArrayOf(rare),Math.Clamp(rates[0],0,10000),plus[grade-1],goal[0]);
    }
}