// 副本次数管理：直接读写 store.json 里各角色 StateJson 的
// 洞察之眼 / 魔界大战 / 流放者山脉 / 黑鸦之境计数字段。
// 字段（与服务端 CharStore.DungeonCounts.cs 同款）存的是【已用次数】，
// 不是剩余次数：
//   dungeon_counts_day / dungeon_counts_week（yyyyMMdd，字符串）
//   oculus_daily / oculus_weekly / oculus_reward_weekly
//   fiend_daily / fiend_weekly
//   exile_daily / exile_weekly / exile_boss_reward_weekly
//   blackcrow_daily / blackcrow_weekly / blackcrow_reward_weekly /
//   blackcrow_final_daily / blackcrow_daily_522~525
// 上限（PVF）：洞察单人每日 1、每周 2、每周 Boss 奖励 1；
// 魔界大战每日 1、每周 1（入场上限即奖励上限）；
// 流放者山脉每日 1、每周 3、每周 Boss 奖励 2；
// 黑鸦之境每日入场、每周入场 3、每周奖励 2、最终奖励每日 1、
// 四个每日图（522~525）各 1。
// 所以“增加可用次数” = 把已用次数减掉（下限 0），不是加上。
// 2026-12-04 用户实测指出旧版写反了：已用 0 的魔界点“增加”后变已用 1，
// 直接满上限进不去了。本文件只保留底层 applyToAll（delta 直接加到
// 已用次数上，可正可负）；面向用户的“增加可用次数”走
// applyAvailableToAll（内部取反），消息里只说可用次数，不提已用。
// 注意：改 store.json 时服务端必须停着，否则服务端内存里的数据
// 会把改动覆盖掉（或写文件冲突）。调用方先用
// ServerProcess.findRunning() 检查，跑着就拒绝。
import 'dart:convert';
import 'dart:io';

/// 一个角色的副本次数（一行）。
class DungeonCountRow {
  final int characterId;
  final String accountId;
  final String name;
  final int level;
  final int oculusDaily;
  final int oculusWeekly;
  final int oculusRewardWeekly;
  final int fiendDaily;
  final int fiendWeekly;
  final int exileDaily;
  final int exileWeekly;
  final int exileBossRewardWeekly;
  final int blackCrowDaily;
  final int blackCrowWeekly;
  final int blackCrowRewardWeekly;
  final int blackCrowFinalDaily;
  final int blackCrowDaily522;
  final int blackCrowDaily523;
  final int blackCrowDaily524;
  final int blackCrowDaily525;
  final String dayKey;
  final String weekKey;

  const DungeonCountRow({
    required this.characterId,
    required this.accountId,
    required this.name,
    required this.level,
    required this.oculusDaily,
    required this.oculusWeekly,
    required this.oculusRewardWeekly,
    required this.fiendDaily,
    required this.fiendWeekly,
    required this.exileDaily,
    required this.exileWeekly,
    required this.exileBossRewardWeekly,
    required this.blackCrowDaily,
    required this.blackCrowWeekly,
    required this.blackCrowRewardWeekly,
    required this.blackCrowFinalDaily,
    required this.blackCrowDaily522,
    required this.blackCrowDaily523,
    required this.blackCrowDaily524,
    required this.blackCrowDaily525,
    required this.dayKey,
    required this.weekKey,
  });
}

/// 要加到某类计数上的量（全服操作时对每个角色都加同一份）。
/// 这里的量是加到【已用次数】上的：正数 = 已用变多（可用变少），
/// 负数 = 已用变少（可用变多），最终结果按 0 下限截断。
/// 面向用户的“增加可用次数”不要直接用这个，见 applyAvailableToAll。
class DungeonCountDelta {
  final int oculusDaily;
  final int oculusWeekly;
  final int oculusRewardWeekly;
  final int fiendDaily;
  final int fiendWeekly;
  final int exileDaily;
  final int exileWeekly;
  final int exileBossRewardWeekly;
  final int blackCrowDaily;
  final int blackCrowWeekly;
  final int blackCrowRewardWeekly;
  final int blackCrowFinalDaily;
  final int blackCrowDaily522;
  final int blackCrowDaily523;
  final int blackCrowDaily524;
  final int blackCrowDaily525;

