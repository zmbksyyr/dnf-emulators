# 服务端管理工具 — 精灵之诗（Flutter 版 v1.1）

桌面程序（.exe），双击打开：服务器控制 / 拍卖行 / GM 工具 三合一。
从 WinForms 版 v1.1（`~/workspace/archive/server-manager-winforms-v11/`）完整移植，
功能不减：GM 31 项全在（可用 26 项、待修复 5 项、待确认 0 项）。
界面按 v2 设计稿：浅色简洁、顶部横向导航、蓝色点缀、卡片式仪表盘。

> **只能在 Windows PC 上编译和运行。** Linux VM 上 `flutter build windows`
> 直接被拒（`"build windows" only supported on Windows hosts.`），
> 命名管道、服务端进程管理也都是 Windows 专属。
> 本仓库只放源码；Windows 版要拿到 PC 上编（步骤见下）。

## 功能

- **服务器控制**：启动/停止/重启 FreshRoot（`dotnet FreshRoot.dll --game-ip <ip>`）、
  运行状态/在线时长/PID、在线统计（GM 管道 `status`）、服务配置
  （FreshRoot 路径、store.json 路径、game-ip）、实时日志（读 `log/server.log`，级别过滤）。
- **拍卖行**：手动上架（实时算总价/5% 手续费/到手）+ 挂单列表（搜索、分类筛选、下架）；
  只有服务端停了才能写 `auction.json`，运行时拒绝并提示。
  定价：时装礼盒 2 亿；小晶块固定价（无色 100/白 200/红 400/蓝 800/黑 1600）；
  其他参考同物品挂单的中位价。辟邪玉一次只能上架 1 个。
- **GM 工具**：31 项全在（清单见 `~/workspace/diag20261130/gmweb-functions-20261203.md`）：
  配置与数据源 3、服务器状态 1、角色 2、邮箱与物品 6（含 D1 查看邮箱、D2 发放物品，
  线上 DLL CAC0B9C7 已含 mail/inbox）、角色属性 8、任务 6、
  副本次数 3（待修复，按钮禁用）、账号安全 2（待修复，按钮禁用）。
  强化/增幅装备发不出去是机制限制（无存储字段），发放前拦截+提示。
- **数据路**：GM 命名管道 `DNF100-GM-` + store.json 全路径大写 SHA256 前 24 个 hex、
  4 字节 LE 长度 + UTF-8 JSON、回包 `{success, data, error}`（与 GmWeb 一致）。
  物品/任务搜索用 GmWeb 生成的 `items.json` / `quests.json`（放 exe 旁边）；
  本程序不带 PvfLib，不自己解析 PVF，索引生成走 GmWeb。

## 命名管道方案（为什么选 win32 FFI）

Dart 标准库在 Windows 上没有命名管道客户端（`dart:io` 的 Socket 只支持
TCP/UDP/Unix Domain Socket，连不上 `\\.\pipe\DNF100-GM-...`）。
选了 **`win32` 包 FFI 直接调 Windows API**
（`lib/services/gm_pipe_win32.dart`：`CreateFileW` / `ReadFile` / `WriteFile` /
`CloseHandle`，管道忙 ERROR_PIPE_BUSY=231 时每 100ms 重试到超时）：

- 纯 Dart 层实现，不用改 `windows/runner` 里的 C++、不用另起 .NET 桥接进程；
- 协议帧与 GmWeb / WinForms 版完全一致；
- 备选 C++ 平台通道（MethodChannel + runner 里写 CreateFile）也能做，
  但要同时维护 Dart + C++ 两份代码，排错更难；win32 包是 pub.dev 上的
  官方风格绑定，API 稳定。
- 注意：win32 6.x 的生成绑定里**没有 `WaitNamedPipe`**，所以连接等待不用它，
  改用 CreateFile 重试循环（见上）。

## 在 PC 上编译（按 2026-11-26 登录器那次的路子）

### 前置条件（编之前先核实）

> ⚠️ **待核实**：2026-11-26 后用户曾要求删掉 PC 上的 Flutter SDK，
> 编之前先确认下面两项还在不在——本次没动 PC，没核实。
>
> 1. **Flutter SDK**：`D:\flutter`，2026-11-26 时是 3.50.1。
>    不在了就重装同版（`flutter --version` 应显示 3.50.1 stable）。
> 2. **Visual Studio Build Tools 2022 + Windows 10 SDK**（编 Windows 桌面版必需，
>    2026-11-26 登录器就是用这套编的）。
>    不在了就重装：Build Tools 2022，勾上“C++ 桌面开发”与 Windows 10 SDK。
>
> 另需：.NET 10 运行时（只用来跑服务端本身，不用来编本工具；
> 本工具启动服务端时调 `dotnet FreshRoot.dll`）。

### 步骤

