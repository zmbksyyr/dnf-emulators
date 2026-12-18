// 副本次数页：只留一个“全服统一重置次数”按钮。
// 点一次把洞察、魔界、流放者山脉、黑鸦之境的入场次数和奖励领取次数全部清零。
// 改 store.json 时服务端必须停着：跑着就禁用按钮；停着才能改。
// 重置不备份 store.json（用户 2026-12-11 定）。
import 'package:flutter/material.dart';

import '../services/app_config.dart';
import '../services/dungeon_counts_store.dart';
import '../services/server_process.dart';
import '../theme.dart';
import 'widgets.dart';

class DungeonCountsPage extends StatefulWidget {
  final AppConfig cfg;
  final void Function(String message) onOpLog;

  const DungeonCountsPage({super.key, required this.cfg, required this.onOpLog});

  @override
  State<DungeonCountsPage> createState() => _DungeonCountsPageState();
}

class _DungeonCountsPageState extends State<DungeonCountsPage> {
  bool _serverRunning = false;
  bool _statusChecked = false;
  bool _busy = false;
  String _lastSaveMessage = '';

  @override
  void initState() {
    super.initState();
    _refresh();
  }

  Future<void> _refresh() async {
    final running = await ServerProcess.findRunning();
    if (!mounted) return;
    setState(() {
      _serverRunning = running != null;
      _statusChecked = true;
    });
  }

  Future<void> _clearAll() async {
    if (_busy) return;
    if (_serverRunning) {
      await showMessage(context, '服务端正在运行，先停服再重置次数。');
      return;
    }
    final ok = await confirmDialog(
      context,
      '确定要把全服全部副本次数统一重置吗？\n'
      '（洞察、魔界、流放者山脉、黑鸦之境的入场次数和奖励领取次数全部清零，不备份。）',
    );
    if (!ok || !mounted) return;
    setState(() => _busy = true);
    final r = DungeonCountsStore.clearAllToAll(widget.cfg.storeJsonPath);
    widget.onOpLog(r.message);
    if (!mounted) return;
    setState(() {
      _busy = false;
      _lastSaveMessage = r.message;
    });
    await _refresh();
    if (!mounted) return;
    await showMessage(
      context,
      r.ok ? '全服次数已统一重置。${r.message}' : r.message,
    );
  }

  @override
  Widget build(BuildContext context) {
    final canEdit = _statusChecked && !_serverRunning && !_busy;
    return SingleChildScrollView(
      padding: const EdgeInsets.all(16),
      child: AppCard(
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            const SectionTitle('副本次数'),
            const SizedBox(height: 8),
            if (!_statusChecked)
              const HintText('正在检测服务端状态…')
            else if (_serverRunning)
              const Text(
                '服务端正在运行：不能改。先到“服务器监控”页停服，再重置次数（否则改动会被服务端覆盖）。',
                style: TextStyle(color: AppColors.danger, fontWeight: FontWeight.bold),
              )
            else
              const Text(
                '服务端已停止：可以重置次数。改完启动服务端就生效。',
                style: TextStyle(color: AppColors.success, fontWeight: FontWeight.bold),
              ),
            const SizedBox(height: 8),
            const HintText(
              '点按钮把洞察、魔界、流放者山脉、黑鸦之境的入场次数和奖励领取次数全部清零。',
            ),
            if (_lastSaveMessage.isNotEmpty) ...[
              const SizedBox(height: 8),
              Text(
                '上次重置：$_lastSaveMessage',
                style: const TextStyle(color: AppColors.success),
              ),
            ],
            const SizedBox(height: 12),
            DangerButton(
              '全服统一重置次数',
              onPressed: canEdit ? _clearAll : null,
            ),
          ],
        ),
      ),
    );
  }
}