  const DungeonCountDelta({
    this.oculusDaily = 0,
    this.oculusWeekly = 0,
    this.oculusRewardWeekly = 0,
    this.fiendDaily = 0,
    this.fiendWeekly = 0,
    this.exileDaily = 0,
    this.exileWeekly = 0,
    this.exileBossRewardWeekly = 0,
    this.blackCrowDaily = 0,
    this.blackCrowWeekly = 0,
    this.blackCrowRewardWeekly = 0,
    this.blackCrowFinalDaily = 0,
    this.blackCrowDaily522 = 0,
    this.blackCrowDaily523 = 0,
    this.blackCrowDaily524 = 0,
    this.blackCrowDaily525 = 0,
  });

  /// 取反：可用次数 +N = 已用次数 -N。
  DungeonCountDelta negated() => DungeonCountDelta(
        oculusDaily: -oculusDaily,
        oculusWeekly: -oculusWeekly,
        oculusRewardWeekly: -oculusRewardWeekly,
        fiendDaily: -fiendDaily,
        fiendWeekly: -fiendWeekly,
        exileDaily: -exileDaily,
        exileWeekly: -exileWeekly,
        exileBossRewardWeekly: -exileBossRewardWeekly,
        blackCrowDaily: -blackCrowDaily,
        blackCrowWeekly: -blackCrowWeekly,
        blackCrowRewardWeekly: -blackCrowRewardWeekly,
        blackCrowFinalDaily: -blackCrowFinalDaily,
        blackCrowDaily522: -blackCrowDaily522,
        blackCrowDaily523: -blackCrowDaily523,
        blackCrowDaily524: -blackCrowDaily524,
        blackCrowDaily525: -blackCrowDaily525,
      );

  bool get isZero =>
      oculusDaily == 0 &&
      oculusWeekly == 0 &&
      oculusRewardWeekly == 0 &&
      fiendDaily == 0 &&
      fiendWeekly == 0 &&
      exileDaily == 0 &&
      exileWeekly == 0 &&
      exileBossRewardWeekly == 0 &&
      blackCrowDaily == 0 &&
      blackCrowWeekly == 0 &&
      blackCrowRewardWeekly == 0 &&
      blackCrowFinalDaily == 0 &&
      blackCrowDaily522 == 0 &&
      blackCrowDaily523 == 0 &&
      blackCrowDaily524 == 0 &&
      blackCrowDaily525 == 0;

  @override
  String toString() {
    final parts = <String>[];
    if (oculusDaily != 0) parts.add('洞察每日 ${_signed(oculusDaily)}');
    if (oculusWeekly != 0) parts.add('洞察每周 ${_signed(oculusWeekly)}');
    if (oculusRewardWeekly != 0) {
      parts.add('洞察奖励每周 ${_signed(oculusRewardWeekly)}');
    }
    if (fiendDaily != 0) parts.add('魔界每日 ${_signed(fiendDaily)}');
    if (fiendWeekly != 0) parts.add('魔界每周 ${_signed(fiendWeekly)}');
    if (exileDaily != 0) parts.add('流放者每日 ${_signed(exileDaily)}');
    if (exileWeekly != 0) parts.add('流放者每周 ${_signed(exileWeekly)}');
    if (exileBossRewardWeekly != 0) {
      parts.add('流放者奖励每周 ${_signed(exileBossRewardWeekly)}');
    }
    if (blackCrowDaily != 0) parts.add('黑鸦每日 ${_signed(blackCrowDaily)}');
    if (blackCrowWeekly != 0) parts.add('黑鸦每周 ${_signed(blackCrowWeekly)}');
    if (blackCrowRewardWeekly != 0) {
      parts.add('黑鸦奖励每周 ${_signed(blackCrowRewardWeekly)}');
    }
    if (blackCrowFinalDaily != 0) {
      parts.add('黑鸦最终奖励每日 ${_signed(blackCrowFinalDaily)}');
    }
    if (blackCrowDaily522 != 0) {
      parts.add('黑鸦每日522 ${_signed(blackCrowDaily522)}');
    }
    if (blackCrowDaily523 != 0) {
      parts.add('黑鸦每日523 ${_signed(blackCrowDaily523)}');
    }
    if (blackCrowDaily524 != 0) {
      parts.add('黑鸦每日524 ${_signed(blackCrowDaily524)}');
    }
    if (blackCrowDaily525 != 0) {
      parts.add('黑鸦每日525 ${_signed(blackCrowDaily525)}');
    }
    return parts.join('、');
  }

