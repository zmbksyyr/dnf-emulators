// FreshRoot 服务端状态监控 + 启停（Windows 专属逻辑，Linux 上调用会安全返回）。
// 启停按钮映射到用户在 FreshRoot 下的 bat（启动：Start-Server.bat，读
// server-ip.txt 改 IP；停止：停止服务器.bat，自己弹 UAC 提权），不再用
// dotnet 直接启动（dotnet 直启缺 run 子命令，点了没反应；且前台进程随工具
// 退出而死）。启停走 WMI Win32_Process.Create 脱离启动，工具退出后 bat 还在跑。
// 检测 = PowerShell Get-CimInstance Win32_Process 查 dotnet.exe 命令行里含
// FreshRoot.dll 的进程（工具重启后也能认出已在跑的服务端；与 WinForms 版
// WMI 查询等价，Dart 没有 System.Management，改走 powershell.exe）。
import 'dart:async';
import 'dart:convert';
import 'dart:io';

class RunningInfo {
  final int pid;
  final String commandLine;
  final DateTime startTime;
  final int workingSetBytes;

  const RunningInfo({
    required this.pid,
    required this.commandLine,
    required this.startTime,
    this.workingSetBytes = 0,
  });

  Duration get uptime => DateTime.now().difference(startTime);

  String get uptimeText {
    if (startTime == DateTime.fromMillisecondsSinceEpoch(0)) return '—';
    final u = uptime;
    return '${u.inHours} 小时 ${u.inMinutes % 60} 分';
  }

  String get memoryText =>
      workingSetBytes > 0 ? '${workingSetBytes ~/ 1024 ~/ 1024} MB' : '—';
}

class ServerProcess {
  /// 找正在跑的服务端（dotnet + FreshRoot.dll）。找不到返回 null。
  /// 非 Windows 或 powershell 不可用时返回 null（当没在跑处理）。
  static Future<RunningInfo?> findRunning() async {
    if (!Platform.isWindows) return null;
    try {
      final result = await Process.run('powershell', [
        '-NoProfile',
        '-NonInteractive',
        '-Command',
        "Get-CimInstance Win32_Process -Filter \"Name='dotnet.exe'\" | "
            "Where-Object { \$_.CommandLine -like '*FreshRoot.dll*' } | "
            "Select-Object ProcessId, CommandLine, CreationDate, WorkingSetSize | "
            "ConvertTo-Json -Compress",
      ]).timeout(const Duration(seconds: 8));
      final out = (result.stdout as String).trim();
      if (out.isEmpty) return null;
      final decoded = jsonDecode(out);
      final Map<String, dynamic>? row;
      if (decoded is List && decoded.isNotEmpty) {
        row = decoded.first as Map<String, dynamic>;
      } else if (decoded is Map<String, dynamic>) {
        row = decoded;
      } else {
        return null;
      }
      final cmd = row['CommandLine']?.toString() ?? '';
      if (!cmd.toLowerCase().contains('freshroot.dll')) return null;
      return RunningInfo(
        pid: (row['ProcessId'] as num?)?.toInt() ?? 0,
        commandLine: cmd,
        startTime: _parseWmiDate(row['CreationDate']?.toString() ?? ''),
        workingSetBytes: (row['WorkingSetSize'] as num?)?.toInt() ?? 0,
      );
    } catch (_) {
      return null;
    }
  }

  /// WMI 日期 "20261204093000.000000+480"：前 14 位是本地时间，直接取用。
  static DateTime _parseWmiDate(String s) {
    try {
      if (s.length < 14) return DateTime.fromMillisecondsSinceEpoch(0);
      return DateTime(
        int.parse(s.substring(0, 4)),
        int.parse(s.substring(4, 6)),
        int.parse(s.substring(6, 8)),
        int.parse(s.substring(8, 10)),
        int.parse(s.substring(10, 12)),
        int.parse(s.substring(12, 14)),
      );
    } catch (_) {
      return DateTime.fromMillisecondsSinceEpoch(0);
    }
  }

  /// 读 log/server.log 最后 [lines] 行（文件被服务端占用时也能读，
  /// dart:io 在 Windows 上以共享读方式打开）。
  static List<String> readLogTail(String logPath, {int lines = 300}) {
    try {
      final f = File(logPath);
      if (!f.existsSync()) return [];
      final all = f.readAsLinesSync();
      if (all.length <= lines) return all;
      return all.sublist(all.length - lines);
    } catch (_) {
      return [];
    }
  }
}

