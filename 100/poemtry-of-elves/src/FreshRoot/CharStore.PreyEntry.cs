using System;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
namespace FreshRoot;
public sealed partial class CharStore {
 // Prey-Isis raid (普雷·伊希斯) entry counting (kind 9).
 // Limits from the prey-flow report (17173 / juxia / allimg):
 //   daily entry 1, weekly entry 2. The entry cap IS the reward cap
 //   (at most 2 entries/week, so at most 2 flip rewards/week) — there is
 //   no separate weekly-clear counter (unlike Oculus' reward quota).
 // Week key: Prey refreshes Saturday 06:00 China time (PVF stackable text:
 //   卢芙松的圣者遗物礼盒和卢芙松的圣者遗物于每周六凌晨6点删除;
 //   17173: 普雷团本周六刷新). This is a Prey-specific Saturday week key
 //   (prey_week), separate from the server's shared Thursday week key
 //   (DungeonCountsWeek, S100 day 4) used by Oculus / Fiend War / Ozma.
 // Day key is the shared 06:00 China day (DungeonCountsDay).
 public static string PreyWeek(DateTimeOffset now) {
  var china = now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6);
  int daysSinceSaturday = ((int)china.DayOfWeek - 6 + 7) % 7;
  return china.Date.AddDays(-daysSinceSaturday).ToString("yyyyMMdd", CultureInfo.InvariantCulture);
 }
 // Prey ticket consume: item x1 (team 10308560 or guide 10309342).
 // Generic item consume, modeled on SpendWisdomStones (CharStore.Revival.cs).
 // Returns the saved row, or null when the character lacks the item or the
 // save lost the optimistic-concurrency race.
 public CharRow SpendPreyTicket(CharRow expected, long itemId, long count) {
  var inv = GetInventory(expected);
  if (inv.Where(i => i.ItemId == itemId).Sum(i => i.Count) < count) return null;
  long left = count;
  foreach (var item in inv.Where(i => i.ItemId == itemId).OrderBy(i => i.Slot).ToArray()) {
   var take = Math.Min(left, item.Count);
   inv.Remove(item);
   if (item.Count > take) inv.Add((item.Slot, item.ItemId, item.Count - take));
   left -= take;
   if (left == 0) break;
  }
  return CommitCharacterState(expected, WithInventory(expected.StateJson, inv));
 }
 // Prey raid entry: daily +1 (cap 1/day) and weekly +1 (cap 2/week).
 // Returns the saved row, or null when the save lost the race;
 // granted=false means the entry cap for this period is already used up.
 public CharRow RecordPreyEntry(CharRow expected, DateTimeOffset now, out bool granted) {
  granted = false;
  if (expected == null) return null;
  var plan = PlanPreyEntry(expected, now);
  if (plan == null) return expected;
  granted = true;
  return CommitCharacterState(expected, plan);
 }
 private string PlanPreyEntry(CharRow expected, DateTimeOffset now) {
  string state = NormalizeDungeonCountsState(expected.StateJson, now, out var counts);
  if (!UnlimitedEntries && (counts.PreyDaily >= PreyRun.DailyEntryCap || counts.PreyWeekly >= PreyRun.WeeklyEntryCap)) return null;
  var root = JsonNode.Parse(state)!.AsObject();
  if (!UnlimitedEntries) { root["prey_daily"] = counts.PreyDaily + 1; root["prey_weekly"] = counts.PreyWeekly + 1; }
  return root.ToJsonString();
 }
}