  static String _signed(int n) => n > 0 ? '+$n' : '$n';
}

class DungeonCountsStore {
  /// 中国 06:00 日键（与服务端 FatigueDay 同款）。
  /// now 是本地时间；先转 UTC+8 再减 6 小时，取 yyyyMMdd。
  static String dayKey([DateTime? now]) {
    final n = (now ?? DateTime.now()).toUtc().add(const Duration(hours: 8));
    final d = n.subtract(const Duration(hours: 6));
    return _yyyymmdd(d);
  }

  /// 周四 06:00 中国时间周键（与服务端 DungeonCountsWeek 同款）。
  static String weekKey([DateTime? now]) {
    final n = (now ?? DateTime.now()).toUtc().add(const Duration(hours: 8));
    final d = n.subtract(const Duration(hours: 6));
    // DateTime.weekday：周一=1 … 周日=7；周四=4。
    final daysSinceThursday = (d.weekday - 4 + 7) % 7;
    final thursday = DateTime(d.year, d.month, d.day)
        .subtract(Duration(days: daysSinceThursday));
    return _yyyymmdd(thursday);
  }

  static String _yyyymmdd(DateTime d) =>
      '${d.year.toString().padLeft(4, '0')}'
      '${d.month.toString().padLeft(2, '0')}'
      '${d.day.toString().padLeft(2, '0')}';

  static int _readCount(Map<String, dynamic> root, String key) {
    final v = root[key];
    if (v is num) return v.toInt() < 0 ? 0 : v.toInt();
    return 0;
  }

  static String _readString(Map<String, dynamic> root, String key) {
    final v = root[key];
    if (v is String) return v;
    return '';
  }

