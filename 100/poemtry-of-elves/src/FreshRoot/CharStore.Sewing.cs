using System;using System.Linq;using System.Collections.Generic;
namespace FreshRoot;
public sealed partial class CharStore {
 public CharRow BuySewingBasket(CharRow expected,uint[] commodities){
  if(expected==null||commodities.Length is <1 or >32||commodities.Any(c=>c is not (1999001u or 1999002u)))return null;
  int cost=commodities.Sum(c=>c==1999001?300:1500);int balance=GetCera(expected);if(balance<cost)return null;
  var inv=GetInventory(expected);
  foreach(var group in commodities.GroupBy(c=>c)){
   long item=group.Key==1999001?490710946L:490710947L;int count=group.Count();int at=inv.FindIndex(i=>i.ItemId==item);
   if(at>=0){var old=inv[at];inv[at]=(old.Slot,old.ItemId,checked(old.Count+count));}
   else {var range=CategoryRange(item);int slot=FirstFreeSlot(inv.Select(i=>i.Slot).ToHashSet(),range.Start,range.End);if(slot<0)return null;inv.Add((slot,item,count));}
  }
  var saved=CommitCharacterState(expected,WithInventory(expected.StateJson,inv));
  if(saved!=null)SetAccountCera(saved.AccountId,balance-cost);
  return saved;
 }
 private sealed record SewingGroup(int Kind,int Weight,int[][] Rows);
 private static readonly Lazy<SewingGroup[]> SewingPool=new(()=>{using var f=typeof(CharStore).Assembly.GetManifestResourceStream("FreshRoot.sewing-pool.json.gz")!;using var z=new System.IO.Compression.GZipStream(f,System.IO.Compression.CompressionMode.Decompress);return System.Text.Json.JsonSerializer.Deserialize<SewingGroup[]>(z)!;});
 public (CharRow Row,int Slot,long Item,int Kind,int Tier) OpenSewing(CharRow expected,int sourceSlot,int keySlot=-1){
  if(expected==null)return(null,0,0,0,0);var inv=GetInventory(expected);var source=inv.FirstOrDefault(i=>i.Slot==sourceSlot&&i.ItemId==490710946&&i.Count>0);if(source.ItemId==0||inv.Where(i=>i.ItemId==490710947).Sum(i=>i.Count)<2)return(null,0,0,0,0);
  if(keySlot>=0&&!inv.Any(i=>i.Slot==keySlot&&i.ItemId==490710947&&i.Count>0))return(null,0,0,0,0);
  void Consume(int slot,long count){int at=inv.FindIndex(i=>i.Slot==slot);var old=inv[at];inv.RemoveAt(at);if(old.Count>count)inv.Add((old.Slot,old.ItemId,old.Count-count));}
  Consume(sourceSlot,1);long need=2;foreach(var i in inv.Where(i=>i.ItemId==490710947).OrderByDescending(i=>i.Slot==keySlot).ToArray()){long n=Math.Min(need,i.Count);Consume(i.Slot,n);need-=n;if(need==0)break;}
  int tier=0,ticket=System.Security.Cryptography.RandomNumberGenerator.GetInt32(100000);for(;tier<SewingPool.Value.Length-1;tier++){ticket-=SewingPool.Value[tier].Weight;if(ticket<0)break;}
  var g=SewingPool.Value[tier];ticket=System.Security.Cryptography.RandomNumberGenerator.GetInt32(g.Rows.Sum(r=>r[1]));var reward=g.Rows[^1];foreach(var r in g.Rows){ticket-=r[1];if(ticket<0){reward=r;break;}}
  int slot;string state;
  if(g.Kind==1){var av=GetAvatarInventory(expected);slot=Enumerable.Range(0,300).FirstOrDefault(i=>av.All(a=>a.Slot!=i),-1);if(slot<0)return(null,0,0,0,0);av.Add((slot,reward[0],3,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),reward[2],AvatarOptionRules.Default(reward[0])));state=WithAvatarInventory(WithInventory(expected.StateJson,inv),av);}
  else {var range=CategoryRange(reward[0]);slot=FirstFreeSlot(inv.Select(i=>i.Slot).ToHashSet(),range.Start,range.End);if(slot<0)return(null,0,0,0,0);inv.Add((slot,reward[0],reward[2]));state=WithInventory(expected.StateJson,inv);}
  var row=CommitCharacterState(expected,state);return(row,slot,reward[0],g.Kind,tier);
 }

}
