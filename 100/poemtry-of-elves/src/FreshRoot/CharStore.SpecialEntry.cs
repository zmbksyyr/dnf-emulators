using System;using System.Text.Json.Nodes;using System.Linq;using System.Text.Json;using System.IO;using System.Data.Common;using Npgsql;
namespace FreshRoot;
public sealed partial class CharStore {
 // Oculus (kind 6) entry rules, per mode — 17173 攻略 + DNF 官网 100 级版本页
 // （theoculus.etc 原文提不出来，见 oculus-gap 报告 §5 B4；mode 2 的 1/2/1
 // 取自 DungeonCounts.cs 旧注释，未见原文）：
 //   mode 0 复活圣殿 (100000007): 30 疲劳，每日 1 次，每周 3 次，每周翻牌奖励 2 次。
 //   mode 2 单人 (400000389): 30 疲劳，每日 1 次，每周 2 次，每周 Boss 奖励 1 次。
 //   mode 3 被深渊蚕食的圣殿 (100000213): 8 疲劳，无次数限制，每日特殊奖励 1 次。
 //   mode 6 (100002669, Oculus_1p.dgn): 身份未查到，沿用旧规则（30 疲劳，每日 1/每周 2）。
 // Fiend War (kind 5): 30 疲劳，每日 1 次，每周 1 次（Codex 的版本，不动）。
 // One optimistic-concurrency commit pays fatigue and records the whole run,
 // rather than charging each Evildom sector or charging again on settlement.
 public static int SpecialFatigueCost(byte kind,ushort mode)=>kind==6&&mode==3?8:30;
 private static bool OculusEntryBlocked(DungeonCounts c,ushort mode)=>mode==3?false:mode==0?c.OculusDaily>=1||c.OculusWeekly>=3:c.OculusDaily>=1||c.OculusWeekly>=2;
 private string PlanSpecialRun(CharRow expected,byte kind,ushort mode,DateTimeOffset now){
  if(expected==null||kind is not (5 or 6))return null;
  string state=NormalizeDungeonCountsState(NormalizeFatigueState(expected.StateJson,now),now,out var c);
  var root=JsonNode.Parse(state)!.AsObject();int fatigue=root["fatigue"]?.GetValue<int>()??156;
  int cost=SpecialFatigueCost(kind,mode);
  if(fatigue<cost||(!UnlimitedEntries&&(kind==6?OculusEntryBlocked(c,mode):(c.FiendDaily>=1||c.FiendWeekly>=1))))return null;
  root["fatigue"]=ApplyFatigueCost(fatigue,cost);
  if(!UnlimitedEntries){
   if(kind==6){if(mode!=3){root["oculus_daily"]=c.OculusDaily+1;root["oculus_weekly"]=c.OculusWeekly+1;}}
   else{root["fiend_daily"]=c.FiendDaily+1;root["fiend_weekly"]=c.FiendWeekly+1;}
  }

  root["special_entry_kind"]=kind;root["special_entry_day"]=DungeonCountsDay(now);root["special_entry_week"]=DungeonCountsWeek(now);root["special_entry_fatigue"]=cost;
  return root.ToJsonString();
 }
 public CharRow StartSpecialRun(CharRow expected,byte kind,DateTimeOffset now)=>StartSpecialParty(new[]{expected},kind,0,now)?.Single();
 public CharRow[] StartSpecialParty(CharRow[] rows,byte kind,DateTimeOffset now)=>StartSpecialParty(rows,kind,0,now);
 public CharRow[] StartSpecialParty(CharRow[] rows,byte kind,ushort mode,DateTimeOffset now){
  if(rows.Length<1||rows.Length>4||rows.Any(r=>r==null)||rows.Select(r=>r.Id).Distinct().Count()!=rows.Length)return null;
  var plans=rows.Select(r=>PlanSpecialRun(r,kind,mode,now)).ToArray();return CommitSpecialParty(rows,plans);
 }
 public CharRow[] RefundSpecialParty(CharRow[] rows,byte kind,DateTimeOffset now){
  if(kind is not (5 or 6)||rows==null||rows.Length<1||rows.Length>4||rows.Any(r=>r==null)||rows.Select(r=>r.Id).Distinct().Count()!=rows.Length)return null;
  var plans=rows.Select(r=>{var root=JsonNode.Parse(NormalizeDungeonCountsState(NormalizeFatigueState(r.StateJson,now),now,out _))!.AsObject();if(root["special_entry_kind"]?.GetValue<int>()!=kind)return null;string prefix=kind==6?"oculus":"fiend";if(root["special_entry_day"]?.GetValue<string>()==DungeonCountsDay(now)){root[prefix+"_daily"]=Math.Max(0,ReadCount(root,prefix+"_daily")-1);/* Leaving an entered run never restores spent fatigue. */}if(root["special_entry_week"]?.GetValue<string>()==DungeonCountsWeek(now))root[prefix+"_weekly"]=Math.Max(0,ReadCount(root,prefix+"_weekly")-1);root.Remove("special_entry_kind");root.Remove("special_entry_fatigue");return root.ToJsonString();}).ToArray();return CommitSpecialParty(rows,plans);
 }
 // 流放者山脉 (kind 7): 30 疲劳, 每日 1 次, 每周 3 次 (gap 报告 + 任务简报;
 // 分模式数值未查到, 对 0/2/6 一律套用). 在 op1816 Start 时一次性扣,
 // 用 exile_entry_* 标记, 与 5/6 的 special_entry_* 分开, 不冲突.
 // 抗魔 5938 无法校验 (服务端无名望/抗魔值); 前置任务 ID 未查到, 不设任务门.
 private string PlanExileRun(CharRow expected, ushort mode, DateTimeOffset now)
 {
  if (expected == null || mode is not (0 or 2 or 6)) return null;
  string state = NormalizeDungeonCountsState(NormalizeFatigueState(expected.StateJson, now), now, out var c);
  var root = JsonNode.Parse(state)!.AsObject();
  int fatigue = root["fatigue"]?.GetValue<int>() ?? 156;
  if (fatigue < ExileRun.FatigueCost || (!UnlimitedEntries && (c.ExileDaily >= ExileRun.DailyCap || c.ExileWeekly >= ExileRun.WeeklyCap))) return null;
  int after = ApplyFatigueCost(fatigue, ExileRun.FatigueCost);
  root["fatigue"] = after;
  if (!UnlimitedEntries) { root["exile_daily"] = c.ExileDaily + 1; root["exile_weekly"] = c.ExileWeekly + 1; }
  root["exile_entry_day"] = DungeonCountsDay(now);
  root["exile_entry_week"] = DungeonCountsWeek(now);
  root["exile_entry_fatigue"] = fatigue - after;
  return root.ToJsonString();
 }
 public CharRow[] StartExileParty(CharRow[] rows, ushort mode, DateTimeOffset now)
 {
  if (rows.Length < 1 || rows.Length > 4 || rows.Any(r => r == null) || rows.Select(r => r.Id).Distinct().Count() != rows.Length) return null;
  var plans = rows.Select(r => PlanExileRun(r, mode, now)).ToArray();
  return CommitSpecialParty(rows, plans);
 }
 public CharRow[] RefundExileParty(CharRow[] rows, DateTimeOffset now)
 {
  if (rows == null || rows.Length < 1 || rows.Length > 4 || rows.Any(r => r == null) || rows.Select(r => r.Id).Distinct().Count() != rows.Length) return null;
  var plans = rows.Select(r =>
  {
   var root = JsonNode.Parse(NormalizeDungeonCountsState(NormalizeFatigueState(r.StateJson, now), now, out _))!.AsObject();
   if (root["exile_entry_day"] == null && root["exile_entry_week"] == null) return root.ToJsonString();
   if (root["exile_entry_day"]?.GetValue<string>() == DungeonCountsDay(now)) { root["exile_daily"] = Math.Max(0, ReadCount(root, "exile_daily") - 1); int refund = ReadCount(root, "exile_entry_fatigue"); if (refund > 0) root["fatigue"] = ReadCount(root, "fatigue") + refund; }
   if (root["exile_entry_week"]?.GetValue<string>() == DungeonCountsWeek(now)) root["exile_weekly"] = Math.Max(0, ReadCount(root, "exile_weekly") - 1);
   root.Remove("exile_entry_day"); root.Remove("exile_entry_week"); root.Remove("exile_entry_fatigue");
   return root.ToJsonString();
  }).ToArray();
  return CommitSpecialParty(rows, plans);
 }

