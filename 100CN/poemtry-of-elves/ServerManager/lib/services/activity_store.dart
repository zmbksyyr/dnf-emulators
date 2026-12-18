// 活动管理：服务端 ActivityControl 的开关（state\activities.json）。
// 每个活动一行：Id（ushort）、Name、Enabled、StartUtc/EndUtc（可空）。
// 服务端跑着时走 GM 管道 events-status / events-update（文件和内存一起改，
// 不用重启；客户端在下次拿角色列表时收到 noti 108 才看得到变化）。
// 服务端停着时直接读写 activities.json（下次启动时生效）。
// JSON 字段是 PascalCase（Revision / MasterEnabled / Events / Id / Name /
// Enabled / StartUtc / EndUtc），解析时两种大小写都认；发给 GM 的
// events-update 用 camelCase（revision / masterEnabled / changes / id /
// name / enabled），与服务端 GmApplication.Dispatch 的读取一致。
// 已知的活动（默认配置里的）：368 升级加速作战、389 与土罐携手、
// 427 奇迹缝纫机、601 像素勇士大创造、615 土罐的特别袖珍罐商店、
// 851 升级加速作战·任务奖励、2208 累计签到、2347 在线福利、
// 2365 骑士大竞猜、2370 赛丽亚的花篮、2483/2484 DNF优享礼遇特权、
// 2520 阿拉德探险记、2535 云上长安战未央、2552 冥域时空、
// 2557 飞空艇传说、2615 每周任务、2636 土罐的笔记本、
// 4171 命运抉择Ⅱ、4180 精灵战歌、4181 精灵宝戒、
// 4182 精灵传说·世界树、4188 精灵之森大冒险。
import 'dart:convert';
import 'dart:io';

/// 一个活动。
class ActivityEntry {
  final int id;
  final String name;
  final bool enabled;
  final String? startUtc;
  final String? endUtc;

  const ActivityEntry({
    required this.id,
    required this.name,
    required this.enabled,
    this.startUtc,
    this.endUtc,
  });

  ActivityEntry copyWith({bool? enabled}) => ActivityEntry(
        id: id,
        name: name,
        enabled: enabled ?? this.enabled,
        startUtc: startUtc,
        endUtc: endUtc,
      );

  /// 解析一行：PascalCase 和 camelCase 的键都认。
  factory ActivityEntry.fromJson(Map<String, dynamic> json) {
    return ActivityEntry(
      id: _asInt(json['Id'] ?? json['id']) ?? 0,
      name: (json['Name'] ?? json['name'])?.toString() ?? '',
      enabled: (json['Enabled'] ?? json['enabled']) == true,
      startUtc: _asString(json['StartUtc'] ?? json['startUtc']),
      endUtc: _asString(json['EndUtc'] ?? json['endUtc']),
    );
  }

  /// 写回 activities.json 用的 PascalCase 行。
  Map<String, dynamic> toFileJson() => {
        'Id': id,
        'Name': name,
        'Enabled': enabled,
        'StartUtc': startUtc,
        'EndUtc': endUtc,
      };

  /// 发给 GM events-update 的 change 行（camelCase；不带日期时服务端保留原值）。
  Map<String, dynamic> toChangeJson() => {
        'id': id,
        'name': name,
        'enabled': enabled,
      };

  static int? _asInt(Object? v) {
    if (v is num) return v.toInt();
    if (v is String) return int.tryParse(v);
    return null;
  }

  static String? _asString(Object? v) {
    if (v == null) return null;
    final s = v.toString();
    return s.isEmpty ? null : s;
  }
}

/// 一份活动快照（对应服务端 ActivityControl.Snapshot）。
class ActivitySnapshot {
  final int revision;
  final bool masterEnabled;
  final List<ActivityEntry> events;

  const ActivitySnapshot({
    required this.revision,
    required this.masterEnabled,
    required this.events,
  });

  factory ActivitySnapshot.fromJson(Map<String, dynamic> json) {
    final raw = json['Events'] ?? json['events'];
    final list = <ActivityEntry>[];
    if (raw is List) {
      for (final e in raw) {
        if (e is Map<String, dynamic>) list.add(ActivityEntry.fromJson(e));
      }
    }
    list.sort((a, b) => a.id.compareTo(b.id));
    return ActivitySnapshot(
      revision:
          ActivityEntry._asInt(json['Revision'] ?? json['revision']) ?? 0,
      masterEnabled:
          (json['MasterEnabled'] ?? json['masterEnabled']) == true,
      events: list,
    );
  }

  Map<String, dynamic> toFileJson() => {
        'Revision': revision,
        'MasterEnabled': masterEnabled,
        'Events': events.map((e) => e.toFileJson()).toList(),
      };
}

class ActivityStore {
  /// activities.json 的默认位置（FreshRoot 根目录下的 state\activities.json）。
  static String defaultPath(String freshRoot) {
    final sep = Platform.pathSeparator;
    final base = freshRoot.endsWith(sep) ? freshRoot : '$freshRoot$sep';
    return '${base}state${sep}activities.json';
  }

  /// 直接读 activities.json（服务端停着时用）。
  /// 返回 (error, snapshot)：error 非空表示读失败。
  static ({String? error, ActivitySnapshot? snapshot}) loadFromFile(
    String activitiesJsonPath,
  ) {
    try {
      final f = File(activitiesJsonPath);
      if (!f.existsSync()) {
        return (
          error: '找不到 activities.json：$activitiesJsonPath',
          snapshot: null,
        );
      }
      final doc = jsonDecode(f.readAsStringSync());
      if (doc is! Map<String, dynamic>) {
        return (error: 'activities.json 不是 JSON 对象。', snapshot: null);
      }
      return (error: null, snapshot: ActivitySnapshot.fromJson(doc));
    } catch (e) {
      return (error: '读 activities.json 失败：$e', snapshot: null);
    }
  }

  /// 直接写 activities.json（服务端停着时用）：版本号 +1。
  /// 先备份到同目录 activities.json.bak-yyyyMMdd-HHmmss 再写回。
  /// 返回 (ok, message)。
  static ({bool ok, String message}) saveToFile(
    String activitiesJsonPath,
    ActivitySnapshot snapshot,
  ) {
    try {
      final f = File(activitiesJsonPath);
      if (!f.existsSync()) {
        return (ok: false, message: '找不到 activities.json：$activitiesJsonPath');
      }
      final next = ActivitySnapshot(
        revision: snapshot.revision + 1,
        masterEnabled: snapshot.masterEnabled,
        events: snapshot.events,
      );
      final now = DateTime.now();
      final stamp =
          '${now.year.toString().padLeft(4, '0')}'
          '${now.month.toString().padLeft(2, '0')}'
          '${now.day.toString().padLeft(2, '0')}-'
          '${now.hour.toString().padLeft(2, '0')}'
          '${now.minute.toString().padLeft(2, '0')}'
          '${now.second.toString().padLeft(2, '0')}';
      final backupPath = '$activitiesJsonPath.bak-$stamp';
      try {
        f.copySync(backupPath);
      } catch (_) {
        return (ok: false, message: '备份 activities.json 失败，没改任何东西。');
      }
      f.writeAsStringSync(
        const JsonEncoder.withIndent('  ').convert(next.toFileJson()),
      );
      return (
        ok: true,
        message: '已保存（Revision ${snapshot.revision} → ${next.revision}）。'
            '原文件已备份到 $backupPath。',
      );
    } catch (e) {
      return (ok: false, message: '写 activities.json 失败：$e');
    }
  }
}
