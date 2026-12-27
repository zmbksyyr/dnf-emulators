using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
namespace FreshRoot;
// 副本掉落规则缓存：扫描 list/dungeon.lst 的 dgn [disable drop item]，按 PVF 指纹缓存到数据库。
public static class DungeonDropRules {
 private const int CacheSchemaVersion = 1;
 private sealed record Payload(uint[] NoDrop);
 private static Lazy<HashSet<uint>> Data = new(Build, true);
 private static string _lastBuildReport = "";
 public static string BuildReport => string.IsNullOrEmpty(_lastBuildReport) ? "pvf unavailable" : _lastBuildReport;
 public static bool IsNoDrop(uint dungeon) => Data.Value.Contains(dungeon);
 public static int Warmup() => Data.Value.Count;
 public static void ResetForTests() => Data = new Lazy<HashSet<uint>>(Build, true);
 private static HashSet<uint> Build() {
  Payload? payload = PvfModuleCache.LoadOrBuild<Payload>("dungeon-drop-rules", CacheSchemaVersion, BuildFromPvf);
  return payload == null ? new HashSet<uint>() : new HashSet<uint>(payload.NoDrop);
 }
 private static Payload? BuildFromPvf() {
  if (!PvfResources.Available || !PvfResources.TryGetList("list/dungeon.lst", out var list)) { _lastBuildReport = "pvf unavailable"; return null; }
  var ids = new List<uint>();
  foreach (var kv in list.OrderBy(x => x.Key)) {
   if (!PvfResources.TryRead(kv.Value, out string text)) continue;
   if (Regex.IsMatch(text, @"(?im)^\[disable drop item\]\s*$")) ids.Add(kv.Key);
  }
  _lastBuildReport = $"dungeons={list.Count} noDrop={ids.Count}";
  return new Payload(ids.ToArray());
 }
}
