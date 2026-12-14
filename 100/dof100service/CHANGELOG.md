# Changelog

本文件按 [Keep a Changelog](https://keepachangelog.com/zh-CN/1.1.0/) 格式记录重要改动；排错过程与交接记录在项目外的 `../笔记/`。

## [Unreleased]

### Added
- Cursor 插件结构：`.cursor-plugin/plugin.json`、`rules/*.mdc`（项目总览、笔记与注释规范、分层与 owner、协议依据、资源与存储、脚本编码、测试）、`skills/*/SKILL.md`（编译运行、抓包定位、离线维护、闪退诊断）。
- 为缺少说明的源码文件补充类型级 `/// <summary>` 注释。
- 移植 115cn 原生 codec：`Serve100.Protocol/Native`，按 op%14 分派 14 种分组加密。

### Changed
- `ServerOptions` 新增 `AliasAddresses`（回环别名监听）与 `ChannelAddressWidth`（频道列表 IPv4 字段 16/32 字节）；`TcpServer` 在别名地址上同时监听。
- `start-dnf.bat` 改为复用 `service100\ClientRuntime` 的 ClientHost 启动 37.9.13 客户端（GBK + CRLF）。
- `Resources:StrictContentPins` 可关闭资源固定摘要检查，适配用户本地客户端的 sk.dat 与 Client100Profile.json。
- `DNF控制台` 改用 `精简版启动器\out\MiniLauncher.dll` 启动 WeGame 客户端：不再启动成品 ClientHost 和单独的 NativeNotifyPatch，由精简版启动器安装 TCLS、回环频道和 native-notify 补丁（v2.3.0）。
- `精简版启动器` 内置 native-notify 补丁（11 个块 + 39 处代码改写），不再加载成品 `DNF100CN.Launcher.Kernel.dll`；移除不再使用的 `ClientTools/NativeNotifyPatch` 工具。
- `DNF控制台` v2.5.0：启动游戏改为在控制台进程内直接执行精简启动器逻辑（源码与 payload 在 `DnfConsole/MiniLauncher`），不再需要外部 `MiniLauncher.dll` 或“精简版启动器 DLL”路径设置。

## 2026-11-05

### Removed
- [登录器] 移除发布包在线更新检测与下载安装入口（基线提交 `c7e7843`）。
