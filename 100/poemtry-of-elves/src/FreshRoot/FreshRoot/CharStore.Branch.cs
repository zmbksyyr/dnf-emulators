using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace FreshRoot;
public sealed partial class CharStore
{
    public static byte GetGrowType(CharRow row)
    {
        using var doc=JsonDocument.Parse(row.StateJson);
        return doc.RootElement.TryGetProperty("grow_type",out var value)?value.GetByte():(byte)0;
    }
    public static byte ReadCreationBranch(ReadOnlySpan<byte> options)
    {
        if(options.IsEmpty)return 0;
        if(options.Length!=12||!options[..8].SequenceEqual(new byte[]{0,0,0,0,0,0,255,0})||options[8]>5||options[9..].IndexOfAnyExcept((byte)0)>=0)
            throw new InvalidDataException("Unsupported character creation branch options");
        return options[8];
    }
    public CharRow SetGrowType(CharRow expected,byte grow)
    {
        if((grow&15)>5||(grow>>4)>3)throw new InvalidDataException("Invalid branch or awakening");
        var state=JsonNode.Parse(expected.StateJson)!.AsObject();state["grow_type"]=grow;
        var skills=GetSkills(expected);SkillBranches.Grant(skills,grow,expected.Level);
        return CommitCharacterState(expected,WithSkillsAndSpSpent(state.ToJsonString(),skills,GetSpSpent(expected)));
    }
}
public static class SkillBranches
{
    private static readonly Lazy<System.Collections.Generic.Dictionary<int,int[][]>> Grants=new(()=>{
        var asm=typeof(SkillBranches).Assembly;using var input=asm.GetManifestResourceStream(asm.GetManifestResourceNames().Single(n=>n.EndsWith("branch-grants.json")))!;
        return JsonSerializer.Deserialize<System.Collections.Generic.Dictionary<int,int[][]>>(input)!;
    });
    public static void Grant(System.Collections.Generic.Dictionary<int,(int Level,int Slot)> skills,byte grow,int level)
    {
        if(!Grants.Value.TryGetValue(grow&15,out var grants))return;
        var used=skills.Values.Select(s=>s.Slot).ToHashSet();
        foreach(var row in grants){if(row.Length!=3||row[2]>level||skills.TryGetValue(row[0],out var old)&&old.Level>=row[1])continue;
            var def=Get(row[0],grow);if(def==null)continue;int slot=skills.TryGetValue(row[0],out old)?old.Slot:SkillCatalog.AllocateSlot(used,def.Active);used.Add(slot);skills[row[0]]=(row[1],slot);}
    }
    public static int[][] Initial(byte grow,int level)
    {
        var skills=SkillCatalog.InitialSkills.ToDictionary(s=>s[0],s=>(Level:s[1],Slot:s[2]));Grant(skills,grow,level);
        return skills.Select(s=>new[]{s.Key,s.Value.Level,s.Value.Slot}).ToArray();
    }
    private sealed record Metadata(int[] Growth,int[] Max,int[] Cost,int[] Required,int[] Interval,int[] Prereq,bool Active,int[] Tp);
    private static readonly Lazy<System.Collections.Generic.Dictionary<int,Metadata>> Data=new(()=>{
        var asm=typeof(SkillBranches).Assembly;using var input=asm.GetManifestResourceStream(asm.GetManifestResourceNames().Single(n=>n.EndsWith("swordman-skills.json")))!;
        return JsonSerializer.Deserialize<System.Collections.Generic.Dictionary<int,Metadata>>(input)!;
    });
    public static SkillCatalog.Def Get(int id,byte grow)
    {
        if(!Data.Value.TryGetValue(id,out var data))return null;
        int branch=grow&15;if(branch>5)return null;
        SkillCatalog.Swordman.TryGetValue(id,out var old);
        int cap=data.Growth.Length>branch?data.Growth[branch]:data.Max.FirstOrDefault();
        int required=data.Required.FirstOrDefault(1);
        // Preserve stage restrictions; levelling alone never unlocks awakening skills.
        int stage=grow>>4;if(required>=50&&stage<(required>=95?3:required>=75?2:1)&&data.Growth.Any(v=>v==0))cap=0;
        return new(data.Cost.Length>0?data.Cost:new[]{0},required,data.Interval.FirstOrDefault(),cap,data.Prereq,data.Tp.Length>0,data.Active);
    }
}
