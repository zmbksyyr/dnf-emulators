本版本是基于朱乃袜子团队二开修复的

QQ 交流群：962520537

# launcher&gm-qq962520537

> 墨客开源，切勿倒卖，交流群号：962520537

本仓库提供墨客 90 社区版的登录器、GM 管理后台和内辅工具源码，不提供游戏本体。运行游戏需要另备有权使用的 90 版游戏文件、`DNF.exe` 和配套的 `Script.pvf`。登录器和 GM 工作台沿用 [Cec1c/PurpleMagic](https://github.com/Cec1c/PurpleMagic) 的桌面实现与操作习惯，发行名称和图标使用墨客品牌。

[登录器、GM 后台和内辅](https://github.com/MoKE-S/launcher-gm-qq962520537) · [游戏服和玩家网关](https://github.com/MoKE-S/90CN-qq962520537) · [GM 部署说明](gm/services/README.md) · [GM 热更新说明](gm/热更新说明.md) · [来源和许可](NOTICE.md)

**[客户端操作手册](OPERATIONS.md)** · [首次安装](OPERATIONS.md#1-首次安装与目录选择) · [更新与切换](OPERATIONS.md#6-维护者构建发布和切换) · [常见故障与处理](OPERATIONS.md#7-按提示排查)

## 源码入口

| 模块 | 主要源码 | 操作说明 |
| --- | --- | --- |
| 墨客登录器 | [Windows 入口](client/launcher/Bootstrap/main.cpp) · [Flutter 界面](client/launcher/Flutter/lib/main.dart) · [.NET 核心](client/launcher/Core/) | [构建、配置与更新](client/launcher/README.md) |
| 内辅 | [游戏助手](client/plugins/assist/Program.cs) · [快捷键](client/plugins/assist/Shortcuts.cs) | [安装与玩家操作](client/plugins/README.md) |
| GM 管理服务和索引工具 | [GMService 与 gmindex 的 Go 源码](gm/backend/) · [构建和配置脚本](gm/services/) | [管理服务说明](gm/services/README.md) |
| MokeGM 桌面端 | [WebView2 窗口](gm/desktop/MainForm.cs) | [连接和会话](gm/desktop/README.md) |
| GM 工作台网页 | [React 工作台](gm/web/src/App.tsx) · [深渊掉落](gm/web/src/pages/AbyssDrop.tsx) · [团本配置](gm/web/src/pages/RaidReward.tsx) | [网页构建](gm/web/README.md) · [功能与接口](gm/desktop/功能与接口.md) |

## 从源码构建

### Windows 登录器、内辅和 GM 界面

下载本仓库的 ZIP 并解压，或克隆本仓库。在 Windows x64 上使用 PowerShell 7.4 或更高版本，从仓库根目录运行 [Build.ps1](Build.ps1)。首次还原依赖需要相应软件源或本机缓存。

| 构建范围 | 所需工具 | 输出目录 |
| --- | --- | --- |
| 登录器和内辅 | .NET 8 SDK、支持 Dart 3.13.2 的 Flutter SDK、Visual Studio 2022 的 C++ 桌面开发组件、Windows SDK 和 CMake | `client/` |
| GM 桌面端和工作台网页 | .NET 8 SDK、Node.js 22.12 或以上、npm | `gm/desktop/`、`gm/web/dist/` |

以下命令构建表中全部模块。将 .\Game 换成含有配套 DNF.exe 的游戏目录。构建只读取该文件的摘要。输出路径请选择源码树外的新目录。请将 client/mo90.release.id 单独交给游戏服构建人员，同一发行的入口、app 和 xkr32 须配套使用。

~~~powershell
./Build.ps1 -GameDirectory .\Game -OutputDirectory (Join-Path $HOME 'Mo90-Tools-Build')
~~~

追加 `-Part client` 可单独构建登录器和内辅，追加 `-Part gm` 可单独构建 GM 桌面端和网页。登录器可用 `-ProfilePath` 指定网关生成的公开配置，也可在构建后单独提供。

### GM 管理服务和工作台网页

1. [服务端仓库](https://github.com/MoKE-S/90CN-qq962520537)只生成游戏服 `Mo90Server` 和玩家网关 `Mo90Gateway`。先按[服务端部署说明](https://github.com/MoKE-S/90CN-qq962520537/blob/main/部署说明.md)准备这两个程序和 `game.env`。两个仓库共用同一个私有目录，以下示例使用 `$HOME/mo90-private`。如已指定其他位置，请将 `private` 设为相同路径。
2. 在部署机安装 Go 1.26.5、Node.js 22.12 或以上和 npm。进入**本仓库根目录**，在 Bash 中构建 `GMService` 和 `gmindex`，再构建 GM 工作台网页。

~~~bash
private="$HOME/mo90-private"
sh gm/services/build.sh "$private/bin"
(cd gm/web && npm ci && npm run build)
~~~

3. 网页产物保留在**本仓库的 `gm/web/dist/`**，入口文件为 `gm/web/dist/index.html`，旁边有 `assets/` 和 `brand/`。GMService 的 `webRoot` 指向这个目录。请在同一 Bash 会话、本仓库根目录加载共用的配置。

~~~bash
source "$private/game.env"
~~~

4. 按[管理服务说明](gm/services/README.md)设置并导出 `MO90_GM_PASSWORD`，然后在本仓库根目录运行准备脚本。最后一个参数请替换为实际的 PVF 路径。

~~~bash
sh gm/services/prepare.sh "$private/bin" "$private/gm" "$HOME/mo90-assets/Script.pvf"
~~~

5. 按[管理服务说明](gm/services/README.md)完成管理凭据初始化并启动 GMService。按[网关说明](https://github.com/MoKE-S/90CN-qq962520537/blob/main/server/gateway/README.md)配置玩家网关、发布签名资源并取得公开的 `hub/profile.json`。

## 安装登录器和内辅

1. 在 Windows x64 上安装 .NET 8 Desktop Runtime x64。完整解压游戏到英文目录，例如 `D:\DNF90-Open`。把构建输出 `client` 中的 `墨客登录器.exe`、`launcher.id`、整个 `app` 和 `xkr32` 放在 `DNF.exe` 旁，补齐配套公开配置 `profile.json`。
2. 打开 `墨客登录器.exe`，选择游戏根目录，按提示先更新登录器再更新游戏资源。注册或登录玩家账号，选择频道和角色。进城后会在画面中央短暂显示开源声明。
3. 点击游戏右上角的金边「墨」字图标展开内辅。点击「收起 ×」可折叠面板。聊天时可按 `Alt+P` 暂停。[内辅快捷键和背包确认](client/plugins/README.md#玩家操作)

## 使用 GM 工作台

管理员单独保留 `gm/desktop/` 的完整输出，安装 x64 .NET 8 桌面运行时和 WebView2 Runtime，按 [GM 桌面端说明](gm/desktop/README.md)配置本机或远程管理连接。使用内置连接时，直接双击 `MokeGM.exe` 即可。

首次进入登录页时，请使用部署 GMService 时设置的初始访问 Token。如果已轮换，则使用最新值。桌面端不会在首次打开时生成或显示令牌。[首次登录与常见问题](OPERATIONS.md#5-管理员首次打开-gm) · [深渊与团本热更新](gm/热更新说明.md)

## 来源和许可

PurpleMagic 上游自有代码采用 [GPL-3.0-only](LICENSES/PurpleMagic-GPL-3.0.txt)。分发时请保留[来源、许可及修改说明](NOTICE.md)、[工作台第三方声明](gm/web/THIRD_PARTY_NOTICES.md)、[WebView2 声明](gm/desktop/licenses/WebView2-NOTICE.txt)及相应许可，并提供受 GPL 覆盖的完整对应源码。