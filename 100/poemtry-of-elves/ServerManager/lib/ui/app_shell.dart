// 主界面：顶栏（标题“服务端管理工具”，副标题“精灵之诗”）+
// 顶部横向导航（服务器监控 / 拍卖行 / GM 工具）+ 内容区 + 底部状态栏。
// 与 WinForms 版 MainForm 同款布局，按 v2 设计稿样式（浅色、顶部导航、蓝色点缀、卡片式仪表盘）。
import 'package:flutter/material.dart';

import '../services/app_config.dart';
import '../theme.dart';
import 'auction_page.dart';
import 'dungeon_counts_page.dart';
import 'gm_page.dart';
import 'server_page.dart';

class AppShell extends StatefulWidget {
  const AppShell({super.key});

  @override
  State<AppShell> createState() => _AppShellState();
}

class _AppShellState extends State<AppShell> {
  final AppConfig _cfg = AppConfig.load();
  int _tab = 0;
  String _statusBar = '就绪。';

  void _onOpLog(String message) {
    setState(() => _statusBar = message);
  }

  @override
  Widget build(BuildContext context) {
    return Scaffold(
      body: Column(
        children: [
          _buildHeader(),
          _buildNav(),
          Expanded(child: _buildPage()),
          _buildStatusBar(),
        ],
      ),
    );
  }

  Widget _buildHeader() {
    return Container(
      color: Colors.white,
      padding: const EdgeInsets.symmetric(horizontal: 18, vertical: 10),
      child: Row(
        children: [
          const Icon(Icons.settings, size: 26, color: AppColors.accent),
          const SizedBox(width: 12),
          Column(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Text('服务端管理工具', style: Theme.of(context).textTheme.titleLarge),
              Text('精灵之诗', style: Theme.of(context).textTheme.bodySmall),
            ],
          ),
          const Spacer(),
          Text('v1.1', style: Theme.of(context).textTheme.bodySmall),
        ],
      ),
    );
  }

  Widget _buildNav() {
    const tabs = ['服务器监控', '拍卖行', 'GM 工具', '副本次数'];
    return Container(
      color: Colors.white,
      padding: const EdgeInsets.symmetric(horizontal: 16),
      child: Row(
        children: [
          for (var i = 0; i < tabs.length; i++)
            Padding(
              padding: const EdgeInsets.only(right: 8),
              child: TextButton(
                onPressed: () => setState(() => _tab = i),
                style: TextButton.styleFrom(
                  foregroundColor: _tab == i ? AppColors.accent : AppColors.muted,
                  backgroundColor: _tab == i ? AppColors.accentSoft : Colors.white,
                  textStyle: const TextStyle(
                    fontSize: 15,
                    fontWeight: FontWeight.bold,
                  ),
                ),
                child: Text(tabs[i]),
              ),
            ),
        ],
      ),
    );
  }

  Widget _buildPage() {
    switch (_tab) {
      case 1:
        return AuctionPage(cfg: _cfg, onOpLog: _onOpLog);
      case 2:
        return GmPage(cfg: _cfg, onOpLog: _onOpLog);
      case 3:
        return DungeonCountsPage(cfg: _cfg, onOpLog: _onOpLog);
      case 0:
      default:
        return ServerPage(cfg: _cfg, onOpLog: _onOpLog);
    }
  }

  Widget _buildStatusBar() {
    return Container(
      color: Colors.white,
      padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 6),
      child: Row(
        children: [
          Expanded(
            child: Text(_statusBar, style: Theme.of(context).textTheme.bodySmall),
          ),
          Text(
            'FreshRoot：${_cfg.freshRoot}',
            style: Theme.of(context).textTheme.bodySmall,
          ),
        ],
      ),
    );
  }
}
