// 活动管理：GM 工具里的一个子标签（替代原来已坏的“副本次数”子标签）。
// 开关服务端的活动（state\activities.json，如 427 奇迹缝纫机、2520 阿拉德探险记）。
// 服务端跑着时走 GM 管道 events-status / events-update（文件和内存一起改，
// 不用重启；客户端在下次拿角色列表时收到 noti 108 才看得到变化）。
// 服务端停着时直接读写 activities.json（下次启动时生效）。
// 注意：这里只管活动的开关；活动本身的功能（比如缝纫机制作）
// 要看服务端有没有对应的处理代码，开了开关不等于功能就能用。
// 本页没有自己的滚动，由外层 GM 标签页的 _tabScroll 负责滚动。
import 'package:flutter/material.dart';

import '../services/activity_store.dart';
import '../services/app_config.dart';
import '../services/gm_client.dart';
import '../services/server_process.dart';
import '../theme.dart';
import 'widgets.dart';

class ActivityPage extends StatefulWidget {
  final AppConfig cfg;
  final void Function(String message) onOpLog;

  const ActivityPage({super.key, required this.cfg, required this.onOpLog});

  @override
  State<ActivityPage> createState() => _ActivityPageState();
}

class _ActivityPageState extends State<ActivityPage> {
  late final GmClient _gm;
  bool _loading = false;
  bool _busy = false;
  bool _serverRunning = false;
  bool _statusChecked = false;
  String _loadError = '';
  String _source = '';

  ActivitySnapshot? _snapshot;
  // 当前编辑态：id -> enabled（只含改过的行才算 dirty）。
  final Map<int, bool> _edited = {};
  bool _masterEdited = false;
  bool _masterValue = false;

  String get _activitiesPath =>
      ActivityStore.defaultPath(widget.cfg.freshRoot);

  @override
  void initState() {
    super.initState();
    _gm = GmClient(widget.cfg.storeJsonPath);
    _refresh();
  }

  Future<void> _refresh() async {
    setState(() {
      _loading = true;
      _loadError = '';
      _edited.clear();
      _masterEdited = false;
    });
    final running = await ServerProcess.findRunning();
    var pipeOk = false;
    if (running != null) {
      pipeOk = await _gm.isServerRunning();
    }
    if (!mounted) return;
    if (running != null && pipeOk) {
      // 服务端在跑：走 GM 管道读（内存里的最新状态）。
      final r = await _gm.eventsStatus();
      if (!mounted) return;
      setState(() {
        _loading = false;
        _serverRunning = true;
        _statusChecked = true;
        _source = 'GM 管道（服务端运行中，改完立即生效）';
        if (!r.success || r.data is! Map<String, dynamic>) {
          _loadError = '读活动列表失败：${r.error}';
          _snapshot = null;
        } else {
          _snapshot = ActivitySnapshot.fromJson(
            r.data as Map<String, dynamic>,
          );
          _masterValue = _snapshot!.masterEnabled;
        }
      });
    } else {
      // 服务端没跑（或管道连不上）：直接读文件。
      final loaded = ActivityStore.loadFromFile(_activitiesPath);
      if (!mounted) return;
      setState(() {
        _loading = false;
        _serverRunning = false;
        _statusChecked = true;
        _source = running != null
            ? 'activities.json（服务端在跑但 GM 管道连不上，改文件需重启生效）'
            : 'activities.json（服务端已停止，改完下次启动生效）';
        if (loaded.error != null) {
          _loadError = loaded.error!;
          _snapshot = null;
        } else {
          _snapshot = loaded.snapshot;
          _masterValue = _snapshot!.masterEnabled;
        }
      });
    }
  }

  bool get _dirty =>
      _edited.isNotEmpty || _masterEdited;

  bool _effectiveEnabled(ActivityEntry e) =>
      _edited.containsKey(e.id) ? _edited[e.id]! : e.enabled;

  bool get _effectiveMaster =>
      _masterEdited ? _masterValue : (_snapshot?.masterEnabled ?? false);