  /// 读 store.json，返回各角色的次数（按当前日/周键在内存里做了重置归一，
  /// 与服务端 GetDungeonCounts 同款；不写回文件）。
  /// 返回 (error, rows)：error 非空表示读失败。
  static ({String? error, List<DungeonCountRow> rows}) load(
    String storeJsonPath,
  ) {
    try {
      final f = File(storeJsonPath);
      if (!f.existsSync()) {
        return (error: '找不到 store.json：$storeJsonPath', rows: []);
      }
      final doc = jsonDecode(f.readAsStringSync()) as Map<String, dynamic>;
      final chars = doc['Characters'];
      if (chars is! List) {
        return (error: 'store.json 里没有 Characters 列表。', rows: []);
      }
      final day = dayKey();
      final week = weekKey();
      final rows = <DungeonCountRow>[];
      for (final c in chars) {
        if (c is! Map<String, dynamic>) continue;
        final stateRaw = c['StateJson'];
        final state =
            stateRaw is String && stateRaw.isNotEmpty
                ? (jsonDecode(stateRaw) as Map<String, dynamic>)
                : <String, dynamic>{};
        var oculusDaily = _readCount(state, 'oculus_daily');
        var oculusWeekly = _readCount(state, 'oculus_weekly');
        var oculusReward = _readCount(state, 'oculus_reward_weekly');
        var fiendDaily = _readCount(state, 'fiend_daily');
        var fiendWeekly = _readCount(state, 'fiend_weekly');
        var exileDaily = _readCount(state, 'exile_daily');
        var exileWeekly = _readCount(state, 'exile_weekly');
        var exileBossReward = _readCount(state, 'exile_boss_reward_weekly');
        var blackCrowDaily = _readCount(state, 'blackcrow_daily');
        var blackCrowWeekly = _readCount(state, 'blackcrow_weekly');
        var blackCrowReward = _readCount(state, 'blackcrow_reward_weekly');
        var blackCrowFinal = _readCount(state, 'blackcrow_final_daily');
        var blackCrowDaily522 = _readCount(state, 'blackcrow_daily_522');
        var blackCrowDaily523 = _readCount(state, 'blackcrow_daily_523');
        var blackCrowDaily524 = _readCount(state, 'blackcrow_daily_524');
        var blackCrowDaily525 = _readCount(state, 'blackcrow_daily_525');
        // 日/周键变了就归零（只在内存里归零显示，不写回）。
        if (_readString(state, 'dungeon_counts_day') != day) {
          oculusDaily = 0;
          fiendDaily = 0;
          exileDaily = 0;
          blackCrowDaily = 0;
          blackCrowFinal = 0;
          blackCrowDaily522 = 0;
          blackCrowDaily523 = 0;
          blackCrowDaily524 = 0;
          blackCrowDaily525 = 0;
        }
        if (_readString(state, 'dungeon_counts_week') != week) {
          oculusWeekly = 0;
          oculusReward = 0;
          fiendWeekly = 0;
          exileWeekly = 0;
          exileBossReward = 0;
          blackCrowWeekly = 0;
          blackCrowReward = 0;
        }
        rows.add(
          DungeonCountRow(
            characterId: (c['Id'] as num?)?.toInt() ?? 0,
            accountId: c['AccountId']?.toString() ?? '',
            name: c['Name']?.toString() ?? '',
            level: (c['Level'] as num?)?.toInt() ?? 0,
            oculusDaily: oculusDaily,
            oculusWeekly: oculusWeekly,
            oculusRewardWeekly: oculusReward,
            fiendDaily: fiendDaily,
            fiendWeekly: fiendWeekly,
            exileDaily: exileDaily,
            exileWeekly: exileWeekly,
            exileBossRewardWeekly: exileBossReward,
            blackCrowDaily: blackCrowDaily,
            blackCrowWeekly: blackCrowWeekly,
            blackCrowRewardWeekly: blackCrowReward,
            blackCrowFinalDaily: blackCrowFinal,
            blackCrowDaily522: blackCrowDaily522,
            blackCrowDaily523: blackCrowDaily523,
            blackCrowDaily524: blackCrowDaily524,
            blackCrowDaily525: blackCrowDaily525,
            dayKey: day,
            weekKey: week,
          ),
        );
      }
      rows.sort((a, b) => a.characterId.compareTo(b.characterId));
      return (error: null, rows: rows);
    } catch (e) {
      return (error: '读 store.json 失败：$e', rows: []);
    }
  }

