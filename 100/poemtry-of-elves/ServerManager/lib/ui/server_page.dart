// 服务器监控页：FreshRoot 运行状态（运行/已停止、运行时长、PID、
// 在线统计、配置、实时日志）+ 启停按钮。
// 启停按钮映射到 FreshRoot 下的 bat（启动：Start-Server.bat，读 server-ip.txt
// 改 IP；停止：停止服务器.bat，自己弹 UAC 提权），走 WMI 脱离启动，不再用
// dotnet 直接启动。2 秒轮询刷新状态；日志 300 行尾部 + 跟随。
import 'dart:async';

import 'package:file_picker/file_picker.dart';
import 'package:flutter/material.dart';

import '../services/app_config.dart';
import '../services/gm_client.dart';
import '../services/gm_protocol.dart';
import '../services/server_process.dart';
import '../theme.dart';
import 'widgets.dart';

class ServerPage extends StatefulWidget {
  final AppConfig cfg;
  final void Function(String message) onOpLog;

  const ServerPage({super.key, required this.cfg, required this.onOpLog});

  @override
  State<ServerPage> createState() => _ServerPageState();
}

class _ServerPageState extends State<ServerPage> {
  late final GmClient _gm;
  Timer? _timer;
  LogWatcher? _watcher;
  bool _watching = false;

  bool _running = false;
  String _statusText = '检测中…';
  String _uptime = '—';
  String _pid = '—';
  String _memory = '—';
  String _online = '—';
  String _conn = '—';
  String _pipe = '未连接';
  String _statusRaw = '';
  bool _pipeOk = false;

  final _logLines = <String>[];
  String _levelFilter = '全部';
  bool _follow = true;
  final _logScroll = ScrollController();

  /// 正在执行启停操作时为 true（按钮禁用 + 显示转圈，防重复点）。
  bool _busy = false;

  final _txtFreshRoot = TextEditingController();
  final _txtStore = TextEditingController();
  final _txtIp = TextEditingController();
  final _txtStartBat = TextEditingController();
  final _txtStopBat = TextEditingController();

  @override
  void initState() {
    super.initState();
    _gm = GmClient(widget.cfg.storeJsonPath);
    _txtFreshRoot.text = widget.cfg.freshRoot;
    _txtStore.text = widget.cfg.storeJsonPath;
    _txtIp.text = widget.cfg.gameIp;
    _txtStartBat.text = widget.cfg.startBatPath;
    _txtStopBat.text = widget.cfg.stopBatPath;
    _loadLogTail();
    _refreshStatus();
    _timer = Timer.periodic(const Duration(seconds: 2), (_) => _refreshStatus());
  }

  @override
  void dispose() {
    _timer?.cancel();
    _watcher?.stop();
    _logScroll.dispose();
    _txtFreshRoot.dispose();
    _txtStore.dispose();
    _txtIp.dispose();
    _txtStartBat.dispose();
    _txtStopBat.dispose();
    super.dispose();
  }

  void _loadLogTail() {
    _logLines
      ..clear()
      ..addAll(ServerProcess.readLogTail(widget.cfg.serverLogPath, lines: 300));
    if (mounted) setState(() {});
    if (!_watching) {
      _startWatching();
    }
  }

  void _startWatching() {
    _watcher?.stop();
    _watcher = LogWatcher(widget.cfg.serverLogPath, (line) {
      if (!mounted) return;
      _appendLogLine(line);
    });
    _watcher!.start();
    _watching = true;
  }

  void _appendLogLine(String line) {
    setState(() {
      _logLines.add(line);
      if (_logLines.length > 2000) {
        _logLines.removeRange(0, _logLines.length - 2000);
      }
    });
    if (_follow && _logScroll.hasClients) {
      WidgetsBinding.instance.addPostFrameCallback((_) {
        if (_logScroll.hasClients) {
          _logScroll.jumpTo(_logScroll.position.maxScrollExtent);
        }
      });
    }
  }

  List<String> get _visibleLogLines {
    if (_levelFilter == '全部') return _logLines;
    return _logLines
        .where((l) => l.toUpperCase().contains(_levelFilter))
        .toList();
  }

