using System;using System.Linq;using System.IO;using System.Collections.Generic;using System.Text.Json;using System.Text.Json.Nodes;using System.Threading.Tasks;using Npgsql;
namespace FreshRoot;
public static class PremiumContracts {
 public static readonly Dictionary<long,(byte Type,long Seconds)> Rules=new(){
{30L,(22,86400L)},{2660704L,(22,86400L)},{741L,(22,172800L)},{31L,(22,259200L)},{32L,(22,432000L)},{33L,(22,604800L)},{2660050L,(22,864000L)},{34L,(22,1296000L)},{2660012L,(22,2592000L)},{10096109L,(22,3600L)},{2683454L,(22,518400L)},{2683455L,(22,1209600L)},{490700031L,(22,86400L)},{490700032L,(22,864000L)},{490700033L,(22,8640000L)},{490704739L,(22,1296000L)},{490706833L,(22,604800L)},{43L,(27,86400L)},{2660705L,(27,86400L)},{742L,(27,172800L)},{44L,(27,259200L)},{45L,(27,604800L)},{2660051L,(27,864000L)},{46L,(27,1296000L)},{2660013L,(27,2592000L)},{10096110L,(27,3600L)},{2683452L,(27,518400L)},{2683453L,(27,1209600L)},{490700028L,(27,86400L)},{490700029L,(27,864000L)},{490700030L,(27,8640000L)},{490704740L,(27,1296000L)},{490706834L,(27,604800L)},{2660703L,(84,86400L)},{2660409L,(84,259200L)},{2660410L,(84,604800L)},{2660411L,(84,1296000L)},{10096112L,(84,3600L)},{2683456L,(84,518400L)},{2683457L,(84,2592000L)},{490700021L,(84,86400L)},{490700022L,(84,864000L)},{490700023L,(84,8640000L)},{490706835L,(84,604800L)},{10000391L,(97,86400L)},{10000388L,(97,259200L)},{10000389L,(97,604800L)},{10000390L,(97,1296000L)},{10096113L,(97,3600L)},{2683458L,(97,518400L)},{2683459L,(97,2592000L)},{490700034L,(97,86400L)},{490700035L,(97,864000L)},{490700036L,(97,8640000L)},{490704741L,(97,1296000L)}};
 public const byte ConquerorType=22, SkillMasterType=27, GrowthType=84, CrystalType=97;
 // 魔王契约角色服务（etc/(r)cerashop.etc [selectable character premium]）：模板 -> (角色服务槽位, 时长)。
 public static readonly Dictionary<long,(byte Slot,long Seconds)> ServiceRules=new(){
  {2682205L,(6,604800L)}, // 自动修理
  {2682206L,(7,604800L)}, // 高效开罐
  {2681931L,(1,604800L)}, // 双倍袖珍罐服务
  {2681932L,(2,604800L)}, // 任务助手
  {2681933L,(3,604800L)}, // 7种Buff效果
  {2681929L,(4,604800L)}, // HP/MP自动恢复
  {2681930L,(5,604800L)}, // 免费解除虚弱状态
 };
 // 角色服务期限与契约保存在同一账号 settings(10003) 字典中，使用独立 key 空间，避免被当成 N66/N1755 契约类型下发。
 // 自动修理每日每角色 6 次、7种Buff 10 次（110 LocalCharacterServiceRules）。
 public const byte QuestHelperSlot=2, AutoRepairSlot=6, SevenBuffSlot=3, HpMpSlot=4;
 public const int AutoRepairDailyLimit=6, SevenBuffDailyLimit=10;
 public const byte ServiceKeyBase=200;
 public static byte ServiceKey(byte slot)=>(byte)(ServiceKeyBase+slot);
 public static bool IsPremiumType(byte key)=>key is 22 or 27 or 84 or 97;
 public static bool IsServiceKey(byte key)=>key>=ServiceKeyBase&&key<ServiceKeyBase+8;
 public static bool TryResolveContractItem(long itemId,out byte key,out long seconds){
  if(Rules.TryGetValue(itemId,out var rule)){key=rule.Type;seconds=rule.Seconds;return true;}
  if(ServiceRules.TryGetValue(itemId,out var service)){key=ServiceKey(service.Slot);seconds=service.Seconds;return true;}
  key=0;seconds=0;return false;
 }
 public static Dictionary<byte,long> Extend(Dictionary<byte,long> current,IEnumerable<GiftCatalog.Reward> rewards,long now){var next=new Dictionary<byte,long>(current);foreach(var r in rewards.Where(r=>r.Kind=="premium")){if(!TryResolveContractItem(r.Item,out var key,out var seconds))throw new InvalidOperationException("Unknown contract");next[key]=checked(Math.Max(now,next.GetValueOrDefault(key))+seconds*r.Count);}return next;}
}
public sealed partial class CharStore {
 // 角色服务每日使用次数（state_json.character_services = {day, used[8]}），按中国时间 06:00 日切。
 public static byte[] GetServiceUsage(CharRow? row, DateTimeOffset now){
  var used=new byte[8];if(row==null)return used;
  try{
   var node=JsonNode.Parse(row.StateJson)?["character_services"];
   if(node==null||node["day"]?.GetValue<string>()!=FatigueDay(now))return used;
   if(node["used"] is JsonArray arr)for(int i=0;i<8&&i<arr.Count;i++)used[i]=(byte)Math.Clamp(arr[i]?.GetValue<int>()??0,0,255);
  }catch{}
  return used;
 }
 public static string WithServiceUsage(string stateJson, byte slot, byte value, DateTimeOffset now){
  var root=JsonNode.Parse(stateJson)!.AsObject();string day=FatigueDay(now);var arr=new JsonArray();
  byte[] current=new byte[8];
  if(root["character_services"] is JsonObject old&&old["day"]?.GetValue<string>()==day&&old["used"] is JsonArray prev)
   for(int i=0;i<8&&i<prev.Count;i++)current[i]=(byte)Math.Clamp(prev[i]?.GetValue<int>()??0,0,255);
  if(slot<8)current[slot]=value;
  foreach(var b in current)arr.Add(b);
  root["character_services"]=new JsonObject{["day"]=day,["used"]=arr};
  return root.ToJsonString();
 }
 internal CharRow? CommitState(CharRow expected,string state)=>CommitCharacterState(expected,state);
 public CharRow? IncrementServiceUsage(CharRow expected, byte slot, DateTimeOffset now){
  var usage=GetServiceUsage(expected,now);
  return CommitCharacterState(expected,WithServiceUsage(expected.StateJson,slot,(byte)Math.Min(255,usage[slot]+1),now));
 }
 public Dictionary<byte,long> PremiumExpirations(string account){
  if(!PostgresUp){lock(_gate)return new(_file.PremiumExpirations.GetValueOrDefault(account)??new());}
  using var c=new NpgsqlConnection(_cfg.ConnectionString);c.Open();using var q=new NpgsqlCommand("SELECT body FROM settings WHERE account_id=@a AND kind=10003",c);q.Parameters.AddWithValue("a",account);return q.ExecuteScalar() is byte[] bytes?JsonSerializer.Deserialize<Dictionary<byte,long>>(bytes):new();
 }
 private CharRow CommitPremiumGift(CharRow expected,string state,IEnumerable<GiftCatalog.Reward> rewards,int cost=0,bool kingPack=false){
  state=EnsureMythOptions(state);
  // Commodity 105773: account purchase window, server-only key outside the service and contract ranges.
  Dictionary<byte,long> ApplyOrder(Dictionary<byte,long> old){
   const byte kingPackReset=250;
   var now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
   if(kingPack && old.GetValueOrDefault(kingPackReset)>now)return null;
   var result=PremiumContracts.Extend(old,rewards,now);
   if(kingPack)result[kingPackReset]=((now+7200)/86400+1)*86400-7200; // 06:00 CN
   return result;
 }
  if(!PostgresUp){lock(_gate){var old=_file.PremiumExpirations.GetValueOrDefault(expected.AccountId);var order=ApplyOrder(old??new());if(order==null)return null;_file.PremiumExpirations[expected.AccountId]=order;var saved=CommitCharacterState(expected,state,cost);if(saved==null){if(old==null)_file.PremiumExpirations.Remove(expected.AccountId);else _file.PremiumExpirations[expected.AccountId]=old;}return saved;}}
  try{using var c=new NpgsqlConnection(_cfg.ConnectionString);c.Open();using var tx=c.BeginTransaction();using(var guard=new NpgsqlCommand("SELECT id FROM accounts WHERE id=@a FOR UPDATE",c,tx)){guard.Parameters.AddWithValue("a",expected.AccountId);if(guard.ExecuteScalar()==null)return null;}
   Dictionary<byte,long> old;using(var read=new NpgsqlCommand("SELECT body FROM settings WHERE account_id=@a AND kind=10003",c,tx)){read.Parameters.AddWithValue("a",expected.AccountId);old=read.ExecuteScalar() is byte[] bytes?JsonSerializer.Deserialize<Dictionary<byte,long>>(bytes):new();}
   using(var write=new NpgsqlCommand("UPDATE characters SET state_json=@n,revision=revision+1 WHERE id=@id AND account_id=@a AND state_json=@old",c,tx)){write.Parameters.AddWithValue("n",state);write.Parameters.AddWithValue("id",expected.Id);write.Parameters.AddWithValue("a",expected.AccountId);write.Parameters.AddWithValue("old",expected.StateJson);if(write.ExecuteNonQuery()!=1)return null;}
   var next=ApplyOrder(old);if(next==null)return null;using(var save=new NpgsqlCommand("INSERT INTO settings(account_id,kind,body) VALUES(@a,10003,@b) ON CONFLICT(account_id,kind) DO UPDATE SET body=excluded.body",c,tx)){save.Parameters.AddWithValue("a",expected.AccountId);save.Parameters.AddWithValue("b",JsonSerializer.SerializeToUtf8Bytes(next));save.ExecuteNonQuery();}if(cost>0)DebitInTransaction(c,tx,expected.AccountId,cost);tx.Commit();return expected with{StateJson=state};
  }catch(Exception e){_log.Write("DIAG premium gift rejected "+e.Message);return null;}
 }
 // 同时保存契约消耗和账号权益期限。
 internal CharRow? UseContractItem(CharRow row,int slot,long itemId){
  var inv=GetInventory(row);int at=inv.FindIndex(x=>x.Slot==slot&&x.ItemId==itemId&&x.Count>0);
  if(at<0)return null;
  var item=inv[at];inv.RemoveAt(at);if(item.Count>1)inv.Add((slot,itemId,item.Count-1));
  return CommitPremiumGift(row,WithInventory(row.StateJson,inv),[new GiftCatalog.Reward(itemId,1,"premium")]);
 }
}
public sealed partial class GameServer {
 private readonly System.Collections.Concurrent.ConcurrentDictionary<string,(int Day,bool Login,bool Box)> _pcRoomClaimed=new();
 private (int Day,bool Login,bool Box) GetPcRoomState(string account){int day=(int)(DateTimeOffset.UtcNow.ToUnixTimeSeconds()/86400);var st=_pcRoomClaimed.GetOrAdd(account,_=>(day,false,false));if(st.Day!=day){st=(day,false,false);_pcRoomClaimed[account]=st;}return st;}
 private Dictionary<byte,long> GetPremiumDeadlines(GameSession s){var deadlines=_store.PremiumExpirations(s.Account ?? "");s.PremiumDeadlines=deadlines;return deadlines;}
 private bool PremiumActive(GameSession s,byte type,long now){if(s.PremiumDeadlines==null)s.PremiumDeadlines=_store.PremiumExpirations(s.Account ?? "");return s.PremiumDeadlines.TryGetValue(type,out long until)&&until>now;}
 private byte[] ServiceUsageFor(GameSession s,long now){var usage=CharStore.GetServiceUsage(s.Selected,DateTimeOffset.FromUnixTimeSeconds(now));if(s.Phase=="Dungeon"&&s.DungeonEnteredAt!=default&&s.HpMpRecoveryUsedRun==s.DungeonEnteredAt)usage[PremiumContracts.HpMpSlot]=1;return usage;}
 private Task SendPremiumContractsAsync(Stream stream, GameSession s) =>
     PublishPremiumContractsAsync(stream, s, refreshSkills: true);

