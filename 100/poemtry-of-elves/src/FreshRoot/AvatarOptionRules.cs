using System;using System.Linq;using System.Collections.Generic;using System.Text.Json;
namespace FreshRoot;
public static class AvatarOptionRules {
 public sealed record Rule(string[] Jobs,int[] Options);
 private static readonly Lazy<Dictionary<long,Rule>> Rules=new(()=>{using var f=typeof(AvatarOptionRules).Assembly.GetManifestResourceStream("FreshRoot.avatar-option-rules.json")!;var rules=JsonSerializer.Deserialize<Dictionary<long,Rule>>(f)!;
  foreach(var (id,p) in UniqueAvatars.Parts) rules[id]=new Rule(p.Jobs,p.Options);
  return rules;});
 private static readonly string[] Jobs={"swordman","fighter","gunner","mage","priest","at gunner","thief","at fighter","at mage","demonic swordman","creator mage","at swordman","knight","demonic lancer","at priest","gun blader"};
 public static int Default(long item)=>Rules.Value.TryGetValue(item,out var r)&&r.Options.Length>0?r.Options.Min():0;
 public static int Repair(long item,int option)=>option==0&&Rules.Value.TryGetValue(item,out var r)&&r.Options.Length>0&&!r.Options.Contains(0)?r.Options.Min():option;
 public static bool CanWear(CharRow row,long item,int option){if(!Rules.Value.TryGetValue(item,out var r))return true;return (r.Jobs.Length==0||r.Jobs.Contains("all")||row.Job>=0&&row.Job<Jobs.Length&&r.Jobs.Contains(Jobs[row.Job]))&&(r.Options.Length==0||r.Options.Contains(option));}
}
public sealed partial class CharStore {
 public CharRow NormalizeAvatarOptions(CharRow expected){
  if(expected==null)return null;bool changed=false;var bag=GetAvatarInventory(expected);var worn=GetWornAvatars(expected);
  for(int i=0;i<bag.Count;i++){var a=bag[i];int option=AvatarOptionRules.Repair(a.ItemId,a.Ability);if(option!=a.Ability){changed=true;bag[i]=(a.Slot,a.ItemId,a.Period,a.PurchasedAt,a.Count,option);}}
  for(int i=0;i<worn.Count;i++){var a=worn[i];int option=AvatarOptionRules.Repair(a.ItemId,a.Ability);if(option!=a.Ability){changed=true;worn[i]=(a.Slot,a.ItemId,a.Period,a.PurchasedAt,option);}}
  return changed?CommitCharacterState(expected,WithWornAvatars(WithAvatarInventory(expected.StateJson,bag),worn)):expected;
 }
}
