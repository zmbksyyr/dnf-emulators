// GmWeb 生成的物品/任务索引（items.json / quests.json）的读取与搜索。
// 本程序不带 PvfLib、不自己解析 PVF：索引没有就提示用户先用 GmWeb 生成。
// 索引有两种格式，都要认（2026-12-04 适配本地时核实）：
// (a) live 格式（GmWeb bin 下正在用的）：顶层对象
//     {"pvfPath":...,"count":N,"items":[{id,name,kind},...]}，属性名小写；
// (b) raw 导出格式：顶层数组 [{"Id":...,"Type":"`[odd]` 16",
//     "Path":"equipment/...","Name":"<3::...>"}]，没有 Kind 字段，
//     名字是字符串池占位符。Kind 为空时按 Path/Type 推导。
// 与 WinForms 版 ItemIndex 同款逻辑。
import 'dart:convert';
import 'dart:io';
import 'dart:isolate';

import 'app_config.dart';

class ItemEntry {
  final int id;
  final String name;
  final String kind;

  /// raw 导出格式才有：PVF 类型，如 "`[odd]` 16"（辟邪玉）。
  final String type;

  /// raw 导出格式才有：PVF 路径，如 "equipment/character/common/odd/chn_400410174.equ"。
  final String path;

  const ItemEntry({
    required this.id,
    required this.name,
    required this.kind,
    this.type = '',
    this.path = '',
  });

  factory ItemEntry.fromJson(Map<String, dynamic> json) {
    final lower = <String, dynamic>{};
    for (final e in json.entries) {
      lower[e.key.toLowerCase()] = e.value;
    }
    return ItemEntry(
      id: _asInt(lower['id']) ?? 0,
      name: lower['name']?.toString() ?? '',
      kind: lower['kind']?.toString() ?? '',
      type: lower['type']?.toString() ?? '',
      path: lower['path']?.toString() ?? '',
    );
  }

  ItemEntry withKind(String k) =>
      ItemEntry(id: id, name: name, kind: k, type: type, path: path);
}

class QuestEntry {
  final int id;
  final String name;
  final String type;
  final String grade;

  const QuestEntry({
    required this.id,
    required this.name,
    this.type = '',
    this.grade = '',
  });

  factory QuestEntry.fromJson(Map<String, dynamic> json) {
    final lower = <String, dynamic>{};
    for (final e in json.entries) {
      lower[e.key.toLowerCase()] = e.value;
    }
    return QuestEntry(
      id: _asInt(lower['id']) ?? 0,
      name: lower['name']?.toString() ?? '',
      type: lower['type']?.toString() ?? '',
      grade: lower['grade']?.toString() ?? '',
    );
  }
}

int? _asInt(Object? v) {
  if (v is int) return v;
  if (v is num) return v.toInt();
  if (v is String) return int.tryParse(v);
  return null;
}

// ---- 辟邪玉（2026-12-04 Codex 适配，JadeInventory.cs） ----
// 服务端认的 4 个真史诗辟邪玉（JadeInventory.IsJade，同款；不要自行扩——
// 400410172 神器辟邪玉 / 400410173 传说辟邪玉 / 玉荣系列不在服务端 IsJade 里）。
const List<int> jadeIds = [400410174, 400410181, 400410194, 400410198];

bool isJade(int itemId) => jadeIds.contains(itemId);

/// 展示名：辟邪玉在 strings.json 里 4 个都解析为“史诗辟邪玉”
/// （raw 导出格式里名字是占位符 <3::chn_name_400410174>，直接显示没法看）。
String displayItemName(ItemEntry it) => isJade(it.id) ? '史诗辟邪玉' : it.name;

