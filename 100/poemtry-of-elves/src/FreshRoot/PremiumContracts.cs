using System;using System.Linq;using System.IO;using System.Collections.Generic;using System.Text.Json;using System.Text.Json.Nodes;using System.Threading.Tasks;using Npgsql;
namespace FreshRoot;
public static class PremiumContracts {
 public static readonly Dictionary<long,(byte Type,long Seconds)> Rules=new(){
{30L,(22,86400L)},{2660704L,(22,86400L)},{741L,(22,172800L)},{31L,(22,259200L)},{32L,(22,432000L)},{33L,(22,604800L)},{2660050L,(22,864000L)},{34L,(22,1296000L)},{2660012L,(22,2592000L)},{10096109L,(22,3600L)},{2683454L,(22,518400L)},{2683455L,(22,1209600L)},{490700031L,(22,86400L)},{490700032L,(22,864000L)},{490700033L,(22,8640000L)},{490704739L,(22,1296000L)},{490706833L,(22,604800L)},{43L,(27,86400L)},{2660705L,(27,86400L)},{742L,(27,172800L)},{44L,(27,259200L)},{45L,(27,604800L)},{2660051L,(27,864000L)},{46L,(27,1296000L)},{2660013L,(27,2592000L)},{10096110L,(27,3600L)},{2683452L,(27,518400L)},{2683453L,(27,1209600L)},{490700028L,(27,86400L)},{490700029L,(27,864000L)},{490700030L,(27,8640000L)},{490704740L,(27,1296000L)},{490706834L,(27,604800L)},{2660703L,(84,86400L)},{2660409L,(84,259200L)},{2660410L,(84,604800L)},{2660411L,(84,1296000L)},{10096112L,(84,3600L)},{2683456L,(84,518400L)},{2683457L,(84,2592000L)},{490700021L,(84,86400L)},{490700022L,(84,864000L)},{490700023L,(84,8640000L)},{490706835L,(84,604800L)},{10000391L,(97,86400L)},{10000388L,(97,259200L)},{10000389L,(97,604800L)},{10000390L,(97,1296000L)},{10096113L,(97,3600L)},{2683458L,(97,518400L)},{2683459L,(97,2592000L)},{490700034L,(97,86400L)},{490700035L,(97,864000L)},{490700036L,(97,8640000L)},{490704741L,(97,1296000L)}};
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
 public const byte ServiceKeyBase=200;
 public static byte ServiceKey(byte slot)=>(byte)(ServiceKeyBase+slot);
 public static bool IsPremiumType(byte key)=>key is 22 or 27 or 84 or 97;
 public static bool IsServiceKey(byte key)=>key>=ServiceKeyBase&&key<ServiceKeyBase+8;
 public static bool TryResolveContractItem(long itemId,out byte key,out long seconds){
  if(Rules.TryGetValue(itemId,out var rule)){key=rule.Type;seconds=rule.Seconds;return true;}
  if(ServiceRules.TryGetValue(itemId,out var service)){key=ServiceKey(service.Slot);seconds=service.Seconds;return true;}
  key=0;seconds=0;return false;
 }
 public static Dictionary<byte,long> Extend(Dictionary<byte,long> current,IEnumerable<GiftCatalog.Reward> rewards,long now){var next=new Dictionary<byte,long>(current);foreach(var r in rewards.Where(r=>r.Kind=="premium")){var rule=Rules[r.Item];next[rule.Type]=checked(Math.Max(now,next.GetValueOrDefault(rule.Type))+rule.Seconds*r.Count);}return next;}
}
public sealed partial class CharStore {
 public Dictionary<byte,long> PremiumExpirations(string account){
  if(!PostgresUp){lock(_gate)return new(_file.PremiumExpirations.GetValueOrDefault(account)??new());}
  using var c=new NpgsqlConnection(_cfg.ConnectionString);c.Open();using var q=new NpgsqlCommand("SELECT body FROM settings WHERE account_id=@a AND kind=10003",c);q.Parameters.AddWithValue("a",account);return q.ExecuteScalar() is byte[] bytes?JsonSerializer.Deserialize<Dictionary<byte,long>>(bytes):new();
 }
 private CharRow CommitPremiumGift(CharRow expected,string state,IEnumerable<GiftCatalog.Reward> rewards){
  if(!PostgresUp){lock(_gate){var old=_file.PremiumExpirations.GetValueOrDefault(expected.AccountId);_file.PremiumExpirations[expected.AccountId]=PremiumContracts.Extend(old??new(),rewards,DateTimeOffset.UtcNow.ToUnixTimeSeconds());var saved=CommitCharacterState(expected,state);if(saved==null){if(old==null)_file.PremiumExpirations.Remove(expected.AccountId);else _file.PremiumExpirations[expected.AccountId]=old;}return saved;}}
  try{using var c=new NpgsqlConnection(_cfg.ConnectionString);c.Open();using var tx=c.BeginTransaction();using(var guard=new NpgsqlCommand("SELECT id FROM accounts WHERE id=@a FOR UPDATE",c,tx)){guard.Parameters.AddWithValue("a",expected.AccountId);if(guard.ExecuteScalar()==null)return null;}
   Dictionary<byte,long> old;using(var read=new NpgsqlCommand("SELECT body FROM settings WHERE account_id=@a AND kind=10003",c,tx)){read.Parameters.AddWithValue("a",expected.AccountId);old=read.ExecuteScalar() is byte[] bytes?JsonSerializer.Deserialize<Dictionary<byte,long>>(bytes):new();}
   using(var write=new NpgsqlCommand("UPDATE characters SET state_json=@n,revision=revision+1 WHERE id=@id AND account_id=@a AND state_json=@old",c,tx)){write.Parameters.AddWithValue("n",state);write.Parameters.AddWithValue("id",expected.Id);write.Parameters.AddWithValue("a",expected.AccountId);write.Parameters.AddWithValue("old",expected.StateJson);if(write.ExecuteNonQuery()!=1)return null;}
   var next=PremiumContracts.Extend(old,rewards,DateTimeOffset.UtcNow.ToUnixTimeSeconds());using(var save=new NpgsqlCommand("INSERT INTO settings(account_id,kind,body) VALUES(@a,10003,@b) ON CONFLICT(account_id,kind) DO UPDATE SET body=excluded.body",c,tx)){save.Parameters.AddWithValue("a",expected.AccountId);save.Parameters.AddWithValue("b",JsonSerializer.SerializeToUtf8Bytes(next));save.ExecuteNonQuery();}tx.Commit();return expected with{StateJson=state};
  }catch(Exception e){_log.Write("DIAG premium gift rejected "+e.Message);return null;}
 }
 // 购买/使用契约时直接累加账号权益到期时间。返回新的到期 unix 秒，失败返回 0。
 public long ExtendAccountPremium(string account,byte key,long seconds){
  if(string.IsNullOrEmpty(account)||seconds<=0)return 0;
  long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
  if(!PostgresUp){
   lock(_gate){
    if(!_file.PremiumExpirations.TryGetValue(account,out var current)||current==null){current=new Dictionary<byte,long>();_file.PremiumExpirations[account]=current;}
    long next=checked(Math.Max(now,current.GetValueOrDefault(key))+seconds);
    current[key]=next;SaveFile();return next;
   }
  }
  try{
   using var c=new NpgsqlConnection(_cfg.ConnectionString);c.Open();using var tx=c.BeginTransaction();
   using(var guard=new NpgsqlCommand("SELECT id FROM accounts WHERE id=@a FOR UPDATE",c,tx)){guard.Parameters.AddWithValue("a",account);if(guard.ExecuteScalar()==null){tx.Rollback();return 0;}}
   Dictionary<byte,long> current;using(var read=new NpgsqlCommand("SELECT body FROM settings WHERE account_id=@a AND kind=10003",c,tx)){read.Parameters.AddWithValue("a",account);current=read.ExecuteScalar() is byte[] bytes?JsonSerializer.Deserialize<Dictionary<byte,long>>(bytes):new Dictionary<byte,long>();}
   if(current==null)current=new Dictionary<byte,long>();
   long next=checked(Math.Max(now,current.GetValueOrDefault(key))+seconds);current[key]=next;
   using(var save=new NpgsqlCommand("INSERT INTO settings(account_id,kind,body) VALUES(@a,10003,@b) ON CONFLICT(account_id,kind) DO UPDATE SET body=excluded.body",c,tx)){save.Parameters.AddWithValue("a",account);save.Parameters.AddWithValue("b",JsonSerializer.SerializeToUtf8Bytes(current));save.ExecuteNonQuery();}
   tx.Commit();return next;
  }catch(Exception e){_log.Write($"DIAG premium-extend-failed account={account} key={key} err={e.Message}");return 0;}
 }
 // 背包内契约道具右键使用：从指定槽位扣 1 个。
 internal CharRow? UseContractItem(CharRow row,int slot,long itemId){
  var inv=GetInventory(row);int at=inv.FindIndex(x=>x.Slot==slot&&x.ItemId==itemId&&x.Count>0);
  if(at<0)return null;
  var item=inv[at];inv.RemoveAt(at);if(item.Count>1)inv.Add((slot,itemId,item.Count-1));
  return CommitCharacterState(row,WithInventory(row.StateJson,inv));
 }
}
public sealed partial class GameServer {
 private readonly System.Collections.Concurrent.ConcurrentDictionary<string,(int Day,bool Login,bool Box)> _pcRoomClaimed=new();
 private (int Day,bool Login,bool Box) GetPcRoomState(string account){int day=(int)(DateTimeOffset.UtcNow.ToUnixTimeSeconds()/86400);var st=_pcRoomClaimed.GetOrAdd(account,_=>(day,false,false));if(st.Day!=day){st=(day,false,false);_pcRoomClaimed[account]=st;}return st;}
 private async Task SendPremiumContractsAsync(Stream stream,GameSession s){if(s.Selected==null||s.Account==null)return;long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();var deadlines=_store.PremiumExpirations(s.Account);var active=deadlines.Where(p=>PremiumContracts.IsPremiumType(p.Key)&&p.Value>now).OrderBy(p=>p.Key).ToList();var list=new List<(byte Type,ulong Remaining)>();foreach(var p in active)list.Add((p.Key,(ulong)(p.Value-now)));if(!list.Any(x=>x.Type==128))list.Add((128,uint.MaxValue));var b=new List<byte>{(byte)list.Count};foreach(var p in list){b.Add(p.Type);b.AddRange(BitConverter.GetBytes(p.Remaining));}await SendAsync(stream,s,0,1755,b.ToArray(),"premium-active1755");foreach(var p in active){var change=new List<byte>{2,0,p.Key};change.AddRange(BitConverter.GetBytes((ulong)(p.Value-now)));await SendAsync(stream,s,0,66,change.ToArray(),"premium-change66");}if(deadlines.Keys.Any(PremiumContracts.IsServiceKey))await SendAsync(stream,s,1,897,Packets.PremiumServicesSnapshot(deadlines,now),"premium-services897");var pc=GetPcRoomState(s.Account);await SendAsync(stream,s,0,1505,new byte[]{0,0,0,0,pc.Login?(byte)1:(byte)0},"pcroom-login1505");await SendAsync(stream,s,0,1627,new byte[]{pc.Box?(byte)1:(byte)0},"pcroom-rentalbox1627");await SendAsync(stream,s,0,1740,new byte[]{1},"pcroom-rental1740");}
 // 客户端请求/上报角色服务状态（C897，例如自动修理）。当前只回传完整 8 槽快照；
 // 每日次数由本服尚未落库，先保证已购买服务能正常确认。 
 private async Task HandleCharacterServiceRequestAsync(Stream stream,GameSession s,byte[] body){
  if(!CurrentPlayer(s)||s.Selected==null||s.Account==null)return;
  long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();var deadlines=_store.PremiumExpirations(s.Account);
  _log.Write($"DIAG character-service-897 id={s.Selected.Id} len={body.Length} body={Convert.ToHexString(body)}");
  await SendAsync(stream,s,1,897,Packets.PremiumServicesSnapshot(deadlines,now),"ack-character-service897");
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
  await SendAsync(stream,s,1,op,new byte[]{1,0,0,0,0},"pcroom-reward-ack");
  await SendAsync(stream,s,0,14,Packets.UpdateItem14(added.Slot,rewardItem,added.NewCount,CharStore.GetUnsealed(added.Row),CharStore.GetDurability(added.Row)),"pcroom-reward-item14");
  await SendAsync(stream,s,0,1505,new byte[]{0,0,0,0,st.Login?(byte)1:(byte)0},"pcroom-login1505");
  await SendAsync(stream,s,0,1627,new byte[]{st.Box?(byte)1:(byte)0},"pcroom-rentalbox1627");
  _log.Write($"DIAG pcroom-reward-ok op={op} char={s.Selected.Id} item={rewardItem} slot={added.Slot} count={added.NewCount}");
 }
}