  /// 全服改已用次数：给每个角色的指定计数都加上 delta 的量（结果按 0 截断），
  /// 并把日/周键写成当前键。
  /// 先把 store.json 备份到同目录 store.json.bak-yyyyMMdd-HHmmss 再写回。
  /// 返回 (ok, message, changed)：ok=false 时什么都没改。
  /// 注意：delta 是加到【已用次数】上的。界面上的“增加可用次数”
  /// 不要调这个，调 applyAvailableToAll。
  static ({bool ok, String message, int changed}) applyToAll(
    String storeJsonPath,
    DungeonCountDelta delta, {
    bool backup = true,
  }) {
    if (delta.isZero) {
      return (ok: false, message: '增加量全是 0，没什么可改的。', changed: 0);
    }
    try {
      final f = File(storeJsonPath);
      if (!f.existsSync()) {
        return (ok: false, message: '找不到 store.json：$storeJsonPath', changed: 0);
      }
      final raw = f.readAsStringSync();
      final doc = jsonDecode(raw) as Map<String, dynamic>;
      final chars = doc['Characters'];
      if (chars is! List) {
        return (ok: false, message: 'store.json 里没有 Characters 列表。', changed: 0);
      }
      final day = dayKey();
      final week = weekKey();
      var changed = 0;
      for (final c in chars) {
        if (c is! Map<String, dynamic>) continue;
        final stateRaw = c['StateJson'];
        final state =
            stateRaw is String && stateRaw.isNotEmpty
                ? (jsonDecode(stateRaw) as Map<String, dynamic>)
                : <String, dynamic>{};
        // 先按当前日/周键归零（与服务端 Normalize 同款），再加量。
        var oculusDaily = _readCount(state, 'oculus_daily');
        var oculusWeekly = _readCount(state, 'oculus_weekly');
        var oculusReward = _readCount(state, 'oculus_reward_weekly');
        var fiendDaily = _readCount(state, 'fiend_daily');
        var fiendWeekly = _readCount(state, 'fiend_weekly');
        var exileDaily = _readCount(state, 'exile_daily');
        var exileWeekly = _readCount(state, 'exile_weekly');
        var exileBossReward = _readCount(state, 'exile_boss_reward_weekly');
        var blackCrowDaily = _readCount(state, 'blackcrow_daily');
        var blackCrowWeekly = _readCount(state, 'blackcrow_weekly');
        var blackCrowReward = _readCount(state, 'blackcrow_reward_weekly');
        var blackCrowFinal = _readCount(state, 'blackcrow_final_daily');
        var blackCrowDaily522 = _readCount(state, 'blackcrow_daily_522');
        var blackCrowDaily523 = _readCount(state, 'blackcrow_daily_523');
        var blackCrowDaily524 = _readCount(state, 'blackcrow_daily_524');
        var blackCrowDaily525 = _readCount(state, 'blackcrow_daily_525');
        if (_readString(state, 'dungeon_counts_day') != day) {
          oculusDaily = 0;
          fiendDaily = 0;
          exileDaily = 0;
          blackCrowDaily = 0;
          blackCrowFinal = 0;
          blackCrowDaily522 = 0;
          blackCrowDaily523 = 0;
          blackCrowDaily524 = 0;
          blackCrowDaily525 = 0;
        }
        if (_readString(state, 'dungeon_counts_week') != week) {
          oculusWeekly = 0;
          oculusReward = 0;
          fiendWeekly = 0;
          exileWeekly = 0;
          exileBossReward = 0;
          blackCrowWeekly = 0;
          blackCrowReward = 0;
        }
        state['dungeon_counts_day'] = day;
        state['dungeon_counts_week'] = week;
        state['oculus_daily'] =
            (oculusDaily + delta.oculusDaily).clamp(0, 1 << 30);
        state['oculus_weekly'] =
            (oculusWeekly + delta.oculusWeekly).clamp(0, 1 << 30);
        state['oculus_reward_weekly'] =
            (oculusReward + delta.oculusRewardWeekly).clamp(0, 1 << 30);
        state['fiend_daily'] =
            (fiendDaily + delta.fiendDaily).clamp(0, 1 << 30);
        state['fiend_weekly'] =
            (fiendWeekly + delta.fiendWeekly).clamp(0, 1 << 30);
        state['exile_daily'] =
            (exileDaily + delta.exileDaily).clamp(0, 1 << 30);
        state['exile_weekly'] =
            (exileWeekly + delta.exileWeekly).clamp(0, 1 << 30);
        state['exile_boss_reward_weekly'] =
            (exileBossReward + delta.exileBossRewardWeekly).clamp(0, 1 << 30);
        state['blackcrow_daily'] =
            (blackCrowDaily + delta.blackCrowDaily).clamp(0, 1 << 30);
        state['blackcrow_weekly'] =
            (blackCrowWeekly + delta.blackCrowWeekly).clamp(0, 1 << 30);
        state['blackcrow_reward_weekly'] =
            (blackCrowReward + delta.blackCrowRewardWeekly).clamp(0, 1 << 30);
        state['blackcrow_final_daily'] =
            (blackCrowFinal + delta.blackCrowFinalDaily).clamp(0, 1 << 30);
        state['blackcrow_daily_522'] =
            (blackCrowDaily522 + delta.blackCrowDaily522).clamp(0, 1 << 30);
        state['blackcrow_daily_523'] =
            (blackCrowDaily523 + delta.blackCrowDaily523).clamp(0, 1 << 30);
        state['blackcrow_daily_524'] =
            (blackCrowDaily524 + delta.blackCrowDaily524).clamp(0, 1 << 30);
        state['blackcrow_daily_525'] =
            (blackCrowDaily525 + delta.blackCrowDaily525).clamp(0, 1 << 30);
        c['StateJson'] = jsonEncode(state);
        changed++;
      }
      if (changed == 0) {
        return (ok: false, message: 'store.json 里一个角色都没有。', changed: 0);
      }
      // 备份再写回（backup=false 时不备份，直接写回）。
      if (!backup) {
        f.writeAsStringSync(jsonEncode(doc));
        return (
          ok: true,
          message: '已给 $changed 个角色${delta.toString()}（已用次数）。',
          changed: changed,
        );
      }
      final now = DateTime.now();
      final stamp =
          '${now.year.toString().padLeft(4, '0')}'
          '${now.month.toString().padLeft(2, '0')}'
          '${now.day.toString().padLeft(2, '0')}-'
          '${now.hour.toString().padLeft(2, '0')}'
          '${now.minute.toString().padLeft(2, '0')}'
          '${now.second.toString().padLeft(2, '0')}';
      final backupPath = '$storeJsonPath.bak-$stamp';
      try {
        f.copySync(backupPath);
      } catch (_) {
        // 备份失败不写回，宁可不动。
        return (ok: false, message: '备份 store.json 失败，没改任何东西。', changed: 0);
      }
      f.writeAsStringSync(jsonEncode(doc));
      return (
        ok: true,
        message: '已给 $changed 个角色${delta.toString()}（已用次数）。'
            '原文件已备份到 $backupPath。',
        changed: changed,
      );
    } catch (e) {
      return (ok: false, message: '写 store.json 失败：$e', changed: 0);
    }
  }

