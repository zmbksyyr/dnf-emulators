using System;using System.IO;using System.Linq;using System.Collections.Generic;using System.Text.Json;using System.Text.Json.Nodes;using System.IO.Compression;using System.Threading.Tasks;using Npgsql;
namespace FreshRoot;
public static partial class AccountCargoPolicy {
 public static bool Allows(long item,bool unsealed){var attach=Attach.Value.GetValueOrDefault(item);return attach is "[trade]" or "[free]" or "[account]" or "[trade limit]" or "[trade limit] 1" || !unsealed&&attach is "[sealing]" or "[sealing trade]";}
}
public sealed partial class CharStore {
 private static readonly string[] CargoAttributes={"unsealed","durability","equipment_craft","sort_lock","change_ability"};
 public JsonObject AccountCargoSnapshot(string account){
  if(!PostgresUp){lock(_gate){var root=JsonNode.Parse(_file.AccountCargoItems.GetValueOrDefault(account,"{}"))!.AsObject();root["Capacity"]=_file.AccountCargoCapacity.GetValueOrDefault(account);root["Items"]??=new JsonArray();root["Gold"]??=0;return root;}}
  using var c=new NpgsqlConnection(_cfg.ConnectionString);c.Open();using var q=new NpgsqlCommand("SELECT body FROM settings WHERE account_id=@a AND kind=10002",c);q.Parameters.AddWithValue("a",account);return q.ExecuteScalar() is byte[] bytes?JsonNode.Parse(bytes)!.AsObject():new JsonObject{["Capacity"]=0,["Gold"]=0,["Items"]=new JsonArray()};
 }
 private static void ReplaceCargoAttributes(JsonObject target,JsonObject source){foreach(string key in CargoAttributes){var attrs=target[key] as JsonObject??new JsonObject();foreach(string old in attrs.Select(x=>x.Key).Where(k=>int.TryParse(k,out int n)&&n>=131072&&n<196608).ToArray())attrs.Remove(old);if(source[key] is JsonObject saved)foreach(var pair in saved)if(int.TryParse(pair.Key,out int n)&&n>=131072&&n<196608)attrs[pair.Key]=pair.Value?.DeepClone();target[key]=attrs;}}
 public static CharRow AccountCargoVirtual(CharRow row,JsonObject snapshot){var state=JsonNode.Parse(row.StateJson)!.AsObject();state["personal_cargo_items"]=snapshot["Items"]?.DeepClone()??new JsonArray();ReplaceCargoAttributes(state,snapshot["Attributes"] as JsonObject??new JsonObject());return row with{StateJson=state.ToJsonString()};}
 public (CharRow Row,int Slot) MoveAccountCargo(CharRow expected,bool deposit,int source,int target,uint count,long item,bool transport=false){
  if(expected==null)return(null,0);var snapshot=AccountCargoSnapshot(expected.AccountId);int capacity=snapshot["Capacity"]?.GetValue<int>()??0;if(capacity<=0)return(null,0);
  // V34 cargo transport stone 4059 lists exactly the thirteen permanent charms below.
  if(transport && (!deposit || count!=1 || source is <9 or >64 || item is <400360013 or >400360025))return(null,0);
  if(!transport&&deposit&&(!AccountCargoPolicy.Allows(item,GetUnsealed(expected).ContainsKey(source))||source<=1))return(null,0);
  var virtualRow=AccountCargoVirtual(expected,snapshot);
  if(transport){
   var inventory=GetInventory(virtualRow);
   if(!BladeSongConsume(inventory,490710936,1,new()))return(null,0);
   virtualRow=virtualRow with{StateJson=WithInventory(virtualRow.StateJson,inventory)};
  }
  return FinishCargoMove(expected,snapshot,virtualRow,deposit,source,target,count,item,capacity);
 }
 private (CharRow Row,int Slot) FinishCargoMove(CharRow expected,JsonObject snapshot,CharRow virtualRow,bool deposit,int source,int target,uint count,long item,int capacity){
  var plan=PlanPersonalCargo(virtualRow,deposit,source,target,count,item,capacity);if(plan.State==null)return(null,0);
  var state=JsonNode.Parse(plan.State)!.AsObject();var next=(JsonObject)snapshot.DeepClone();next["Items"]=state["personal_cargo_items"]!.DeepClone();var attributes=new JsonObject();
  foreach(string key in CargoAttributes){var selected=new JsonObject();if(state[key] is JsonObject all)foreach(var pair in all)if(int.TryParse(pair.Key,out int n)&&n>=131072&&n<196608)selected[pair.Key]=pair.Value?.DeepClone();attributes[key]=selected;}next["Attributes"]=attributes;
  var original=JsonNode.Parse(expected.StateJson)!.AsObject();if(original["personal_cargo_items"]==null)state.Remove("personal_cargo_items");else state["personal_cargo_items"]=original["personal_cargo_items"]!.DeepClone();ReplaceCargoAttributes(state,original);
  return(CommitAccountCargoItems(expected,state.ToJsonString(),snapshot,next),plan.Slot);
 }
 public static long AccountCargoGoldLimit(int capacity)=>capacity switch{
  <=0=>0,<=1=>10_000_000,<=8=>100_000_000,<=16=>150_000_000,<=24=>200_000_000,
  <=32=>250_000_000,<=40=>300_000_000,<=48=>350_000_000,_=>400_000_000};
 public (CharRow Row,long CargoGold) MoveAccountCargoGold(CharRow expected,bool deposit,uint amount){
  if(expected==null||amount==0||amount>int.MaxValue)return(null,0);
  try{using var c=new NpgsqlConnection(_cfg.ConnectionString);c.Open();using var tx=c.BeginTransaction();
   using(var guard=new NpgsqlCommand("SELECT id FROM accounts WHERE id=@a FOR UPDATE",c,tx)){guard.Parameters.AddWithValue("a",expected.AccountId);if(guard.ExecuteScalar()==null){tx.Rollback();return(null,0);}}
   using var read=new NpgsqlCommand("SELECT body FROM settings WHERE account_id=@a AND kind=10002 FOR UPDATE",c,tx);
   read.Parameters.AddWithValue("a",expected.AccountId);
   if(read.ExecuteScalar() is not byte[] bytes){tx.Rollback();return(null,0);}
   var snapshot=JsonNode.Parse(bytes)!.AsObject();
   int capacity=snapshot["Capacity"]?.GetValue<int>()??0;
   long cargoGold=snapshot["Gold"]?.Deserialize<long>()??0;
   long limit=AccountCargoGoldLimit(capacity);
   int playerGold=GetGold(expected);
   if(capacity<=0||limit<=0){tx.Rollback();return(null,0);}
   long nextCargo,nextPlayer;
   if(deposit){
    if(playerGold<amount||cargoGold+amount>limit){tx.Rollback();return(null,0);}
    nextCargo=cargoGold+amount;nextPlayer=playerGold-amount;
   }else{
    if(cargoGold<amount||playerGold+(long)amount>int.MaxValue){tx.Rollback();return(null,0);}
    nextCargo=cargoGold-amount;nextPlayer=playerGold+amount;
   }
   var nextRow=expected with{StateJson=WithGold(expected.StateJson,(int)nextPlayer)};
   using(var update=new NpgsqlCommand("UPDATE characters SET state_json=@n,revision=revision+1 WHERE id=@id AND account_id=@a AND state_json=@old",c,tx)){update.Parameters.AddWithValue("n",nextRow.StateJson);update.Parameters.AddWithValue("id",expected.Id);update.Parameters.AddWithValue("a",expected.AccountId);update.Parameters.AddWithValue("old",expected.StateJson);if(update.ExecuteNonQuery()!=1){tx.Rollback();return(null,0);}}
   snapshot["Gold"]=nextCargo;
   using(var save=new NpgsqlCommand("UPDATE settings SET body=@b WHERE account_id=@a AND kind=10002",c,tx)){save.Parameters.AddWithValue("b",System.Text.Encoding.UTF8.GetBytes(snapshot.ToJsonString()));save.Parameters.AddWithValue("a",expected.AccountId);if(save.ExecuteNonQuery()!=1){tx.Rollback();return(null,0);}}
   tx.Commit();return(nextRow,nextCargo);
  }catch(Exception e){_log.Write("DIAG account-cargo gold rejected "+e.Message);return(null,0);}
 }
 private bool CommitAccountCargoSnapshot(CharRow expected,JsonObject before,JsonObject after){
  try{using var c=new NpgsqlConnection(_cfg.ConnectionString);c.Open();using var tx=c.BeginTransaction();
   using(var guard=new NpgsqlCommand("SELECT id FROM accounts WHERE id=@a FOR UPDATE",c,tx)){guard.Parameters.AddWithValue("a",expected.AccountId);if(guard.ExecuteScalar()==null){tx.Rollback();return false;}}
   using(var read=new NpgsqlCommand("SELECT body FROM settings WHERE account_id=@a AND kind=10002 FOR UPDATE",c,tx)){read.Parameters.AddWithValue("a",expected.AccountId);if(read.ExecuteScalar() is not byte[] bytes||!JsonNode.DeepEquals(JsonNode.Parse(bytes),before)){tx.Rollback();return false;}}
   using(var save=new NpgsqlCommand("UPDATE settings SET body=@b WHERE account_id=@a AND kind=10002",c,tx)){save.Parameters.AddWithValue("b",System.Text.Encoding.UTF8.GetBytes(after.ToJsonString()));save.Parameters.AddWithValue("a",expected.AccountId);if(save.ExecuteNonQuery()!=1){tx.Rollback();return false;}}
   tx.Commit();return true;
  }catch(Exception e){_log.Write("DIAG account-cargo snapshot rejected "+e.Message);return false;}
 }
 private static string CargoAttrKey(int slot)=>(131072+slot).ToString();
 private static void RemapCargoAttributes(JsonObject attributes,int from,int to){
  foreach(string key in CargoAttributes){
   if(attributes[key] is not JsonObject map)continue;
   string fk=CargoAttrKey(from),tk=CargoAttrKey(to);
   if(map[fk] is JsonNode value){var copy=value.DeepClone();map.Remove(fk);map[tk]=copy;}
  }
 }
 private static void SwapCargoAttributes(JsonObject attributes,int a,int b){
  foreach(string key in CargoAttributes){
   if(attributes[key] is not JsonObject map)continue;
   string ka=CargoAttrKey(a),kb=CargoAttrKey(b);
   var va=map[ka]?.DeepClone();var vb=map[kb]?.DeepClone();
   map.Remove(ka);map.Remove(kb);
   if(vb!=null)map[ka]=vb;if(va!=null)map[kb]=va;
  }
 }
 public (CharRow Row,int Slot) MoveAccountCargoSlot(CharRow expected,int sourceSlot,int targetSlot,uint count,long sourceItem){
  if(expected==null||sourceSlot<0||targetSlot<0||sourceSlot==targetSlot)return(null,0);
  var snapshot=AccountCargoSnapshot(expected.AccountId);
  int capacity=snapshot["Capacity"]?.GetValue<int>()??0;
  if(capacity<=0||sourceSlot>=capacity||targetSlot>=capacity)return(null,0);
  var list=(snapshot["Items"] as JsonArray)?.OfType<JsonArray>().Select(n=>(Slot:n[0]!.GetValue<int>(),Item:n[1]!.GetValue<long>(),Count:n[2]!.GetValue<long>())).ToList()??new();
  if(list.Select(x=>x.Slot).Distinct().Count()!=list.Count)return(null,0);
  var src=list.FirstOrDefault(x=>x.Slot==sourceSlot);
  if(src.Item<=0)return(null,0);
  if(sourceItem!=0&&sourceItem!=src.Item)return(null,0);
  var dst=list.FirstOrDefault(x=>x.Slot==targetSlot);
  var next=(JsonObject)snapshot.DeepClone();
  var attrs=next["Attributes"] as JsonObject??new JsonObject();
  if(count!=0&&count<src.Count){
   if(dst.Item>0&&(dst.Item!=src.Item||dst.Count+count>int.MaxValue))return(null,0);
   list.RemoveAll(x=>x.Slot==sourceSlot||(dst.Item>0&&x.Slot==targetSlot));
   list.Add((sourceSlot,src.Item,src.Count-count));
   list.Add((targetSlot,src.Item,(dst.Item>0?dst.Count:0)+count));
  }else{
   if(dst.Item>0)SwapCargoAttributes(attrs,sourceSlot,targetSlot);
   else RemapCargoAttributes(attrs,sourceSlot,targetSlot);
   list.RemoveAll(x=>x.Slot==sourceSlot||x.Slot==targetSlot);
   list.Add((targetSlot,src.Item,src.Count));
   if(dst.Item>0)list.Add((sourceSlot,dst.Item,dst.Count));
  }
  next["Items"]=new JsonArray(list.OrderBy(x=>x.Slot).Select(x=>(JsonNode)new JsonArray(x.Slot,x.Item,x.Count)).ToArray());
  next["Attributes"]=attrs;
  if(!CommitAccountCargoSnapshot(expected,snapshot,next))return(null,0);
  return(expected,targetSlot);
 }
 public CharRow SortAccountCargo(CharRow expected,uint order){
  if(expected==null||order!=0)return null;
  var snapshot=AccountCargoSnapshot(expected.AccountId);
  int capacity=snapshot["Capacity"]?.GetValue<int>()??0;
  if(capacity<=0)return null;
  var list=(snapshot["Items"] as JsonArray)?.OfType<JsonArray>().Select(n=>(Slot:n[0]!.GetValue<int>(),Item:n[1]!.GetValue<long>(),Count:n[2]!.GetValue<long>())).ToList()??new();
  if(list.Count>capacity||list.Any(x=>x.Slot<0||x.Slot>=capacity)||list.Select(x=>x.Slot).Distinct().Count()!=list.Count)return null;
  var attrs=snapshot["Attributes"] as JsonObject??new JsonObject();
  var locked=new HashSet<int>();
  if(attrs["sort_lock"] is JsonObject lockMap){
   var present=list.Select(x=>x.Slot).ToHashSet();
   foreach(var pair in lockMap){
    if(int.TryParse(pair.Key,out int k)&&k>=131072&&k<196608){
     bool on=pair.Value is JsonValue jv&&((jv.TryGetValue<int>(out int n)&&n!=0)||(jv.TryGetValue<bool>(out bool b)&&b));
     if(on&&present.Contains(k-131072))locked.Add(k-131072);
    }
   }
  }
  var occupied=list.Where(x=>locked.Contains(x.Slot)).Select(x=>x.Slot).ToHashSet();
  var mapping=new Dictionary<int,int>();int slot=0;
  foreach(var item in list.Where(x=>!locked.Contains(x.Slot)).OrderBy(x=>x.Item).ThenBy(x=>x.Slot)){
   while(occupied.Contains(slot))slot++;
   if(item.Slot!=slot)mapping[item.Slot]=slot;
   slot++;
  }
  if(mapping.Count==0)return expected;
  var ordered=list.Select(x=>mapping.TryGetValue(x.Slot,out int to)?(Slot:to,x.Item,x.Count):x).OrderBy(x=>x.Slot).ToArray();
  var next=(JsonObject)snapshot.DeepClone();
  next["Items"]=new JsonArray(ordered.Select(x=>(JsonNode)new JsonArray(x.Slot,x.Item,x.Count)).ToArray());
  var nextAttrs=new JsonObject();
  foreach(string key in CargoAttributes){
   var map=new JsonObject();
   if(attrs[key] is JsonObject old)foreach(var pair in old){
    if(int.TryParse(pair.Key,out int k)&&k>=131072&&k<196608){
     int from=k-131072;int to=mapping.GetValueOrDefault(from,from);
     map[CargoAttrKey(to)]=pair.Value?.DeepClone();
    }else map[pair.Key]=pair.Value?.DeepClone();
   }
   nextAttrs[key]=map;
  }
  next["Attributes"]=nextAttrs;
  if(!CommitAccountCargoSnapshot(expected,snapshot,next))return null;
  return expected;
 }
 private CharRow CommitAccountCargoItems(CharRow expected,string state,JsonObject before,JsonObject after){
  state=EnsureMythOptions(state);
  var filled=FillMissingMyths(after.ToJsonString(),true,out var added);
  if(added>0)after=JsonNode.Parse(filled)!.AsObject();
  if(!PostgresUp){lock(_gate){if(!JsonNode.DeepEquals(AccountCargoSnapshot(expected.AccountId),before))return null;bool existed=_file.AccountCargoItems.TryGetValue(expected.AccountId,out string old);_file.AccountCargoItems[expected.AccountId]=after.ToJsonString();var saved=CommitCharacterState(expected,state);if(saved==null){if(existed)_file.AccountCargoItems[expected.AccountId]=old;else _file.AccountCargoItems.Remove(expected.AccountId);}return saved;}}
  try{using var c=new NpgsqlConnection(_cfg.ConnectionString);c.Open();using var tx=c.BeginTransaction();
   using(var guard=new NpgsqlCommand("SELECT id FROM accounts WHERE id=@a FOR UPDATE",c,tx)){guard.Parameters.AddWithValue("a",expected.AccountId);if(guard.ExecuteScalar()==null)return null;}
   using(var read=new NpgsqlCommand("SELECT body FROM settings WHERE account_id=@a AND kind=10002 FOR UPDATE",c,tx)){read.Parameters.AddWithValue("a",expected.AccountId);if(read.ExecuteScalar() is not byte[] bytes||!JsonNode.DeepEquals(JsonNode.Parse(bytes),before))return null;}
   using(var update=new NpgsqlCommand("UPDATE characters SET state_json=@n,revision=revision+1 WHERE id=@id AND account_id=@a AND state_json=@old",c,tx)){update.Parameters.AddWithValue("n",state);update.Parameters.AddWithValue("id",expected.Id);update.Parameters.AddWithValue("a",expected.AccountId);update.Parameters.AddWithValue("old",expected.StateJson);if(update.ExecuteNonQuery()!=1)return null;}
   using(var save=new NpgsqlCommand("UPDATE settings SET body=@b WHERE account_id=@a AND kind=10002",c,tx)){save.Parameters.AddWithValue("b",System.Text.Encoding.UTF8.GetBytes(after.ToJsonString()));save.Parameters.AddWithValue("a",expected.AccountId);if(save.ExecuteNonQuery()!=1)return null;}tx.Commit();return expected with{StateJson=state};
  }catch(Exception e){_log.Write("DIAG account-cargo transfer rejected "+e.Message);return null;}
 }
}
public static partial class Packets {
 public static byte[] AccountCargoItems13(CharRow owner,JsonObject snapshot){var row=CharStore.AccountCargoVirtual(owner,snapshot);var data=new List<byte>{12};Wire.PutU16(data,(ushort)(snapshot["Capacity"]?.GetValue<int>()??0));Wire.PutU32(data,(uint)(snapshot["Gold"]?.Deserialize<long>()??0));var items=CharStore.GetPersonalCargo(row);Wire.PutU16(data,(ushort)items.Count);
  var seals=CharStore.GetUnsealed(row).Where(p=>p.Key>=131072&&p.Key<196608).ToDictionary(p=>p.Key-131072,p=>p.Value);var dur=CharStore.GetDurability(row).Where(p=>p.Key>=131072&&p.Key<196608).ToDictionary(p=>p.Key-131072,p=>p.Value);var craft=CharStore.GetCraftState(row);var locks=CharStore.GetSortLocks(row);
  foreach(var item in items.OrderBy(i=>i.Slot)){var core=UpdateItem14(item.Slot,item.ItemId,item.Count,seals,dur).AsSpan(3).ToArray();if(craft.TryGetValue(131072+item.Slot,out var value)&&value.Item==item.ItemId){if(value.Myth is {Length:10})Convert.FromHexString(value.Myth).CopyTo(core,114);core[10]=(byte)value.Upgrade;core[19]=(byte)(value.Type>=128?128:value.Type);BitConverter.GetBytes((ushort)(value.Type>=128?0:value.Value)).CopyTo(core,20);}if(locks.Contains(131072+item.Slot))core[96]=1;data.AddRange(core);}return data.ToArray();
 }
}
public sealed partial class GameServer {
 private async Task HandleAccountCargoMoveAsync(Stream stream,GameSession s,byte source,ushort sourceSlot,byte destination,ushort target,uint count,uint item){
  bool within=source==12&&destination==12;
  var moved=CurrentPlayer(s)&&s.Phase=="Town"&&(source==0&&destination==12||source==12&&destination==0||within)
   ?(within?_store.MoveAccountCargoSlot(s.Selected,sourceSlot,target,count,item):_store.MoveAccountCargo(s.Selected,source==0,sourceSlot,target,count,item))
   :(Row:(CharRow)null,Slot:0);
  if(moved.Row==null){await SendAsync(stream,s,1,19,Packets.MoveItemspaceFail(2,source,destination,item),"account-cargo-move-rejected19");return;}
  ApplyTicketRow(s,moved.Row);await SendAsync(stream,s,1,19,Packets.MoveItemspaceAck(source,sourceSlot,count,destination,(ushort)moved.Slot),within?"account-cargo-inner19":"account-cargo-moved19");await SendItemMain13Async(stream,s);
  foreach(var viewer in _online.Values.Where(v=>CurrentPlayer(v)&&v.Account==s.Account&&v.Phase=="Town").ToArray())await SendToSessionAsync(viewer,0,13,AccountCargo13(viewer),"account-cargo-shared13");
 }
 private async Task HandleAccountCargoGoldAsync(Stream stream,GameSession s,ushort opcode,byte[] body){
  bool deposit=opcode==307;
  if(!CurrentPlayer(s)||s.Phase!="Town"||body.Length!=4){await SendAsync(stream,s,1,opcode,Packets.Fail(10),deposit?"account-cargo-deposit307-bad":"account-cargo-withdraw308-bad");return;}
  uint amount=BitConverter.ToUInt32(body,0);
  var result=_store.MoveAccountCargoGold(s.Selected,deposit,amount);
  if(result.Row==null){await SendAsync(stream,s,1,opcode,Packets.Fail(20),deposit?"account-cargo-deposit307-rejected":"account-cargo-withdraw308-rejected");return;}
  ApplyTicketRow(s,result.Row);
  await SendAsync(stream,s,1,opcode,Packets.AckU32(amount),deposit?"account-cargo-deposit307":"account-cargo-withdraw308");
  await SendItemMain13Async(stream,s);
  foreach(var viewer in _online.Values.Where(v=>CurrentPlayer(v)&&v.Account==s.Account&&v.Phase=="Town").ToArray())await SendToSessionAsync(viewer,0,13,AccountCargo13(viewer),"account-cargo-gold13");
  _log.Write($"DIAG account-cargo-gold id={s.Selected.Id} deposit={deposit} amount={amount} playerGold={CharStore.GetGold(s.Selected)} cargoGold={result.CargoGold}");
 }
}