 private async Task PublishPremiumContractsAsync(Stream stream, GameSession s, bool refreshSkills)
 {
  if (s.Selected == null || s.Account == null) return;
  long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
  bool previousMaster = s.SkillMasterRefreshAt > 0;
  bool expiredSkills = false;
  if (!IsDuelChannel(s))
  {
      var ex = _store.ExpireSkillMaster(s.Selected, now);
      if (ex != null && !ReferenceEquals(ex, s.Selected))
      {
          ApplyTicketRow(s, ex);
          expiredSkills = true;
          _log.Write($"DIAG skill-master-expired char={s.Selected.Id} sp={CharStore.GetSpSpent(s.Selected)}");
      }
  }
  var deadlines=GetPremiumDeadlines(s);var active=deadlines.Where(p=>PremiumContracts.IsPremiumType(p.Key)&&p.Value>now).OrderBy(p=>p.Key).ToList();var list=new List<(byte Type,ulong Remaining)>();foreach(var p in active)list.Add((p.Key,(ulong)(p.Value-now)));if(!list.Any(x=>x.Type==128))list.Add((128,uint.MaxValue));var b=new List<byte>{(byte)list.Count};foreach(var p in list){b.Add(p.Type);b.AddRange(BitConverter.GetBytes(p.Remaining));}await SendAsync(stream,s,0,1755,b.ToArray(),"premium-active1755");foreach(var p in active){var change=new List<byte>{2,0,p.Key};change.AddRange(BitConverter.GetBytes((ulong)(p.Value-now)));await SendAsync(stream,s,0,66,change.ToArray(),"premium-change66");}if(deadlines.Keys.Any(PremiumContracts.IsServiceKey))await SendAsync(stream,s,1,897,Packets.PremiumServicesSnapshot(deadlines,now,ServiceUsageFor(s,now)),"premium-services897");var pc=GetPcRoomState(s.Account);await SendAsync(stream,s,0,1505,new byte[]{0,0,0,0,pc.Login?(byte)1:(byte)0},"pcroom-login1505");await SendAsync(stream,s,0,1627,new byte[]{pc.Box?(byte)1:(byte)0},"pcroom-rentalbox1627");await SendAsync(stream,s,0,1740,new byte[]{1},"pcroom-rental1740");
  // Free awakening ranks are server-derived, so changing the contract alone
  // cannot refresh an open skill window. Send N19 after the contract notices.
  long until = deadlines.GetValueOrDefault(PremiumContracts.SkillMasterType);
  s.SkillMasterRefreshAt = !IsDuelChannel(s) && until > now ? until : 0;
  if (refreshSkills && !IsDuelChannel(s) && (expiredSkills || previousMaster != (s.SkillMasterRefreshAt != 0)))
      await SendAsync(stream, s, 0, 19, SkillInfoFor(s, true), "skill-master-refresh19");
  // N889 晶之契约当前选择恢复（110 LocalCrystalContractModule 进城投影）。
  await SendAsync(stream,s,0,889,new byte[]{0,CharStore.GetCrystalSelection(s.Selected)},"premium-crystal889");}
 // 客户端上报角色服务状态（C897，76B = action U8 + 0 + slot U8 + 0 + 72B 零尾；80B 为块对齐补零）。
 // 槽位3=7种Buff每日每角色10次；槽位4=HP/MP自动恢复（按当前副本局标记 used=1）；其他服务纯客户端按 897 到期时间生效。
 private async Task HandleCharacterServiceRequestAsync(Stream stream,GameSession s,byte[] body){
  if(!CurrentPlayer(s)||s.Selected==null||s.Account==null)return;
  var nowUtc=DateTimeOffset.UtcNow;long now=nowUtc.ToUnixTimeSeconds();
  int len=body.Length;
  if(len==80&&body.AsSpan(76).IndexOfAnyExcept((byte)0)<0)len=76;
  bool report=len==76&&body[1]==0&&body[3]==0&&body.AsSpan(4,72).IndexOfAnyExcept((byte)0)<0;
  byte action=body.Length>=1?body[0]:(byte)0;byte slot=body.Length>=3?body[2]:(byte)0;
  _log.Write($"DIAG character-service-897 id={s.Selected.Id} len={body.Length} slot={slot} action={action} body={Convert.ToHexString(body)}");
  if(report&&slot==PremiumContracts.SevenBuffSlot&&action==1){
   var deadlines=GetPremiumDeadlines(s);
   if(deadlines.TryGetValue(PremiumContracts.ServiceKey(PremiumContracts.SevenBuffSlot),out long until)&&until>now){
    var usage=CharStore.GetServiceUsage(s.Selected,nowUtc);
    if(usage[PremiumContracts.SevenBuffSlot]<PremiumContracts.SevenBuffDailyLimit){
     var saved=_store.IncrementServiceUsage(s.Selected,PremiumContracts.SevenBuffSlot,nowUtc);
     if(saved!=null)ApplyTicketRow(s,saved);
     _log.Write($"DIAG character-service-897-sevenbuff id={s.Selected.Id} used={usage[PremiumContracts.SevenBuffSlot]+1}/{PremiumContracts.SevenBuffDailyLimit}");
    }else _log.Write($"DIAG character-service-897-sevenbuff-quota id={s.Selected.Id} used={usage[PremiumContracts.SevenBuffSlot]}/{PremiumContracts.SevenBuffDailyLimit}");
   }else _log.Write($"DIAG character-service-897-sevenbuff-inactive id={s.Selected.Id}");
  }else if(report&&slot==PremiumContracts.HpMpSlot&&action is 1 or 4){
   s.HpMpRecoveryUsedRun=s.DungeonEnteredAt;
   _log.Write($"DIAG character-service-897-hpmp id={s.Selected.Id} action={action}");
  }else if(!report){
   _log.Write($"DIAG character-service-897-unknown id={s.Selected.Id} len={len}");
  }
  var deadlinesNow=GetPremiumDeadlines(s);
  await SendAsync(stream,s,1,897,Packets.PremiumServicesSnapshot(deadlinesNow,now,ServiceUsageFor(s,now)),"ack-character-service897");
 }
 private async Task HandlePcRoomRewardAsync(Stream stream,GameSession s,ushort op){
  if(!CurrentPlayer(s)||s.Selected==null||s.Account==null){await SendAsync(stream,s,1,op,new byte[]{0,19,0,1,0,0,0},"pcroom-reward-fail");return;}
  var st=GetPcRoomState(s.Account);
  bool isLogin=op==1542;
  if((isLogin&&st.Login)||(!isLogin&&st.Box)){await SendAsync(stream,s,1,op,new byte[]{0,19,0,1,0,0,0},"pcroom-reward-already");return;}
  long rewardItem=isLogin?490007905L:490018656L;
  var added=_store.AddInventoryItem(s.Account,s.Selected.Id,rewardItem,1);
  if(added.Row==null||added.Slot<0){await SendAsync(stream,s,1,op,new byte[]{0,19,0,3,0,0,0},"pcroom-reward-full");return;}
  ApplyTicketRow(s,added.Row);
  st=isLogin?(st.Day,true,st.Box):(st.Day,st.Login,true);
  _pcRoomClaimed[s.Account]=st;
  // V34 的 N1627 只缓存领取标记，C1629 成功回包才读取它并刷新租赁按钮。
  await SendAsync(stream,s,0,1627,new byte[]{st.Box?(byte)1:(byte)0},"pcroom-rentalbox1627");
  await SendAsync(stream,s,1,op,new byte[]{1,0,0,0,0},"pcroom-reward-ack");
  await SendAsync(stream,s,0,14,Packets.UpdateItem14(added.Slot,rewardItem,added.NewCount,CharStore.GetUnsealed(added.Row),CharStore.GetDurability(added.Row)),"pcroom-reward-item14");
  await SendAsync(stream,s,0,1505,new byte[]{0,0,0,0,st.Login?(byte)1:(byte)0},"pcroom-login1505");
  _log.Write($"DIAG pcroom-reward-ok op={op} char={s.Selected.Id} item={rewardItem} slot={added.Slot} count={added.NewCount}");
 }
}