  /// 全服增加【可用次数】：available 里填要加的可用次数（正数），
  /// 内部把已用次数减掉同样数值（下限 0）。
  /// 例：魔界每日上限 1，已用 1（进不去了）→ 可用 +1 → 已用变 0，又能进了；
  /// 已用 0 时再加可用次数，已用仍是 0（不能小于 0）。
  /// 消息里只说可用次数，不提已用，避免和 activities.json 的
  /// “已保存（Revision N → N+1）”混淆；消息里明确写 store.json。
  static ({bool ok, String message, int changed}) applyAvailableToAll(
    String storeJsonPath,
    DungeonCountDelta available,
  ) {
    if (available.isZero) {
      return (ok: false, message: '增加量全是 0，没什么可改的。', changed: 0);
    }
    final r = applyToAll(storeJsonPath, available.negated());
    if (!r.ok) return r;
    // applyToAll 的消息是按已用次数写的，换成可用次数的说法。
    final backupNote = r.message.contains('原文件已备份到')
        ? '原文件已备份到 ${r.message.split('原文件已备份到 ').last}'
        : '';
    return (
      ok: true,
      message: '已给 ${r.changed} 个角色增加可用次数：${available.toString()}'
          '（store.json 的已用次数已减掉同样数值，下限 0）。$backupNote',
      changed: r.changed,
    );
  }

