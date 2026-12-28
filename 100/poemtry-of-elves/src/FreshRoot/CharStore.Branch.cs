using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace FreshRoot;
public sealed partial class CharStore
{
    internal CharRow NormalizeBladeStarter(CharRow row)
    {
        if(row.Job!=11 || (GetGrowType(row)&15)!=5)return row;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        bool changed=false;
        foreach(string key in new[]{"skills",SkillTreeInactiveKey})
        {
            if(root[key] is not JsonArray skills)continue;
            foreach(var skill in skills.OfType<JsonArray>().Where(a=>a.Count==3 && a[0]?.GetValue<int>()==1).ToArray())
                changed|=skills.Remove(skill);
        }
        if(root["skill_commands"] is JsonObject commands)changed|=commands.Remove("1");
        return changed ? CommitCharacterState(row,root.ToJsonString()) ?? row : row;
    }

    public static byte GetGrowType(CharRow row)
    {
        using var doc=JsonDocument.Parse(row.StateJson);
        return doc.RootElement.TryGetProperty("grow_type",out var value)?value.GetByte():(byte)0;
    }
    public static byte ReadCreationBranch(ReadOnlySpan<byte> options)
    {
        if(options.IsEmpty)return 0;
        // V34 sends U16 reserved + FF 00 + U32 branch (8 bytes).
        // Also accept the extended form with an additional U32 reserved prefix.
        int prefixLength = options.Length switch { 8 => 4, 12 => 8, _ => 0 };
        if(prefixLength == 0
            || options[..(prefixLength-2)].IndexOfAnyExcept((byte)0)>=0
            || options[prefixLength-2]!=255 || options[prefixLength-1]!=0
            || options[prefixLength]>5
            || options[(prefixLength+1)..].IndexOfAnyExcept((byte)0)>=0)
            throw new InvalidDataException("Unsupported character creation branch options");
        return options[prefixLength];
    }
    public CharRow SetGrowType(CharRow expected,byte grow)
    {
        if((grow&15)>5||(grow>>4)>3)throw new InvalidDataException("Invalid branch or awakening");
        var state=JsonNode.Parse(expected.StateJson)!.AsObject();state["grow_type"]=grow;
        var skills=GetSkills(expected);SkillBranches.Grant(skills,grow,expected.Level,expected.Job);
        return CommitCharacterState(expected,WithSkillsAndSpSpent(state.ToJsonString(),skills,GetSpSpent(expected)));
    }

}
public static partial class SkillBranches
{
    private static readonly Lazy<System.Collections.Generic.Dictionary<int,int[][]>> Grants=new(()=>{
        var asm=typeof(SkillBranches).Assembly;using var input=PvfAssetCache.Open("FreshRoot.branch-grants.json");
        return JsonSerializer.Deserialize<System.Collections.Generic.Dictionary<int,int[][]>>(input)!;
    });
    private static readonly Lazy<System.Collections.Generic.Dictionary<int,System.Collections.Generic.Dictionary<int,int[][]>>> InitialGrants=new(()=>{
        var asm=typeof(SkillBranches).Assembly;using var input=PvfAssetCache.Open("FreshRoot.initial-job-skills.json");
        return JsonSerializer.Deserialize<System.Collections.Generic.Dictionary<int,System.Collections.Generic.Dictionary<int,int[][]>>>(input)!;
    });
    private static System.Collections.Generic.IEnumerable<int[]> BasicGrants(int job,int branch) {
        if(!InitialGrants.Value.TryGetValue(job,out var groups))yield break;
        foreach(int key in new[]{0,branch}.Distinct())if(groups.TryGetValue(key,out var rows))foreach(var row in rows){
            // Job 11 branch 5 explicitly overrides the common rank of skill 1 to zero.
            if(job==11 && branch==5 && row[0]==1)continue;
            yield return row;
        }
    }
    public static void Grant(System.Collections.Generic.Dictionary<int,(int Level,int Slot)> skills,byte grow,int level,int job=0,bool duel=false)
    {
        var basic=BasicGrants(job,grow&15);
        var used=skills.Values.Select(s=>s.Slot).ToHashSet();
        var awakening = duel ? DuelSkillRules.AwakeningGrants(job, grow) : AwakeningProfiles.SkillFloors(job, grow);
        foreach(var row in basic.Concat(awakening)) {
            if(row.Length!=3||row[2]>level||skills.TryGetValue(row[0],out var old)&&old.Level>=row[1])continue;
            var def=Get(job,row[0],grow);if(def==null)continue;
            int slot=skills.TryGetValue(row[0],out old)?old.Slot:SkillCatalog.AllocateSlot(used,def.Active);used.Add(slot);skills[row[0]]=(row[1],slot);
        }
    }
    public static int[][] Initial(byte grow,int level,int job=0,bool duel=false)
    {
        var skills=job==0?SkillCatalog.InitialSkills.ToDictionary(s=>s[0],s=>(Level:s[1],Slot:s[2])):new System.Collections.Generic.Dictionary<int,(int Level,int Slot)>();
        Grant(skills,grow,level,job,duel);return skills.Select(s=>new[]{s.Key,s.Value.Level,s.Value.Slot}).ToArray();
    }
    private sealed record Metadata(int[] Growth,int[] Max,int[] Cost,int[] Required,int[] Interval,int[] Prereq,bool Active,int[] Tp);
    private static Lazy<System.Collections.Generic.Dictionary<int,System.Collections.Generic.Dictionary<int,Metadata>>> Data=new Lazy<System.Collections.Generic.Dictionary<int,System.Collections.Generic.Dictionary<int,Metadata>>>(LoadSkills,true);
    public static void ResetForTests()=>Data=new Lazy<System.Collections.Generic.Dictionary<int,System.Collections.Generic.Dictionary<int,Metadata>>>(LoadSkills,true);
    private static System.Collections.Generic.Dictionary<int,System.Collections.Generic.Dictionary<int,Metadata>> LoadSkills(){
        var cached=PvfModuleCache.LoadOrBuild<System.Collections.Generic.Dictionary<int,System.Collections.Generic.Dictionary<int,Metadata>>>("all-job-skills",1,BuildSkillsFromPvf);
        if(cached!=null)return cached;
        // PVF 不可用且无库缓存时回退旧嵌入快照。
        var asm=typeof(SkillBranches).Assembly;using var input=PvfAssetCache.Open("FreshRoot.all-job-skills.json");
        return JsonSerializer.Deserialize<System.Collections.Generic.Dictionary<int,System.Collections.Generic.Dictionary<int,Metadata>>>(input)!;
    }
    public static SkillCatalog.Def Get(int id,byte grow) => Get(0,id,grow);
    public static SkillCatalog.Def Get(int job,int id,byte grow)
    {
        if(!Data.Value.TryGetValue(job,out var skills)||!skills.TryGetValue(id,out var data))return null;
        int branch=grow&15;if(branch>5)return null;
        // Some CN skills have conflicting or missing first sections. Normalize
        // only the known legacy forms, including an existing PVF cache.
        data=(job,id) switch
        {
            (4,49) when data.Cost is [10] => data with {Cost=[40]},
            (6,122) when data.Prereq is [] => data with {Prereq=[50,1,37,1]},
            (14,68) when data.Prereq is [12,1] => data with {Prereq=[]},
            (4,253 or 298 or 299) or (8,138 or 139) when !data.Active => data with {Active=true},
            _=>data
        };
        SkillCatalog.Swordman.TryGetValue(id,out var old);
        int cap=data.Growth.Length>0?(data.Growth.Length>branch?data.Growth[branch]:0):data.Max.FirstOrDefault();
        int required=data.Required.FirstOrDefault(1);
        // Awake maxima are separate from the six base-career maxima in the PVF.
        int stage=grow>>4;int? awakeMax=AwakeningProfiles.Maximum(job,branch,stage,id);
        if(awakeMax.HasValue)cap=awakeMax.Value;
        if(stage<AwakeningProfiles.RequiredStage(job,branch,id))cap=0;
        // Branch-specific TP upgrades can be learned before awakening. Keep explicit stage requirements.
        if(data.Tp.Length==0&&!awakeMax.HasValue&&required>=50&&stage<(required>=95?3:required>=75?2:1)&&data.Growth.Any(v=>v==0))cap=0;
        return new(data.Tp.Length>0?data.Tp:data.Cost.Length>0?data.Cost:new[]{0},required,data.Interval.FirstOrDefault(),cap,data.Prereq,data.Tp.Length>0,data.Active);
    }
}