```powershell
# 1. 把本工程文件夹拷到 PC 上，例如 D:\muse工作\flutter-server-manager\
#    （或者从仓库同步；不要只拷 lib\，windows\、pubspec.yaml、pubspec.lock 都要）
cd D:\muse工作\flutter-server-manager

# 2. 确认工具链（有问题先修工具链，不要硬编）
flutter doctor
flutter --version        # 应为 3.50.1 stable

# 3. 拉依赖
flutter pub get

# 4. 静态检查（0 错误才能编）
flutter analyze

# 5. 编 Windows release 版
flutter build windows --release
```

### 产物与使用

- 产物在 `build\windows\x64\runner\Release\`，主程序 `server_manager.exe`；
  **整个 Release 文件夹一起拷**（含 `flutter_windows.dll` 等），别只拷 exe。
- 建议放到 `D:\muse工作\ServerManager\`（或 FreshRoot 旁边），双击 `server_manager.exe` 打开。
- 第一次打开确认三件事：
  1. **服务器控制 → 服务配置**：FreshRoot 默认
     `D:\BaiduNetdiskDownload\DNF100\100CN最后一个版本\联机测试版\FreshRoot\`，
     store.json 默认是它下面的 `state\store.json`。路径不对就改了点“保存配置”。
  2. **物品/任务搜索**：需要 `items.json` / `quests.json` / `strings.json`。
     先用 GmWeb 生成，再把三个文件拷到本程序 exe 旁边。
     没有索引时物品/任务搜索用不了，但直接填物品编号上架/发放照常用。
  3. **GM 操作**（发物品、改金币/点券/等级/疲劳/任务）：要服务端在跑，走 GM 命名管道。
     金币、点券、等级、任务完成要求角色离线（退到选角界面），在线改会被服务器拒绝。

## 验证情况

| 检查 | 在哪 | 结果 |
|---|---|---|
| `flutter analyze` | Linux VM（2026-12-04） | **0 错误 0 警告**，7 条 info（全是 Flutter 3.50 把 `package:flutter/material.dart` 标为 deprecated，改指 `package:material_ui/material_ui.dart`；登录器工程同款写法，PC 上编通过，不影响编译） |
| `flutter test`（`test/logic_test.dart`，25 项） | Linux VM（2026-12-04） | **全过**：管道名、帧编解码、定价、挂单读写（RawItem 不丢）、索引搜索、发放拦截、GM 发放流程（假传输） |
| `flutter build windows` | Linux VM | **被拒**：`"build windows" only supported on Windows hosts.`（预期内，不编） |
| 实际编译（`flutter build windows --release`） | PC（Windows） | **待 Windows 上验证** |
| 命名管道连通（GM 操作真调通服务端） | PC（Windows） | **待 Windows 上验证** |
| 界面显示（三页、GM 31 项、拍卖行） | PC（Windows） | **待 Windows 上验证** |
| 启动/停止服务端（dotnet 进程、taskkill 树杀） | PC（Windows） | **待 Windows 上验证** |

## 工程结构

```
flutter-server-manager/
  pubspec.yaml            依赖：crypto / win32 6.4.0 / ffi / file_picker 13.4.1 / window_manager 0.4.3
  lib/
    main.dart             入口：1200x820 标准标题栏窗口
    theme.dart            v2 设计稿色值
    services/
      app_config.dart     配置（exe 旁 server-manager-config.json）
      gm_protocol.dart    管道协议（纯 Dart：管道名/帧编解码/发放拦截，可单测）
      gm_pipe.dart        传输抽象 + 工厂（非 Windows 返回“仅 Windows”）
      gm_pipe_win32.dart  命名管道 Windows 实现（win32 FFI）
      gm_client.dart      GM 高层操作（status/characters/inbox/mail/疲劳/金币/点券/等级/任务）
      item_index.dart     items.json/quests.json 读取与搜索、辟邪玉、任务分类
      auction_store.dart  auction.json 读写 + 定价规则
      server_process.dart 服务端进程管理（powershell 查 dotnet + FreshRoot.dll、taskkill 树杀、日志跟随）
    ui/
      app_shell.dart      顶栏 + 顶部横向导航 + 状态栏
      server_page.dart    服务器控制页
      auction_page.dart   拍卖行页
      gm_page.dart        GM 工具页（8 个子页：配置/状态/角色/邮箱与物品/角色属性/任务/副本次数/账号安全）
      widgets.dart        共用小组件
  test/
    logic_test.dart       纯逻辑单测 25 项（Linux 可跑）
  windows/                Flutter 生成的 Windows runner（BINARY_NAME=server_manager）
```

## 移植来源

- WinForms 版 v1.1：`~/workspace/archive/server-manager-winforms-v11/`
  （`src/ServerManager/`：`MainForm.cs`、`Services/`、`UI/`；`tests/LogicTest/`）
- GM 31 项清单：`~/workspace/diag20261130/gmweb-functions-20261203.md`
- 界面样式：v2 设计稿（浅色简洁现代风，见 WinForms 版 `UI/UiStyle.cs` 的色值注释）