 // 黑鸦之境 (kind 11): 周常 521 + 单人 663 在 op16 入场时扣 30 疲劳 +
 // 周入场 +1 (周 3 次); 每日 522-525 不扣 30 (只走通用 op16 的 1 疲劳),
 // 也不占周次数, 所以 PlanBlackCrowRun 对每日直接返回原状态 (只作
 // 乐观并发校验, 不改任何计数). 用 blackcrow_entry_* 标记, 与 5/6 分开.
 private string PlanBlackCrowRun(CharRow expected, uint dungeonId, DateTimeOffset now)
 {
  if (expected == null || !BlackCrowRun.IsBlackCrowDungeon(dungeonId)) return null;
  if (!BlackCrowRun.IsChargedDungeon(dungeonId)) return NormalizeDungeonCountsState(NormalizeFatigueState(expected.StateJson, now), now, out _);
  string state = NormalizeDungeonCountsState(NormalizeFatigueState(expected.StateJson, now), now, out var c);
  var root = JsonNode.Parse(state)!.AsObject();
  int fatigue = root["fatigue"]?.GetValue<int>() ?? 156;
  if (fatigue < BlackCrowRun.FatigueCost || (!UnlimitedEntries && (c.BlackCrowDaily >= BlackCrowRun.DailyEntryCap || c.BlackCrowWeekly >= BlackCrowRun.WeeklyEntryCap))) return null;
  int after = ApplyFatigueCost(fatigue, BlackCrowRun.FatigueCost);
  root["fatigue"] = after;
  if (!UnlimitedEntries) { root["blackcrow_daily"] = c.BlackCrowDaily + 1; root["blackcrow_weekly"] = c.BlackCrowWeekly + 1; }
  root["blackcrow_entry_day"] = DungeonCountsDay(now);
  root["blackcrow_entry_week"] = DungeonCountsWeek(now);
  root["blackcrow_entry_fatigue"] = fatigue - after;
  return root.ToJsonString();
 }
 public CharRow[] StartBlackCrowParty(CharRow[] rows, uint dungeonId, DateTimeOffset now)
 {
  if (rows.Length < 1 || rows.Length > 4 || rows.Any(r => r == null) || rows.Select(r => r.Id).Distinct().Count() != rows.Length) return null;
  var plans = rows.Select(r => PlanBlackCrowRun(r, dungeonId, now)).ToArray();
  return CommitSpecialParty(rows, plans);
 }
 public CharRow[] RefundBlackCrowParty(CharRow[] rows, DateTimeOffset now)
 {
  if (rows == null || rows.Length < 1 || rows.Length > 4 || rows.Any(r => r == null) || rows.Select(r => r.Id).Distinct().Count() != rows.Length) return null;
  var plans = rows.Select(r =>
  {
   var root = JsonNode.Parse(NormalizeDungeonCountsState(NormalizeFatigueState(r.StateJson, now), now, out _))!.AsObject();
   if (root["blackcrow_entry_day"] == null && root["blackcrow_entry_week"] == null) return root.ToJsonString();
   if (root["blackcrow_entry_day"]?.GetValue<string>() == DungeonCountsDay(now)) { root["blackcrow_daily"] = Math.Max(0, ReadCount(root, "blackcrow_daily") - 1); int refund = ReadCount(root, "blackcrow_entry_fatigue"); if (refund > 0) root["fatigue"] = ReadCount(root, "fatigue") + refund; }
   if (root["blackcrow_entry_week"]?.GetValue<string>() == DungeonCountsWeek(now)) root["blackcrow_weekly"] = Math.Max(0, ReadCount(root, "blackcrow_weekly") - 1);
   root.Remove("blackcrow_entry_day"); root.Remove("blackcrow_entry_week"); root.Remove("blackcrow_entry_fatigue");
   return root.ToJsonString();
  }).ToArray();
  return CommitSpecialParty(rows, plans);
 }