  /// 全服清零【入场次数】：只清 oculus_daily / oculus_weekly /
  /// fiend_daily / fiend_weekly / exile_daily / exile_weekly /
  /// blackcrow_daily / blackcrow_weekly / blackcrow_daily_522~525，
  /// 奖励领取计数（oculus_reward_weekly / exile_boss_reward_weekly /
  /// blackcrow_reward_weekly / blackcrow_final_daily）
  /// 不动。以前单个“全服清零”会把奖励也清掉（用户 2026-12-04 指出），
  /// 现在分开，恢复入场资格不用再搭上奖励。
  static ({bool ok, String message, int changed}) clearEntryToAll(
    String storeJsonPath,
  ) {
    final r = applyToAll(
      storeJsonPath,
      const DungeonCountDelta(
        oculusDaily: -1000000,
        oculusWeekly: -1000000,
        fiendDaily: -1000000,
        fiendWeekly: -1000000,
        exileDaily: -1000000,
        exileWeekly: -1000000,
        blackCrowDaily: -1000000,
        blackCrowWeekly: -1000000,
        blackCrowDaily522: -1000000,
        blackCrowDaily523: -1000000,
        blackCrowDaily524: -1000000,
        blackCrowDaily525: -1000000,
      ),
    );
    if (!r.ok) return r;
    final backupNote = r.message.contains('原文件已备份到')
        ? '原文件已备份到 ${r.message.split('原文件已备份到 ').last}'
        : '';
    return (
      ok: true,
      message: '已把 ${r.changed} 个角色的入场次数清零'
          '（洞察每日/每周、魔界每日/每周、流放者每日/每周、黑鸦每日/每周/每日522~525；store.json 的奖励领取计数没动）。$backupNote',
      changed: r.changed,
    );
  }

  /// 全服统一重置：入场次数和奖励领取次数全部清零
  /// （洞察、魔界、流放者山脉、黑鸦之境的每日/每周/奖励计数一起清）。
  static ({bool ok, String message, int changed}) clearAllToAll(
    String storeJsonPath,
  ) {
    final r = applyToAll(
      storeJsonPath,
      const DungeonCountDelta(
        oculusDaily: -1000000,
        oculusWeekly: -1000000,
        oculusRewardWeekly: -1000000,
        fiendDaily: -1000000,
        fiendWeekly: -1000000,
        exileDaily: -1000000,
        exileWeekly: -1000000,
        exileBossRewardWeekly: -1000000,
        blackCrowDaily: -1000000,
        blackCrowWeekly: -1000000,
        blackCrowRewardWeekly: -1000000,
        blackCrowFinalDaily: -1000000,
        blackCrowDaily522: -1000000,
        blackCrowDaily523: -1000000,
        blackCrowDaily524: -1000000,
        blackCrowDaily525: -1000000,
      ),
      backup: false,
    );
    if (!r.ok) return r;
    return (
      ok: true,
      message: '已把 ${r.changed} 个角色的全部副本次数重置'
          '（洞察、魔界、流放者山脉、黑鸦之境的入场和奖励领取计数都清零）。',
      changed: r.changed,
    );
  }

  /// 全服清零【奖励领取次数】：只清 oculus_reward_weekly（洞察每周 Boss 奖励）、
  /// exile_boss_reward_weekly（流放者每周 Boss 奖励）、
  /// blackcrow_reward_weekly（黑鸦每周奖励）和
  /// blackcrow_final_daily（黑鸦最终奖励每日），入场次数不动。
  static ({bool ok, String message, int changed}) clearRewardToAll(
    String storeJsonPath,
  ) {
    final r = applyToAll(
      storeJsonPath,
      const DungeonCountDelta(
        oculusRewardWeekly: -1000000,
        exileBossRewardWeekly: -1000000,
        blackCrowRewardWeekly: -1000000,
        blackCrowFinalDaily: -1000000,
      ),
    );
    if (!r.ok) return r;
    final backupNote = r.message.contains('原文件已备份到')
        ? '原文件已备份到 ${r.message.split('原文件已备份到 ').last}'
        : '';
    return (
      ok: true,
      message: '已把 ${r.changed} 个角色的洞察、流放者和黑鸦奖励领取次数清零'
          '（store.json 的入场次数没动）。$backupNote',
      changed: r.changed,
    );
  }
}