/// WMI detached 调起一个 bat 的结果。
class BatLaunchResult {
  /// WMI 是否接受了创建请求（ReturnValue 0）。
  /// 注意：只证明 bat 被拉起来了，不证明 bat 里的事做完了。
  final bool ok;

  /// 人话结果（成功写 PID，失败写原因）。
  final String message;

  /// WMI 创建的进程 PID（bat 的 cmd 进程）；失败时为 0。
  final int pid;

  const BatLaunchResult(this.ok, this.message, this.pid);
}

/// 服务端启停：按钮映射到 FreshRoot 下的 bat（启动：Start-Server.bat；
/// 停止：停止服务器.bat），不再用 dotnet 直接启动。
/// 两个 bat 都走 WMI Win32_Process.Create 脱离启动（已验证可行的方式，
/// SSH 会话断了进程还活着；工具退出后 bat 也不死）。
/// 停止 bat 自己弹 UAC 提权（服务端跑在高完整性级别，非提权进程杀不掉），
/// UAC 窗口出现在用户桌面，由用户点“是”；本工具不绕过 UAC。
class ServerControl {
  /// 生成调起 bat 的 PowerShell 命令（WMI Win32_Process.Create）。
  /// 纯函数，可单测。路径含中文/空格也能跑：PowerShell 单引号字符串原样传
  /// （路径里的单引号按 PowerShell 规则双写转义），cmd /c ""path"" 按 cmd
  /// 的 /c 引用规则剥掉最外层引号后执行。
  static String buildWmiCreateCommand(String batPath) {
    final safe = batPath.replaceAll("'", "''");
    final cmdLine = 'cmd /c ""$safe""';
    return 'Invoke-CimMethod -ClassName Win32_Process -MethodName Create '
        "-Arguments @{ CommandLine = '$cmdLine' } | "
        r'ForEach-Object { "$($_.ReturnValue)|$($_.ProcessId)" }';
  }

  /// 解析 WMI 创建进程的回包（形如 "0|1234"，ReturnValue|PID）。
  /// 无法解析返回 null。
  static ({int returnValue, int pid})? parseWmiCreateOutput(String out) {
    final parts = out.trim().split('|');
    if (parts.length != 2) return null;
    final rv = int.tryParse(parts[0].trim());
    if (rv == null) return null;
    return (returnValue: rv, pid: int.tryParse(parts[1].trim()) ?? 0);
  }

  /// WMI detached 调起一个 bat。只证明 WMI 接受了创建请求（ReturnValue 0），
  /// 不证明 bat 里的事做完了（启动 bat 再起 dotnet 需要时间；停止 bat 要等
  /// 用户点 UAC）。bat 不存在时直接失败，不调 WMI。
  static Future<BatLaunchResult> launchBat(String batPath) async {
    if (!File(batPath).existsSync()) {
      return BatLaunchResult(false, '找不到 bat：$batPath', 0);
    }
    if (!Platform.isWindows) {
      return const BatLaunchResult(false, '调起 bat 只支持 Windows。', 0);
    }
    try {
      final result = await Process.run('powershell', [
        '-NoProfile',
        '-NonInteractive',
        '-Command',
        buildWmiCreateCommand(batPath),
      ]).timeout(const Duration(seconds: 15));
      final parsed = parseWmiCreateOutput(result.stdout as String);
      if (parsed == null) {
        return BatLaunchResult(
          false,
          'WMI 调起 bat 无有效回包：${(result.stdout as String).trim()}',
          0,
        );
      }
      if (parsed.returnValue != 0) {
        return BatLaunchResult(
          false,
          'WMI 创建进程失败（ReturnValue=${parsed.returnValue}）',
          0,
        );
      }
      return BatLaunchResult(
        true,
        '已调起 bat（WMI PID ${parsed.pid}）。',
        parsed.pid,
      );
    } catch (e) {
      return BatLaunchResult(false, '调起 bat 失败：$e', 0);
    }
  }

  /// 等服务端进程消失（轮询 findRunning，按截止时间算，不按次数）。
  static Future<bool> waitForServerGone({int waitSeconds = 30}) async {
    final deadline = DateTime.now().add(Duration(seconds: waitSeconds));
    while (DateTime.now().isBefore(deadline)) {
      if (await ServerProcess.findRunning() == null) return true;
      await Future.delayed(const Duration(seconds: 1));
    }
    return await ServerProcess.findRunning() == null;
  }

