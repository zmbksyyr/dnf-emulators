using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json;
namespace FreshRoot;
public static class AwakeningProfiles {
 public sealed record Profile(int Job,int Branch,int Stage,int[][] Skills,int[] Selectable,uint[] Quests,int MinLevel);
 private static readonly Lazy<Profile[]> Data=new(()=>{var asm=typeof(AwakeningProfiles).Assembly;using var file=asm.GetManifestResourceStream(asm.GetManifestResourceNames().Single(n=>n.EndsWith("awakening-profiles.json")));return JsonSerializer.Deserialize<Profile[]>(file);});
 private static readonly Lazy<Dictionary<int,Dictionary<int,int[]>>> Caps=new(()=>{var asm=typeof(AwakeningProfiles).Assembly;using var file=asm.GetManifestResourceStream(asm.GetManifestResourceNames().Single(n=>n.EndsWith("awakening-skill-caps.json")));return JsonSerializer.Deserialize<Dictionary<int,Dictionary<int,int[]>>>(file);});
 public static int? Maximum(int job,int branch,int stage,int skill)=>stage is >=1 and <=3&&branch is >=0 and <=5&&Caps.Value.TryGetValue(job,out var bySkill)&&bySkill.TryGetValue(skill,out var values)?values[(stage-1)*6+branch]:null;
 public static Profile Get(int job,int branch,int stage)=>Data.Value.SingleOrDefault(p=>p.Job==job&&p.Branch==branch&&p.Stage==stage);
 public static IEnumerable<int[]> SkillFloors(int job,byte grow)=>Data.Value.Where(p=>p.Job==job&&p.Branch==(grow&15)&&p.Stage<=(grow>>4)).SelectMany(p=>p.Skills);
 public static int RequiredStage(int job,int branch,int skill) {
  var profiles=Data.Value.Where(p=>p.Job==job&&p.Branch==branch);
  int stage=profiles.Where(p=>p.Skills.Any(s=>s[0]==skill)).Select(p=>p.Stage).DefaultIfEmpty(0).Min();
  foreach(var p in profiles)for(int i=0;i<p.Selectable.Length&&i<2;i++)if(p.Selectable[i]==skill&&skill>0)stage=stage==0?i+1:Math.Min(stage,i+1);
  return stage;
 }
 public static uint[] CompletedAwakeningChains(CharRow row)=>Enumerable.Range(1,Math.Min(2,CharStore.GetGrowType(row)>>4)).SelectMany(st=>Get(row.Job,CharStore.GetGrowType(row)&15,st)?.Quests??Array.Empty<uint>()).Distinct().ToArray();
 public static readonly uint[][] SlotChains={new uint[]{674,649},new uint[]{675,650},new uint[]{2635,2636}};
}