  Future<void> _refreshStatus() async {
    final running = await ServerProcess.findRunning();
    var pipeOk = false;
    if (running != null) {
      pipeOk = await _gm.isServerRunning();
    }
    if (!mounted) return;
    setState(() {
      _running = running != null;
      _pipeOk = pipeOk;
      _statusText = running != null ? '运行中' : '已停止';
      _pid = running?.pid.toString() ?? '—';
      _uptime = running?.uptimeText ?? '—';
      _memory = running?.memoryText ?? '—';
      _pipe = pipeOk ? '已连接' : '未连接';
      if (running == null) {
        _online = '—';
        _conn = '—';
        _statusRaw = '';
      }
    });
    if (pipeOk) {
      final r = await _gm.status();
      if (!mounted) return;
      setState(() {
        if (r.success) {
          _statusRaw = prettyJson(r.data);
          _online = _tryGetInt(r.data, const [
                'online',
                'players',
                'onlinePlayers',
                'playerCount',
              ])?.toString() ??
              '—';
          _conn = _tryGetInt(r.data, const [
                'connections',
                'connectionCount',
                'onlineConnections',
              ])?.toString() ??
              '—';
        } else {
          _statusRaw = 'status 调用失败：${r.error}';
          _online = '—';
          _conn = '—';
        }
      });
    }
  }

  static int? _tryGetInt(Object? data, List<String> names) {
    if (data is! Map<String, dynamic>) return null;
    for (final n in names) {
      final v = gmTryGetInt(data[n]);
      if (v != null) return v;
    }
    return null;
  }

  Future<void> _saveConfig() async {
    widget.cfg.freshRoot = _txtFreshRoot.text.trim();
    widget.cfg.storeJsonPath = _txtStore.text.trim();
    widget.cfg.gameIp = _txtIp.text.trim();
    widget.cfg.startBatPath = _txtStartBat.text.trim();
    widget.cfg.stopBatPath = _txtStopBat.text.trim();
    final err = widget.cfg.save();
    if (err != null) {
      if (!mounted) return;
      await showMessage(context, '保存配置失败：$err');
      return;
    }
    widget.onOpLog('配置已保存。');
    if (!mounted) return;
    await showMessage(context, '配置已保存。');
  }

  /// 启动：调启动 bat（WMI 脱离启动），等服务端上线确认。
  /// 每一步都在状态栏报真实进度/结果，不静默；失败再弹框。
  Future<void> _onStart() async {
    if (_busy) return;
    setState(() => _busy = true);
    widget.onOpLog('正在调起启动 bat…');
    final r = await ServerControl.startViaBat(widget.cfg.startBatPath);
    widget.onOpLog(r.message);
    if (!mounted) return;
    setState(() => _busy = false);
    await _refreshStatus();
    if (!mounted) return;
    if (!r.ok) await showMessage(context, r.message);
  }

  /// 停止：先确认（会断开在线玩家），再调停止 bat（弹 UAC，请点“是”），
  /// 等服务端进程消失。
  Future<void> _onStop() async {
    if (_busy) return;
    final ok = await confirmDialog(
      context,
      '确定要停止服务端吗？在线玩家会被断开。\n（将调用停止 bat，弹出的 UAC 窗口请点“是”。）',
    );
    if (!ok || !mounted) return;
    setState(() => _busy = true);
    widget.onOpLog('正在调起停止 bat…（请在 UAC 窗口点“是”）');
    final r = await ServerControl.stopViaBat(widget.cfg.stopBatPath);
    widget.onOpLog(r.message);
    if (!mounted) return;
    setState(() => _busy = false);
    await _refreshStatus();
    if (!mounted) return;
    if (!r.ok) await showMessage(context, r.message);
  }

  /// 重启：先停（等退出），再启动。任何一步失败都直接报原因，不继续。
  Future<void> _onRestart() async {
    if (_busy) return;
    final ok = await confirmDialog(
      context,
      '确定要重启服务端吗？在线玩家会被断开。\n（先调停止 bat，等服务端退出后再调启动 bat。）',
    );
    if (!ok || !mounted) return;
    setState(() => _busy = true);
    widget.onOpLog('正在重启：先调停止 bat…');
    final r = await ServerControl.restartViaBat(
      widget.cfg.stopBatPath,
      widget.cfg.startBatPath,
    );
    widget.onOpLog(r.message);
    if (!mounted) return;
    setState(() => _busy = false);
    await _refreshStatus();
    if (!mounted) return;
    if (!r.ok) await showMessage(context, r.message);
  }

