// 服务端管理工具 — 精灵之诗（Flutter 版，移植自 WinForms v1.1）。
// 入口：标准标题栏 1200x820 窗口（最小 1024x680），顶部横向导航三页。
// 注意：命名管道、进程管理、文件路径默认值都是 Windows 专属；
// 本程序只能在 Windows PC 上真正跑起来（见 README“验证情况”）。
import 'package:flutter/material.dart';
import 'package:window_manager/window_manager.dart';

import 'theme.dart';
import 'ui/app_shell.dart';

Future<void> main() async {
  WidgetsFlutterBinding.ensureInitialized();
  await windowManager.ensureInitialized();
  const size = Size(1200, 820);
  await windowManager.waitUntilReadyToShow(
    const WindowOptions(
      size: size,
      minimumSize: Size(1024, 680),
      center: true,
      titleBarStyle: TitleBarStyle.normal,
      title: '服务端管理工具 — 精灵之诗',
    ),
    () async {
      await windowManager.show();
      await windowManager.focus();
    },
  );
  runApp(const ServerManagerApp());
}

class ServerManagerApp extends StatelessWidget {
  const ServerManagerApp({super.key});

  @override
  Widget build(BuildContext context) {
    return MaterialApp(
      title: '服务端管理工具 — 精灵之诗',
      debugShowCheckedModeBanner: false,
      theme: appTheme(),
      home: const AppShell(),
    );
  }
}
