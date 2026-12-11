// 副本次数页：读 store.json 显示各角色的洞察之眼 / 魔界大战 / 流放者山脉次数，
// 并提供“全服增加可用次数”操作。
// store.json 存的是【已用次数】（0 = 还没进），所以增加可用次数 =
// 把已用次数减掉（下限 0）。2026-12-04 用户实测指出旧版写反了：
// 已用 0 的魔界点“增加”后变已用 1，直接满上限进不去了。
// 改 store.json 时服务端必须停着：本页打开时查一次服务端状态，
// 跑着就禁用所有修改按钮（只读表格）；停着才能改。
// 每次写回前先备份 store.json（见 DungeonCountsStore）。
// 本页的保存结果显示在本页的“上次保存”行（写明 store.json），
// 不只走共用的底部状态栏——底部那条是全工具共用的最后一条操作记录，
// 活动管理的“已保存（Revision N → N+1）”也会出现在那里，别认错。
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
  List<DungeonCountRow> _rows = [];
  String _loadError = '';
  bool _loading = false;
  bool _serverRunning = false;
  bool _statusChecked = false;
  bool _busy = false;

  // 全服增加量输入（每类计数一个，默认 1）。
  // 这里填的是要加的【可用次数】（正数）；内部把 store.json 的
  // 已用次数减掉同样数值（下限 0）。
  final _txtOculusDaily = TextEditingController(text: '1');
  final _txtOculusWeekly = TextEditingController(text: '1');
  final _txtOculusReward = TextEditingController(text: '1');
  final _txtFiendDaily = TextEditingController(text: '1');
  final _txtFiendWeekly = TextEditingController(text: '1');
  final _txtExileDaily = TextEditingController(text: '1');
  final _txtExileWeekly = TextEditingController(text: '1');
  final _txtExileReward = TextEditingController(text: '1');

  // 本页上一次保存的结果（显示在本页，不走共用的底部状态栏，
  // 免得和活动管理的“已保存（Revision N → N+1）”混淆）。
  String _lastSaveMessage = '';

  @override
  void initState() {
    super.initState();
    _refresh();
  }

  @override
  void dispose() {
    _txtOculusDaily.dispose();
    _txtOculusWeekly.dispose();
    _txtOculusReward.dispose();
    _txtFiendDaily.dispose();
    _txtFiendWeekly.dispose();
    _txtExileDaily.dispose();
    _txtExileWeekly.dispose();
    _txtExileReward.dispose();
    super.dispose();
  }

  Future<void> _refresh() async {
    setState(() => _loading = true);
    final running = await ServerProcess.findRunning();
    final r = DungeonCountsStore.load(widget.cfg.storeJsonPath);
    if (!mounted) return;
    setState(() {
      _loading = false;
      _serverRunning = running != null;
      _statusChecked = true;
      _rows = r.rows;
      _loadError = r.error ?? '';
    });
  }

  int _parseAmount(TextEditingController c) {
    final v = int.tryParse(c.text.trim());
    if (v == null || v == 0) return 0;
    return v;
  }

  Future<void> _applyAvailable(
    DungeonCountDelta available,
    String what,
  ) async {
    if (_busy) return;
    if (_serverRunning) {
      await showMessage(context, '服务端正在运行，先停服再改次数（否则改动会被服务端覆盖）。');
      return;
    }
    if (available.isZero) {
      await showMessage(context, '增加量是 0（或输入的不是数字），没什么可改的。');
      return;
    }
    // available 是可用次数（正数）；内部把已用次数减掉同样数值。
    final ok = await confirmDialog(
      context,
      '确定要给全服 ${_rows.length} 个角色$what吗？\n'
      '（可用次数 ${available.toString()}，即 store.json 的已用次数减掉同样数值，下限 0；'
      '写回前会先备份 store.json。）',
    );
    if (!ok || !mounted) return;
    setState(() => _busy = true);
    final r = DungeonCountsStore.applyAvailableToAll(
      widget.cfg.storeJsonPath,
      available,
    );
    widget.onOpLog(r.message);
    if (!mounted) return;
    setState(() {
      _busy = false;
      _lastSaveMessage = r.message;
    });
    await _refresh();
    if (!mounted) return;
    await showMessage(context, r.message);
  }

  Future<void> _clearAll() async {
    if (_busy) return;
    if (_serverRunning) {
      await showMessage(context, '服务端正在运行，先停服再改次数。');
      return;
    }
    final ok = await confirmDialog(
      context,
      '确定要把全服 ${_rows.length} 个角色的全部副本次数统一重置吗？\n'
      '（洞察、魔界、流放者山脉的入场次数和奖励领取次数全部清零。'
      '写回前会先备份 store.json。）',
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
    return SingleChildScrollView(
      padding: const EdgeInsets.all(16),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          _buildStatusCard(),
          const SizedBox(height: 12),
          _buildCountsCard(),
          const SizedBox(height: 12),
          _buildApplyCard(),
        ],
      ),
    );
  }

  Widget _buildStatusCard() {
    final running = _serverRunning;
    return AppCard(
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          const SectionTitle('副本次数（洞察之眼 / 魔界大战 / 流放者山脉）'),
          const SizedBox(height: 8),
          if (!_statusChecked)
            const HintText('正在检测服务端状态…')
          else if (running)
            const Text(
              '服务端正在运行：只能看，不能改。先到“服务器监控”页停服，再改次数（否则改动会被服务端覆盖）。',
              style: TextStyle(color: AppColors.danger, fontWeight: FontWeight.bold),
            )
          else
            const Text(
              '服务端已停止：可以改次数。改完启动服务端就生效。',
              style: TextStyle(color: AppColors.success, fontWeight: FontWeight.bold),
            ),
          const SizedBox(height: 8),
          const HintText(
            '上限（PVF）：洞察单人每日 1、每周 2、每周 Boss 奖励 1；魔界大战每日 1、每周 1；'
            '流放者山脉每日 1、每周 3、每周 Boss 奖励 2。'
            '日计数每天 06:00 重置，周计数每周四 06:00 重置。'
            '表里显示的是【已用次数】（0 = 还没进，1 = 已进过一次）。',
          ),
        ],
      ),
    );
  }

  Widget _buildCountsCard() {
    return AppCard(
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Row(
            children: [
              const SectionTitle('各角色次数'),
              const Spacer(),
              SecondaryButton('刷新', onPressed: _loading ? null : _refresh),
            ],
          ),
          const SizedBox(height: 12),
          if (_loadError.isNotEmpty)
            Text(_loadError, style: const TextStyle(color: AppColors.danger))
          else if (_loading)
            const HintText('读取中…')
          else if (_rows.isEmpty)
            const HintText('store.json 里一个角色都没有。')
          else
            Table(
              columnWidths: const {
                0: FlexColumnWidth(2.2),
                1: FlexColumnWidth(1),
                2: FlexColumnWidth(1),
                3: FlexColumnWidth(1.2),
                4: FlexColumnWidth(1),
                5: FlexColumnWidth(1),
                6: FlexColumnWidth(1),
                7: FlexColumnWidth(1),
                8: FlexColumnWidth(1.2),
              },
              border: TableBorder.all(color: AppColors.border),
              children: [
                _headerRow(),
                for (final r in _rows) _dataRow(r),
              ],
            ),
        ],
      ),
    );
  }

  TableRow _headerRow() {
    const style = TextStyle(fontWeight: FontWeight.bold);
    return const TableRow(
      decoration: BoxDecoration(color: AppColors.pageBg),
      children: [
        _Cell('角色', style: style),
        _Cell('洞察每日', style: style),
        _Cell('洞察每周', style: style),
        _Cell('洞察奖励每周', style: style),
        _Cell('魔界每日', style: style),
        _Cell('魔界每周', style: style),
        _Cell('流放者每日', style: style),
        _Cell('流放者每周', style: style),
        _Cell('流放者奖励每周', style: style),
      ],
    );
  }

  TableRow _dataRow(DungeonCountRow r) {
    return TableRow(
      children: [
        _Cell('${r.name}（Lv.${r.level}，cid=${r.characterId}）'),
        _Cell('${r.oculusDaily}'),
        _Cell('${r.oculusWeekly}'),
        _Cell('${r.oculusRewardWeekly}'),
        _Cell('${r.fiendDaily}'),
        _Cell('${r.fiendWeekly}'),
        _Cell('${r.exileDaily}'),
        _Cell('${r.exileWeekly}'),
        _Cell('${r.exileBossRewardWeekly}'),
      ],
    );
  }

  Widget _buildApplyCard() {
    final canEdit = _statusChecked && !_serverRunning && !_busy;
    return AppCard(
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          const SectionTitle('全服增加可用次数'),
          const SizedBox(height: 8),
          const HintText(
            '每个输入框填要加的可用次数（默认 1），点按钮就给全服每个角色都加上。'
            'store.json 存的是已用次数，增加可用次数 = 把已用次数减掉（下限 0）：'
            '比如魔界每日已用 1（满上限、进不去了），点增加 1 次后已用变 0，又能进了。'
            '写回前自动备份 store.json。',
          ),
          if (_lastSaveMessage.isNotEmpty) ...[
            const SizedBox(height: 8),
            Text(
              '上次保存：$_lastSaveMessage',
              style: const TextStyle(color: AppColors.success),
            ),
          ],
          const SizedBox(height: 12),
          _applyRow(
            label: '洞察每日',
            controller: _txtOculusDaily,
            onPressed: canEdit
                ? () => _applyAvailable(
                      DungeonCountDelta(oculusDaily: _parseAmount(_txtOculusDaily)),
                      '洞察每日可用次数 +${_parseAmount(_txtOculusDaily)}',
                    )
                : null,
          ),
          const SizedBox(height: 8),
          _applyRow(
            label: '洞察每周',
            controller: _txtOculusWeekly,
            onPressed: canEdit
                ? () => _applyAvailable(
                      DungeonCountDelta(oculusWeekly: _parseAmount(_txtOculusWeekly)),
                      '洞察每周可用次数 +${_parseAmount(_txtOculusWeekly)}',
                    )
                : null,
          ),
          const SizedBox(height: 8),
          _applyRow(
            label: '洞察奖励每周',
            controller: _txtOculusReward,
            onPressed: canEdit
                ? () => _applyAvailable(
                      DungeonCountDelta(
                        oculusRewardWeekly: _parseAmount(_txtOculusReward),
                      ),
                      '洞察奖励每周可用次数 +${_parseAmount(_txtOculusReward)}',
                    )
                : null,
          ),
          const SizedBox(height: 8),
          _applyRow(
            label: '魔界每日',
            controller: _txtFiendDaily,
            onPressed: canEdit
                ? () => _applyAvailable(
                      DungeonCountDelta(fiendDaily: _parseAmount(_txtFiendDaily)),
                      '魔界每日可用次数 +${_parseAmount(_txtFiendDaily)}',
                    )
                : null,
          ),
          const SizedBox(height: 8),
          _applyRow(
            label: '魔界每周',
            controller: _txtFiendWeekly,
            onPressed: canEdit
                ? () => _applyAvailable(
                      DungeonCountDelta(fiendWeekly: _parseAmount(_txtFiendWeekly)),
                      '魔界每周可用次数 +${_parseAmount(_txtFiendWeekly)}',
                    )
                : null,
          ),
          const SizedBox(height: 8),
          _applyRow(
            label: '流放者每日',
            controller: _txtExileDaily,
            onPressed: canEdit
                ? () => _applyAvailable(
                      DungeonCountDelta(exileDaily: _parseAmount(_txtExileDaily)),
                      '流放者每日可用次数 +${_parseAmount(_txtExileDaily)}',
                    )
                : null,
          ),
          const SizedBox(height: 8),
          _applyRow(
            label: '流放者每周',
            controller: _txtExileWeekly,
            onPressed: canEdit
                ? () => _applyAvailable(
                      DungeonCountDelta(exileWeekly: _parseAmount(_txtExileWeekly)),
                      '流放者每周可用次数 +${_parseAmount(_txtExileWeekly)}',
                    )
                : null,
          ),
          const SizedBox(height: 8),
          _applyRow(
            label: '流放者奖励每周',
            controller: _txtExileReward,
            onPressed: canEdit
                ? () => _applyAvailable(
                      DungeonCountDelta(
                        exileBossRewardWeekly: _parseAmount(_txtExileReward),
                      ),
                      '流放者奖励每周可用次数 +${_parseAmount(_txtExileReward)}',
                    )
                : null,
          ),
          const SizedBox(height: 12),
          DangerButton(
            '全服统一重置次数',
            onPressed: canEdit ? _clearAll : null,
          ),
          const SizedBox(height: 8),
          const HintText(
            '“全服统一重置次数”把洞察、魔界、流放者山脉的入场次数和奖励领取次数全部清零。',
          ),
        ],
      ),
    );
  }

  Widget _applyRow({
    required String label,
    required TextEditingController controller,
    required VoidCallback? onPressed,
  }) {
    return Row(
      children: [
        SizedBox(width: 120, child: Text(label)),
        SizedBox(
          width: 80,
          child: TextField(
            controller: controller,
            keyboardType: TextInputType.number,
            decoration: const InputDecoration(
              border: OutlineInputBorder(),
              contentPadding: EdgeInsets.symmetric(horizontal: 8, vertical: 6),
            ),
          ),
        ),
        const SizedBox(width: 12),
        PrimaryButton('全服增加', onPressed: onPressed),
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