  /// 等服务端进程出现（轮询 findRunning，按截止时间算）。
  static Future<bool> waitForServerUp({int waitSeconds = 15}) async {
    final deadline = DateTime.now().add(Duration(seconds: waitSeconds));
    while (DateTime.now().isBefore(deadline)) {
      if (await ServerProcess.findRunning() != null) return true;
      await Future.delayed(const Duration(seconds: 1));
    }
    return await ServerProcess.findRunning() != null;
  }

  /// 启动：调启动 bat，然后等服务端上线确认。返回 (ok, 人话结果)。
  static Future<({bool ok, String message})> startViaBat(
    String startBatPath,
  ) async {
    final already = await ServerProcess.findRunning();
    if (already != null) {
      return (
        ok: false,
        message: '服务端已在跑（PID ${already.pid}），不用重复启动。',
      );
    }
    final launch = await launchBat(startBatPath);
    if (!launch.ok) return (ok: false, message: '启动失败：${launch.message}');
    final up = await waitForServerUp();
    if (up) {
      final r = await ServerProcess.findRunning();
      return (ok: true, message: '服务端已启动（PID ${r?.pid ?? '?'}）。');
    }
    return (
      ok: false,
      message: '已发送启动命令（WMI PID ${launch.pid}），但 15 秒后仍未检测到'
          '服务端进程，请看 log/server.log。',
    );
  }

  /// 停止那一步（停止和重启共用）：调停止 bat（会弹 UAC，请点“是”），
  /// 然后等服务端进程消失。ok=true 表示已停或本来就没在跑。
  static Future<({bool ok, String message})> _stopStep(
    String stopBatPath, {
    int waitSeconds = 30,
  }) async {
    final running = await ServerProcess.findRunning();
    if (running == null) {
      return (ok: true, message: '服务端本来就没在跑，不用停。');
    }
    final launch = await launchBat(stopBatPath);
    if (!launch.ok) return (ok: false, message: '停止失败：${launch.message}');
    final gone = await waitForServerGone(waitSeconds: waitSeconds);
    if (gone) return (ok: true, message: '服务端已停止。');
    return (
      ok: false,
      message: '已发送停止命令，但 $waitSeconds 秒后服务端仍在运行'
          '（可能 UAC 窗口还没点“是”）。',
    );
  }

  /// 停止：调停止 bat，等服务端进程消失。返回 (ok, 人话结果)。
  static Future<({bool ok, String message})> stopViaBat(
    String stopBatPath, {
    int waitSeconds = 30,
  }) =>
      _stopStep(stopBatPath, waitSeconds: waitSeconds);

  /// 重启：先停（等退出），再启动。任何一步失败都直接返回原因，不继续。
  static Future<({bool ok, String message})> restartViaBat(
    String stopBatPath,
    String startBatPath,
  ) async {
    final stop = await _stopStep(stopBatPath);
    if (!stop.ok) return (ok: false, message: '重启失败（停止那步没成）：${stop.message}');
    return startViaBat(startBatPath);
  }
}

/// 跟随日志文件新增内容（每 500ms 轮询偏移量 + 增量读；
// WinForms 版用 FileSystemWatcher，Dart 侧用轮询更稳——
// 日志轮转/清空时（文件变小）偏移量归零重读）。
class LogWatcher {
  final String logPath;
  final void Function(String line) onLine;
  Timer? _timer;
  int _offset = 0;

  LogWatcher(this.logPath, this.onLine);

  void start() {
    stop();
    try {
      final f = File(logPath);
      if (f.existsSync()) _offset = f.lengthSync();
    } catch (_) {
      _offset = 0;
    }
    _timer = Timer.periodic(const Duration(milliseconds: 500), (_) {
      try {
        final f = File(logPath);
        if (!f.existsSync()) return;
        final len = f.lengthSync();
        if (len < _offset) _offset = 0; // 日志被轮转/清空
        if (len == _offset) return;
        final raf = f.openSync();
        try {
          raf.setPositionSync(_offset);
          final bytes = raf.readSync(len - _offset);
          _offset = raf.positionSync();
          final text = utf8.decode(bytes, allowMalformed: true);
          for (final line in const LineSplitter().convert(text)) {
            onLine(line);
          }
        } finally {
          raf.closeSync();
        }
      } catch (_) {
        // 文件被占用时下轮再试。
      }
    });
  }

  void stop() {
    _timer?.cancel();
    _timer = null;
  }
}