/// Kind 推导（raw 导出格式没有 Kind 字段时用；live 格式自带 Kind，不走这里）。
/// 按 Path 优先、Type 兜底：/avatar/ 是皮肤（时装 .equ 在 equipment/.../avatar/ 下，
/// 必须先于 equipment/ 判断）；equipment/ 是装备；creature 是宠物；
/// stackable/ 或 [material]/[consumable] 是堆叠类（材料/消耗品）。
String deriveKind(ItemEntry it) {
  final path = it.path;
  final type = it.type;
  if (path.toLowerCase().contains('/avatar/') ||
      type.toLowerCase().contains('avatar')) {
    return 'skin';
  }
  if (path.toLowerCase().startsWith('equipment/')) return 'equipment';
  if (path.toLowerCase().contains('creature') ||
      type.toLowerCase().contains('creature')) {
    return 'creature';
  }
  final pl = path.toLowerCase();
  final tl = type.toLowerCase();
  if (pl.startsWith('stackable/') ||
      pl.startsWith('consumable/') ||
      pl.startsWith('material/') ||
      tl.contains('[material]') ||
      tl.contains('[consumable]') ||
      tl.contains('[stackable]')) {
    return 'stackable';
  }
  return '';
}

class IndexStatus {
  final bool itemsExists;
  final int itemsCount;
  final DateTime? itemsTime;
  final bool questsExists;
  final int questsCount;
  final DateTime? questsTime;
  final bool stringsExists;
  final int stringsCount;

  const IndexStatus({
    this.itemsExists = false,
    this.itemsCount = 0,
    this.itemsTime,
    this.questsExists = false,
    this.questsCount = 0,
    this.questsTime,
    this.stringsExists = false,
    this.stringsCount = 0,
  });
}

IndexStatus getIndexStatus(AppConfig cfg) {
  var itemsExists = false;
  var itemsCount = 0;
  DateTime? itemsTime;
  var questsExists = false;
  var questsCount = 0;
  DateTime? questsTime;
  var stringsExists = false;
  var stringsCount = 0;
  try {
    final itemsFile = File(cfg.itemsIndexPath);
    if (itemsFile.existsSync()) {
      itemsExists = true;
      itemsTime = itemsFile.lastModifiedSync();
      itemsCount = loadItems(cfg).length;
    }
    final questsFile = File(cfg.questsIndexPath);
    if (questsFile.existsSync()) {
      questsExists = true;
      questsTime = questsFile.lastModifiedSync();
      questsCount = loadQuests(cfg).length;
    }
    final stringsFile = File(cfg.stringsIndexPath);
    if (stringsFile.existsSync()) {
      stringsExists = true;
      final d =
          jsonDecode(stringsFile.readAsStringSync()) as Map<String, dynamic>;
      stringsCount = d.length;
    }
  } catch (_) {
    // 读坏了就按没有算。
  }
  return IndexStatus(
    itemsExists: itemsExists,
    itemsCount: itemsCount,
    itemsTime: itemsTime,
    questsExists: questsExists,
    questsCount: questsCount,
    questsTime: questsTime,
    stringsExists: stringsExists,
    stringsCount: stringsCount,
  );
}

/// 读一个索引文件：顶层数组直接读；顶层对象读里面的 items/quests 数组（live 格式）。
/// 属性名大小写不敏感（live 格式是小写 id/name/kind）。读坏了返回空列表。
List<T> _loadIndex<T>(
  String path,
  String arrayProperty,
  T Function(Map<String, dynamic>) fromJson,
) {
  try {
    final f = File(path);
    if (!f.existsSync()) return [];
    final text = f.readAsStringSync();
    final root = jsonDecode(text);
    if (root is List) {
      return root
          .whereType<Map<String, dynamic>>()
          .map(fromJson)
          .toList();
    }
    if (root is Map<String, dynamic>) {
      final arr = root[arrayProperty];
      if (arr is List) {
        return arr
            .whereType<Map<String, dynamic>>()
            .map(fromJson)
            .toList();
      }
    }
    return [];
  } catch (_) {
    return [];
  }
}

// ---- 性能（2026-12-04 拍卖行滚动卡死修复） ----
// 之前每行挂单显示名字时都线性扫 304,143 件（_listingName），滚动一帧要扫
// 好几次；分类过滤每次重建 Set 也要全量扫一遍。
// 改成一次建好索引，之后全是 O(1) 查。

/// 按 id 建索引：O(1) 查物品（拍卖行每行显示名字时用）。
Map<int, ItemEntry> buildItemsById(List<ItemEntry> items) {
  final m = <int, ItemEntry>{};
  for (final it in items) {
    m.putIfAbsent(it.id, () => it);
  }
  return m;
}