  // 合金战士成长活动 = 升级加速作战 368 + 任务奖励 851，一个开关同时管两个。
  static const _alloyIds = [368, 851];

  ActivityEntry? _entryById(int id) {
    for (final e in _snapshot?.events ?? const <ActivityEntry>[]) {
      if (e.id == id) return e;
    }
    return null;
  }

  bool get _alloyPresent => _alloyIds.every((id) => _entryById(id) != null);

  bool get _alloyOn =>
      _alloyPresent &&
      _alloyIds.every((id) => _effectiveEnabled(_entryById(id)!));

  bool get _alloyMixed =>
      _alloyPresent &&
      !_alloyOn &&
      _alloyIds.any((id) => _effectiveEnabled(_entryById(id)!));

  void _setAlloy(bool v) {
    setState(() {
      for (final id in _alloyIds) {
        final e = _entryById(id);
        if (e == null) continue;
        if (v == e.enabled) {
          _edited.remove(id);
        } else {
          _edited[id] = v;
        }
      }
    });
  }

  Future<void> _apply() async {
    if (_busy || _snapshot == null || !_dirty) return;
    final snap = _snapshot!;
    final changed = snap.events
        .where((e) => _edited.containsKey(e.id))
        .map((e) => e.copyWith(enabled: _edited[e.id]!))
        .toList();
    final master = _effectiveMaster;
    final summary = [
      if (_masterEdited) '总开关 → ${master ? '开' : '关'}',
      for (final e in changed) '${e.name}（${e.id}）→ ${e.enabled ? '开' : '关'}',
    ].join('、');
    final ok = await confirmDialog(
      context,
      '确定要应用这些改动吗？\n$summary\n'
      '（客户端在下次回角色选择界面、拿角色列表时收到 noti 108 才看得到。）',
    );
    if (!ok || !mounted) return;
    setState(() => _busy = true);
    if (_serverRunning) {
      // 走 GM 管道：只发改过的行。
      final r = await _gm.eventsUpdate(
        revision: snap.revision,
        masterEnabled: master,
        changes: changed.map((e) => e.toChangeJson()).toList(),
      );
      widget.onOpLog(
        r.success ? '活动已更新。' : '活动更新失败：${r.error}',
      );
      if (!mounted) return;
      setState(() => _busy = false);
      if (!r.success) {
        await showMessage(context, '活动更新失败：${r.error}\n（可能是版本号变了，点“刷新”重读再改。）');
        await _refresh();
        return;
      }
      await _refresh();
      if (!mounted) return;
      await showMessage(context, '活动已更新。回角色选择界面重进，客户端就能看到。');
    } else {
      // 服务端停着：直接写文件（版本号 +1）。
      final next = ActivitySnapshot(
        revision: snap.revision,
        masterEnabled: master,
        events: snap.events
            .map(
              (e) => _edited.containsKey(e.id)
                  ? e.copyWith(enabled: _edited[e.id]!)
                  : e,
            )
            .toList(),
      );
      final r = ActivityStore.saveToFile(_activitiesPath, next);
      widget.onOpLog(r.message);
      if (!mounted) return;
      setState(() => _busy = false);
      await _refresh();
      if (!mounted) return;
      await showMessage(
        context,
        r.ok ? '${r.message}\n下次启动服务端后生效。' : r.message,
      );
    }
  }

