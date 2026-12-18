// 程序配置，存在 exe 旁边的 server-manager-config.json 里。
// 默认从程序位置和当前目录向上寻找仓库或旁边的 FreshRoot，
// 用户可在“服务器监控”页里改。
// 启停按钮映射到 FreshRoot 下的 bat（启动：Start-Server.bat，读 server-ip.txt
// 改 IP；停止：停止服务器.bat，自己弹 UAC 提权），不再用 dotnet 直接启动。
import 'dart:convert';
import 'dart:io';

class AppConfig {
  String freshRoot;
  String storeJsonPath;
  String pvfPath;
  String gameIp;
  int gamePort;
  int channelPort;
  String startBatPath;
  String stopBatPath;

  AppConfig({
    String? freshRoot,
    String? storeJsonPath,
    String? pvfPath,
    this.gameIp = '127.0.0.1',
    this.gamePort = 10019,
    this.channelPort = 7001,
    String? startBatPath,
    String? stopBatPath,
  }) : freshRoot = freshRoot ?? _findFreshRoot(),
       storeJsonPath = storeJsonPath ?? '',
       pvfPath = pvfPath ?? '',
       startBatPath = startBatPath ?? '',
       stopBatPath = stopBatPath ?? '' {
    this.storeJsonPath =
        storeJsonPath ?? _join(this.freshRoot, ['state', 'store.json']);
    this.pvfPath = pvfPath ?? _join(this.freshRoot, ['Script.pvf']);
    this.startBatPath =
        startBatPath ??
        _join(this.freshRoot, [
          File(_join(this.freshRoot, ['一键启动.bat'])).existsSync()
              ? '一键启动.bat'
              : 'Start-Server.bat',
        ]);
    this.stopBatPath = stopBatPath ?? _join(this.freshRoot, ['停止服务器.bat']);
  }

  static String _findFreshRoot() {
    for (final start in [exeDir(), Directory.current.path]) {
      var directory = Directory(start).absolute;
      for (var depth = 0; depth < 10; depth++) {
        for (final candidate in [
          directory.path,
          _join(directory.path, ['FreshRoot']),
        ]) {
          if (File(_join(candidate, ['config.json'])).existsSync() &&
              (File(_join(candidate, ['一键启动.bat'])).existsSync() ||
                  File(_join(candidate, ['Start-Server.bat'])).existsSync())) {
            return candidate;
          }
        }
        final parent = directory.parent;
        if (parent.path == directory.path) break;
        directory = parent;
      }
    }
    return exeDir();
  }

  String get auctionJsonPath => _join(freshRoot, ['state', 'auction.json']);
  String get serverLogPath => _join(freshRoot, ['log', 'server.log']);
  String get serverDllPath => _join(freshRoot, [
    'src',
    'FreshRoot',
    'bin',
    'Release',
    'net10.0',
    'FreshRoot.dll',
  ]);

  /// GmWeb 生成的物品/任务索引，和本程序 exe 放一起时直接用。
  String get itemsIndexPath => _join(exeDir(), ['items.json']);
  String get questsIndexPath => _join(exeDir(), ['quests.json']);
  String get stringsIndexPath => _join(exeDir(), ['strings.json']);

  static String _join(String base, List<String> parts) {
    var out = base;
    for (final p in parts) {
      if (!out.endsWith(Platform.pathSeparator)) {
        out += Platform.pathSeparator;
      }
      out += p;
    }
    return out;
  }

  /// 可执行文件所在目录（发布后是 exe 旁边；开发调试时是 build 目录）。
  static String exeDir() {
    try {
      return File(Platform.resolvedExecutable).parent.path;
    } catch (_) {
      return Directory.current.path;
    }
  }

  static String get _configPath =>
      _join(exeDir(), ['server-manager-config.json']);

  static AppConfig load() {
    try {
      final f = File(_configPath);
      if (f.existsSync()) {
        final m = jsonDecode(f.readAsStringSync()) as Map<String, dynamic>;
        return AppConfig.fromJson(m);
      }
    } catch (_) {
      // 配置坏了就用默认值。
    }
    return AppConfig();
  }

  factory AppConfig.fromJson(Map<String, dynamic> json) {
    return AppConfig(
      freshRoot: json['freshRoot'] as String?,
      storeJsonPath: json['storeJsonPath'] as String?,
      pvfPath: json['pvfPath'] as String?,
      gameIp: json['gameIp'] as String? ?? '127.0.0.1',
      gamePort: (json['gamePort'] as num?)?.toInt() ?? 10019,
      channelPort: (json['channelPort'] as num?)?.toInt() ?? 7001,
      // 老配置文件里没有这两个键时走构造函数默认值（按 freshRoot 推导）。
      startBatPath: json['startBatPath'] as String?,
      stopBatPath: json['stopBatPath'] as String?,
    );
  }

  Map<String, dynamic> toJson() => {
    'freshRoot': freshRoot,
    'storeJsonPath': storeJsonPath,
    'pvfPath': pvfPath,
    'gameIp': gameIp,
    'gamePort': gamePort,
    'channelPort': channelPort,
    'startBatPath': startBatPath,
    'stopBatPath': stopBatPath,
  };

  /// 返回 null 表示保存成功，否则返回错误信息（调用方弹提示）。
  String? save() {
    try {
      File(
        _configPath,
      ).writeAsStringSync(const JsonEncoder.withIndent('  ').convert(toJson()));
      return null;
    } catch (e) {
      return e.toString();
    }
  }
}