  Future<void> _browseBat(TextEditingController target) async {
    final files = await FilePicker.pickFiles(
      dialogTitle: '选择 bat 文件',
      type: FileType.custom,
      allowedExtensions: ['bat', 'cmd'],
      initialDirectory: widget.cfg.freshRoot,
    );
    if (files.isNotEmpty && files.first.path != null && mounted) {
      setState(() => target.text = files.first.path!);
    }
  }

  Future<void> _browseFolder(TextEditingController target) async {
    final uri = await FilePicker.pickDirectory(
      dialogTitle: '选择 FreshRoot 根目录',
      initialDirectory: widget.cfg.freshRoot,
    );
    final dir = uri?.toFilePath();
    if (dir != null && mounted) setState(() => target.text = dir);
  }

  Future<void> _browseFile(TextEditingController target) async {
    final files = await FilePicker.pickFiles(
      dialogTitle: '选择 store.json',
      type: FileType.custom,
      allowedExtensions: ['json'],
      initialDirectory: widget.cfg.freshRoot,
    );
    if (files.isNotEmpty && files.first.path != null && mounted) {
      setState(() => target.text = files.first.path!);
    }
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
          _buildStatsCard(),
          const SizedBox(height: 12),
          _buildConfigCard(),
          const SizedBox(height: 12),
          _buildLogCard(),
        ],
      ),
    );
  }

  Widget _statItem(String name, String value) {
    return Column(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        Text(name, style: Theme.of(context).textTheme.bodySmall),
        const SizedBox(height: 4),
        Text(
          value,
          style: const TextStyle(fontSize: 18, fontWeight: FontWeight.bold),
        ),
      ],
    );
  }

  Widget _buildStatusCard() {
    return AppCard(
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          const SectionTitle('服务器状态'),
          const SizedBox(height: 12),
          Row(
            children: [
              StatusDot(
                _running ? AppColors.success : AppColors.muted,
              ),
              const SizedBox(width: 8),
              Text(
                _statusText,
                style: TextStyle(
                  fontSize: 18,
                  fontWeight: FontWeight.bold,
                  color: _running ? AppColors.success : AppColors.muted,
                ),
              ),
              const SizedBox(width: 48),
              _statItem('运行时长', _uptime),
              const SizedBox(width: 48),
              _statItem('PID', _pid),
            ],
          ),
          const SizedBox(height: 12),
          Row(
            children: [
              PrimaryButton(
                '▶ 启动服务器',
                onPressed: (_busy || _running) ? null : _onStart,
              ),
              const SizedBox(width: 8),
              DangerButton(
                '■ 停止服务器',
                onPressed: (_busy || !_running) ? null : _onStop,
              ),
              const SizedBox(width: 8),
              SecondaryButton(
                '↻ 重启服务器',
                onPressed: (_busy || !_running) ? null : _onRestart,
              ),
              if (_busy) ...[
                const SizedBox(width: 12),
                const SizedBox(
                  width: 16,
                  height: 16,
                  child: CircularProgressIndicator(strokeWidth: 2),
                ),
              ],
            ],
          ),
          const SizedBox(height: 8),
          const HintText('启动/停止/重启调用 FreshRoot 下的 bat；启动读 server-ip.txt 改 IP。'),
        ],
      ),
    );
  }

  Widget _buildStatsCard() {
    return AppCard(
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          const SectionTitle('在线统计（GM 管道 status）'),
          const SizedBox(height: 12),
          Row(
            children: [
              Expanded(child: _statItem('在线玩家', _online)),
              Expanded(child: _statItem('连接数', _conn)),
              Expanded(child: _statItem('内存占用', _memory)),
              Expanded(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Text('GM 管道', style: Theme.of(context).textTheme.bodySmall),
                    const SizedBox(height: 4),
                    Text(
                      _pipe,
                      style: TextStyle(
                        fontSize: 18,
                        fontWeight: FontWeight.bold,
                        color: _pipeOk ? AppColors.success : AppColors.muted,
                      ),
                    ),
                  ],
                ),
              ),
            ],
          ),
          const SizedBox(height: 12),
          const HintText('状态详情（服务端原样返回）：'),
          const SizedBox(height: 4),
          Container(
            width: double.infinity,
            padding: const EdgeInsets.all(8),
            decoration: BoxDecoration(
              color: AppColors.pageBg,
              borderRadius: BorderRadius.circular(6),
            ),
            child: SelectableText(
              _statusRaw.isEmpty ? '—' : _statusRaw,
              style: const TextStyle(fontFamily: 'Consolas', fontSize: 12),
            ),
          ),
        ],
      ),
    );
  }

  Widget _buildConfigCard() {
    return AppCard(
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          const SectionTitle('服务配置'),
          const SizedBox(height: 12),
          LabeledField(
            label: 'FreshRoot 根目录：',
            field: Row(
              children: [
                Expanded(child: TextField(controller: _txtFreshRoot)),
                const SizedBox(width: 8),
                SecondaryButton('浏览…', onPressed: () => _browseFolder(_txtFreshRoot)),
              ],
            ),
          ),
          const SizedBox(height: 8),
          LabeledField(
            label: 'store.json 路径：',
            field: Row(
              children: [
                Expanded(child: TextField(controller: _txtStore)),
                const SizedBox(width: 8),
                SecondaryButton('浏览…', onPressed: () => _browseFile(_txtStore)),
              ],
            ),
          ),
          const SizedBox(height: 8),
          LabeledField(
            label: '游戏 IP：',
            field: Row(
              children: [
                SizedBox(width: 200, child: TextField(controller: _txtIp)),
                const SizedBox(width: 16),
                HintText(
                  '游戏端口 ${widget.cfg.gamePort}　频道端口 ${widget.cfg.channelPort}　'
                  'DLL：src\\FreshRoot\\bin\\Release\\net10.0\\FreshRoot.dll',
                ),
              ],
            ),
          ),
          const SizedBox(height: 8),
          LabeledField(
            label: '启动 bat：',
            field: Row(
              children: [
                Expanded(child: TextField(controller: _txtStartBat)),
                const SizedBox(width: 8),
                SecondaryButton('浏览…', onPressed: () => _browseBat(_txtStartBat)),
              ],
            ),
          ),
          const SizedBox(height: 8),
          LabeledField(
            label: '停止 bat：',
            field: Row(
              children: [
                Expanded(child: TextField(controller: _txtStopBat)),
                const SizedBox(width: 8),
                SecondaryButton('浏览…', onPressed: () => _browseBat(_txtStopBat)),
              ],
            ),
          ),
          const SizedBox(height: 12),
          Align(
            alignment: Alignment.centerRight,
            child: PrimaryButton('保存配置', onPressed: _saveConfig),
          ),
        ],
      ),
    );
  }

  Widget _buildLogCard() {
    final lines = _visibleLogLines;
    return AppCard(
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Row(
            children: [
              const SectionTitle('实时日志（log/server.log）'),
              const SizedBox(width: 16),
              SizedBox(
                width: 120,
                child: DropdownButton<String>(
                  value: _levelFilter,
                  isExpanded: true,
                  items: const ['全部', 'INFO', 'DIAG', 'WARN', 'ERROR']
                      .map((l) => DropdownMenuItem(value: l, child: Text(l)))
                      .toList(),
                  onChanged: (v) =>
                      setState(() => _levelFilter = v ?? '全部'),
                ),
              ),
              const SizedBox(width: 16),
              Row(
                children: [
                  Checkbox(
                    value: _follow,
                    onChanged: (v) => setState(() => _follow = v ?? true),
                  ),
                  const Text('跟随最新'),
                ],
              ),
              const Spacer(),
              SecondaryButton('刷新', onPressed: _loadLogTail),
              const SizedBox(width: 8),
              SecondaryButton(
                '清空显示',
                onPressed: () => setState(_logLines.clear),
              ),
            ],
          ),
          const SizedBox(height: 8),
          Container(
            height: 320,
            decoration: BoxDecoration(
              border: Border.all(color: AppColors.border),
              borderRadius: BorderRadius.circular(6),
            ),
            child: Scrollbar(
              controller: _logScroll,
              child: ListView.builder(
                controller: _logScroll,
                itemCount: lines.length,
                itemBuilder: (ctx, i) => Padding(
                  padding: const EdgeInsets.symmetric(
                    horizontal: 8,
                    vertical: 1,
                  ),
                  child: SelectableText(
                    lines[i],
                    style: const TextStyle(
                      fontFamily: 'Consolas',
                      fontSize: 12,
                    ),
                  ),
                ),
              ),
            ),
          ),
        ],
      ),
    );
  }
}