  @override
  Widget build(BuildContext context) {
    return Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: [
        _buildStatusCard(),
        const SizedBox(height: 12),
        _buildListCard(),
      ],
    );
  }

  Widget _buildStatusCard() {
    return AppCard(
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          const SectionTitle('活动管理'),
          const SizedBox(height: 8),
          if (!_statusChecked)
            const HintText('正在检测服务端状态…')
          else
            Text(
              _source,
              style: TextStyle(
                color: _serverRunning ? AppColors.success : AppColors.muted,
                fontWeight: FontWeight.bold,
              ),
            ),
          const SizedBox(height: 8),
          const HintText(
            '改完回角色选择界面重进，客户端在拿角色列表时收到 noti 108 才看得到。'
            '这里只管活动的开关；活动本身的功能（比如缝纫机制作）要看服务端有没有对应的处理代码，开了开关不等于功能就能用。',
          ),
          const SizedBox(height: 12),
          Row(
            children: [
              const Text('总开关：'),
              Switch(
                value: _effectiveMaster,
                onChanged: (_snapshot == null || _busy)
                    ? null
                    : (v) => setState(() {
                          _masterValue = v;
                          _masterEdited =
                              v != (_snapshot?.masterEnabled ?? false);
                        }),
              ),
              Text(_effectiveMaster ? '开' : '关'),
              const Spacer(),
              SecondaryButton('刷新', onPressed: _loading ? null : _refresh),
              const SizedBox(width: 8),
              PrimaryButton(
                '保存改动',
                onPressed: (_dirty && !_busy) ? _apply : null,
              ),
            ],
          ),
          const SizedBox(height: 8),
            Row(
              children: [
                const Text('合金战士成长活动：'),
                Switch(
                  value: _alloyOn,
                  onChanged: (_snapshot == null || _busy || !_alloyPresent)
                      ? null
                      : _setAlloy,
                ),
                Text(
                  !_alloyPresent
                      ? '活动列表里没有 368/851'
                      : _alloyMixed
                          ? '368/851 状态不一致，拨一下统一开关'
                          : _alloyOn
                              ? '开（升级加速作战 368 + 任务奖励 851）'
                              : '关（升级加速作战 368 + 任务奖励 851）',
                ),
              ],
            ),
        ],
      ),
    );
  }

  Widget _buildListCard() {
    return AppCard(
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Row(
            children: [
              const SectionTitle('活动列表'),
              if (_snapshot != null) ...[
                const SizedBox(width: 12),
                HintText('Revision ${_snapshot!.revision}　共 ${_snapshot!.events.length} 个'),
              ],
            ],
          ),
          const SizedBox(height: 12),
          if (_loadError.isNotEmpty)
            Text(_loadError, style: const TextStyle(color: AppColors.danger))
          else if (_loading)
            const HintText('读取中…')
          else if (_snapshot == null || _snapshot!.events.isEmpty)
            const HintText('没有活动。')
          else
            Table(
              columnWidths: const {
                0: FlexColumnWidth(1),
                1: FlexColumnWidth(3.2),
                2: FlexColumnWidth(1),
              },
              border: TableBorder.all(color: AppColors.border),
              children: [
                const TableRow(
                  decoration: BoxDecoration(color: AppColors.pageBg),
                  children: [
                    _Cell('编号', style: TextStyle(fontWeight: FontWeight.bold)),
                    _Cell('活动', style: TextStyle(fontWeight: FontWeight.bold)),
                    _Cell('开关', style: TextStyle(fontWeight: FontWeight.bold)),
                  ],
                ),
                for (final e in _snapshot!.events) _dataRow(e),
              ],
            ),
        ],
      ),
    );
  }

  TableRow _dataRow(ActivityEntry e) {
    final enabled = _effectiveEnabled(e);
    final changed = _edited.containsKey(e.id);
    return TableRow(
      decoration: changed
          ? const BoxDecoration(color: AppColors.accentSoft)
          : null,
      children: [
        _Cell('${e.id}'),
        _Cell(e.name + (changed ? '（已改）' : '')),
        Padding(
          padding: const EdgeInsets.symmetric(horizontal: 8, vertical: 2),
          child: Switch(
            value: enabled,
            onChanged: _busy
                ? null
                : (v) => setState(() {
                      if (v == e.enabled) {
                        _edited.remove(e.id);
                      } else {
                        _edited[e.id] = v;
                      }
                    }),
          ),
        ),
      ],
    );
  }
}

class _Cell extends StatelessWidget {
  final String text;
  final TextStyle? style;

  const _Cell(this.text, {this.style});

  @override
  Widget build(BuildContext context) {
    return Padding(
      padding: const EdgeInsets.symmetric(horizontal: 8, vertical: 6),
      child: Text(text, style: style),
    );
  }
}