 private CharRow[] CommitSpecialParty(CharRow[] rows,string[] plans){
  if(plans.Any(p=>p==null))return null;
  var next=rows.Select((r,i)=>r with{StateJson=plans[i]}).ToArray();
  if(PostgresUp){try{using var c=new NpgsqlConnection(_cfg.ConnectionString);((DbConnection)(object)c).Open();using var tx=((DbConnection)(object)c).BeginTransaction();
   for(int i=0;i<rows.Length;i++){using var cmd=new NpgsqlCommand("UPDATE characters SET state_json=@next, revision=revision+1 WHERE id=@id AND account_id=@a AND state_json=@old",c);((DbCommand)(object)cmd).Transaction=tx;cmd.Parameters.AddWithValue("next",plans[i]);cmd.Parameters.AddWithValue("id",rows[i].Id);cmd.Parameters.AddWithValue("a",rows[i].AccountId);cmd.Parameters.AddWithValue("old",rows[i].StateJson);if(((DbCommand)(object)cmd).ExecuteNonQuery()!=1){tx.Rollback();return null;}}
   tx.Commit();return next;}catch(Exception e){_log.Write("DIAG special-party persistence rejected: "+e.Message);return null;}}
  lock(_gate){var indices=rows.Select(r=>_file.Characters.FindIndex(c=>c.Id==r.Id&&c.AccountId==r.AccountId&&c.StateJson==r.StateJson)).ToArray();if(indices.Any(i=>i<0))return null;
   string tmp=_filePath+".special-"+Guid.NewGuid().ToString("N")+".tmp";
   try{for(int i=0;i<rows.Length;i++)_file.Characters[indices[i]]=next[i];using(var f=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){JsonSerializer.Serialize(f,_file);f.Flush(true);}File.Move(tmp,_filePath,true);return next;}
   catch(Exception e){for(int i=0;i<rows.Length;i++)_file.Characters[indices[i]]=rows[i];try{File.Delete(tmp);}catch{} _log.Write("DIAG special-party save rolled back: "+e.Message);return null;}
  }
 }

}