/// 按 kind 建索引：分类过滤时直接取 id 集合，不用每次全量扫 304,143 件重建 Set。
Map<String, Set<int>> buildIdsByKind(List<ItemEntry> items) {
  final m = <String, Set<int>>{};
  for (final it in items) {
    (m[it.kind] ??= <int>{}).add(it.id);
  }
  return m;
}

/// 后台解析入口（Isolate.run 用）：读文件 + 解析，返回物品列表。
/// 在新 Isolate 里跑，只能用传进来的 path，不能碰 UI 状态。
/// 之前 initState 里同步解析 27MB / 304,143 件，UI 线程堵约 1 秒。
List<ItemEntry> parseItemsFile(String path) {
  final items = _loadIndex<ItemEntry>(path, 'items', ItemEntry.fromJson);
  return items
      .map((it) => it.kind.isEmpty ? it.withKind(deriveKind(it)) : it)
      .toList();
}

/// 异步读物品索引：解析放后台 Isolate，UI 线程只等结果。
Future<List<ItemEntry>> loadItemsAsync(AppConfig cfg) =>
    Isolate.run(() => parseItemsFile(cfg.itemsIndexPath));

List<ItemEntry> loadItems(AppConfig cfg) {
  final items = _loadIndex<ItemEntry>(
    cfg.itemsIndexPath,
    'items',
    ItemEntry.fromJson,
  );
  return items
      .map((it) => it.kind.isEmpty ? it.withKind(deriveKind(it)) : it)
      .toList();
}

List<QuestEntry> loadQuests(AppConfig cfg) =>
    _loadIndex<QuestEntry>(cfg.questsIndexPath, 'quests', QuestEntry.fromJson);

/// 物品搜索：关键词可为名字或编号（容错 itemId=3051 / id:3051 / 纯数字）；
/// kind 为 "" 时不过滤。
/// 辟邪玉：索引里 4 个真史诗辟邪玉的名字都是“史诗辟邪玉”，搜“辟邪玉”/“jade”时
/// 把 4 个都带上（raw 导出格式里它们的名字还是占位符，按名字搜不到）。
List<ItemEntry> searchItems(
  List<ItemEntry> all,
  String keyword,
  String kind, {
  int limit = 50,
}) {
  final kw = keyword.trim();
  var q = all.where((i) => kind.isEmpty || i.kind == kind);
  if (kw.isNotEmpty) {
    final k = kw
        .replaceAll(RegExp('itemId=', caseSensitive: false), '')
        .replaceAll(RegExp('id:', caseSensitive: false), '')
        .trim();
    final jadeWord = kw.contains('辟邪玉') ||
        kw.contains('辟邪') ||
        kw.toLowerCase().contains('jade');
    final id = int.tryParse(k);
    if (id != null) {
      q = q.where((i) => i.id == id || i.name.contains(kw));
    } else {
      q = q.where(
        (i) =>
            i.name.contains(kw) ||
            displayItemName(i).contains(kw) ||
            (jadeWord && isJade(i.id)),
      );
    }
  }
  return q.take(limit).toList();
}

List<QuestEntry> searchQuests(
  List<QuestEntry> all,
  String keyword, {
  int limit = 50,
}) {
  final kw = keyword.trim();
  var q = all;
  if (kw.isNotEmpty) {
    final id = int.tryParse(kw);
    if (id != null) {
      q = q.where((x) => x.id == id || x.name.contains(kw)).toList();
    } else {
      q = q.where((x) => x.name.contains(kw)).toList();
    }
  }
  return q.take(limit).toList();
}

/// 任务分类判定（GmWeb 前后端同款，名字优先于等级）。
String questCategory(QuestEntry q) {
  if (q.name.contains('觉醒')) return '觉醒';
  if (q.name.contains('分解师') ||
      q.name.contains('附魔师') ||
      q.name.contains('炼金术师') ||
      q.name.contains('控偶师') ||
      q.name.contains('副职业')) {
    return '副职业';
  }
  if (q.grade == 'epic') return '主线';
  if (q.grade.isNotEmpty) return '支线';
  return '其他';
}
