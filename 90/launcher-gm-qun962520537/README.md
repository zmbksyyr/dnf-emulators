# launcher-gm-qq962520537

本版本是基于朱乃袜子团队二开修复的  
墨客开源，切勿倒卖。QQ 交流群 **962520537**

这里是墨客 90 社区版的**二号仓库**，提供 Windows 登录器、内辅、MokeGM 桌面端、GM 工作台网页、`GMService` 和 `gmindex` 源码。游戏服和玩家网关在[一号仓库 90CN-qq962520537](https://github.com/MoKE-S/90CN-qq962520537)。游戏本体、`DNF.exe` 和 `Script.pvf` 请另备有权使用的配套版本。登录器和 GM 工作台沿用 [Cec1c/PurpleMagic](https://github.com/Cec1c/PurpleMagic) 的桌面实现，发行名称和图标使用墨客品牌。

## 从这里开始

| 想做什么 | 操作入口 |
| --- | --- |
| 已拿到发行包，第一次进入游戏 | [安装与目录选择](OPERATIONS.md#1-首次安装与目录选择) · [从登录到进入城镇](OPERATIONS.md#2-从登录到进入城镇) · [内辅快捷键](client/plugins/README.md#玩家操作) |
| 更新 PVF 或收到手工替换包 | [PVF 升级与手动覆盖](OPERATIONS.md#pvf-升级与手动覆盖) · [登录器运行流程](client/launcher/README.md#网关与运行流程) |
| 自己编译、发布或回退 | [从源码构建](#从源码构建) · [维护者操作](OPERATIONS.md#6-维护者构建发布和切换) · [服务端发布清单](https://github.com/MoKE-S/90CN-qq962520537/blob/main/server/gateway/README.md#4-自建内容源) |
| 部署和使用 GM | [GM 服务](gm/services/README.md) · [桌面端连接](gm/desktop/README.md) · [管理员首次登录](OPERATIONS.md#5-管理员首次打开-gm) · [深渊与团本热更新](gm/热更新说明.md) |
| 登录、频道或内辅异常 | [客户端提示与排查](OPERATIONS.md#7-按提示排查) · [服务端日志定位](https://github.com/MoKE-S/90CN-qq962520537/blob/main/部署说明.md#5-常见问题与日志) |

## 安装登录器和内辅

1. 在 Windows x64 安装 **.NET 8 Desktop Runtime x64**。将完整游戏解压到可写的英文目录，保留发行包中的原始文件名。直接拿到发行包的玩家无需安装开发工具。
2. 从 `client` 构建输出复制 `墨客登录器.exe`、`launcher.id`、完整的 `app` 和 `xkr32`，与 `DNF.exe` 和 `Script.pvf` 放在同一层。把对应区服的公开配置 `profile.json` 放在登录器旁。整包已有这些文件时保留配套版本。
3. 双击根目录的 `墨客登录器.exe`，点「更改」，选择直接包含 `DNF.exe` 的目录。按提示先完成登录器更新，等登录器重新打开，再完成游戏资源更新。注册或登录玩家账号后选频道、选角色，进入城镇。登录器可最小化到托盘。
4. 进城后画面中央会短暂显示开源声明。点击右上角金边「墨」字图标展开内辅，点击「收起 ×」折叠，聊天时可用 `Alt+P` 暂停。完整操作见[内辅说明](client/plugins/README.md)。

## 更新 Script.pvf

**优先使用自动更新。** 退出游戏后重新打开配套登录器，等它获取当前区服发布的签名启动文档，按提示完成更新。管理员选择仅更新 PVF 时，登录器只下载 `Script.pvf`。登录器仍核对现有 `DNF.exe` 的摘要，若提示 EXE 不匹配，请换用该区服配套的客户端。

### 收到手工替换包时

以下路径针对登录器与游戏同目录、已初始化的默认便携标准模式。替换前退出游戏并从系统托盘正常退出登录器，备份原有文件。手工包应包含下列三项。

| 文件 | 应用位置与要求 |
| --- | --- |
| `Script.pvf` | 游戏根目录。使用本次最终发布的文件 |
| `profile.json` | 登录器根目录。保留同服原有入口、证书指纹、更新公钥和 EXE 指纹，`PvfSha256` 与已发布版本一致 |
| `.purplemagic/state/standard/bootstrap.json` | 已初始化的状态目录。取自同一网关的 `/launcher/v2/bootstrap.json`，确认签名有效后保留原始内容，勿手改摘要或序号 |

- **全新安装**先放好前两项和完整的登录器、游戏文件，正常启动一次，等待登录器创建 `.purplemagic/.data-root.json` 并自动获取签名文档。首次运行前直接解压整个手工包，会留下非空但没有归属标记的目录，登录器可能拒绝使用。
- **已有安装**优先让登录器自动取回同服签名文档。确需手动覆盖时，按[详细步骤](OPERATIONS.md#pvf-升级与手动覆盖)放入同一批文件，保留原有归属标记。其他安装模式按实际状态目录操作。完成后重新打开根目录的登录器。

### 维护者怎样发布

服务端按[原地更换 PVF](https://github.com/MoKE-S/90CN-qq962520537/blob/main/部署说明.md#现有部署原地更换-pvf)同步游戏服文件、GM 索引和配置。资源清单保留 `client/DNF.exe` 的校验记录，设 `Downloadable=false`。`client/Script.pvf` 设 `Downloadable=true`。同一来源和发布频道递增 `Sequence`，重新签名并在 Hub 检查、确认发布。回退到旧内容也要使用更大的资源序号。

登录器应用更新独立使用递增的版本号，更新包只覆盖 `app` 内容。切换完整发行、换服或更换入口证书时，请按[维护者手册](OPERATIONS.md#6-维护者构建发布和切换)交付对应文件。手工包只取所需的签名文档，切勿复制整份 `.purplemagic`、用户会话、管理工具或日志。

## 使用 GM 工作台

管理员单独保留 `gm/desktop/` 的完整输出，安装 .NET 8 Desktop Runtime x64 和 WebView2 Runtime，按 [GM 桌面端说明](gm/desktop/README.md)配置连接。使用内置连接时直接双击 `MokeGM.exe`。首次进入登录页时，使用部署 `GMService` 时设置的初始访问 Token。若已轮换，使用最新值。桌面端不会在首次打开时生成或显示令牌。

在「玩家管理」中打开「深渊掉落」或「团本配置」。深渊设置作用于后续掉落结算，团本设置作用于下次多人开团。操作步骤见[热更新说明](gm/热更新说明.md)。

## 常见问题

| 现象 | 先处理什么 |
| --- | --- |
| 迁移后仍提示旧目录无效 | 从新位置直接打开根目录登录器，重新选择游戏目录，并同步修改快捷方式的「目标」和「起始位置」 |
| 一直提示待更新 | 检查登录器是否已重启、目录是否正确、当前区服和发布频道是否匹配。维护者核对 Hub 已发布的序号和 PVF 摘要 |
| 能看公告，连接频道失败 | 公告走 HTTPS，频道使用独立入口。服务端冷启动会先加载 PVF 和装备合成目录，等维护者确认游戏服已就绪、引导和频道均可用后再登录 |
| 内辅没有出现 | 确认使用完整的 `xkr32` 目录和 x64 桌面运行时。等主窗口出现并进城，再尝试窗口化或无边框模式，无需手动启动第二份助手 |
| GM 已连接但工作台空白 | 先确认 WebView2 运行时已安装，再由维护者确认 `webRoot` 能读到完整的 `gm/web/dist` |

更多问题见[客户端操作手册](OPERATIONS.md)。如需报告问题，提供失败阶段、错误码和脱敏后的提示，不公开完整诊断包。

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

以下命令构建表中全部模块。将 `.\Game` 换成包含配套 `DNF.exe` 的游戏目录，构建只读取该文件的摘要。输出位置选源码树外的新目录。

~~~powershell
./Build.ps1 -GameDirectory .\Game -OutputDirectory (Join-Path $HOME 'Mo90-Tools-Build')
~~~

追加 `-Part client` 可单独构建登录器和内辅，追加 `-Part gm` 可单独构建 GM 桌面端和网页。登录器可用 `-ProfilePath` 指定网关生成的公开配置，也可在构建后单独提供。

整仓构建后，将 `<输出目录>/client/mo90.release.id` 单独交给游戏服构建人员。单独运行[登录器构建脚本](client/launcher/README.md#windows-构建)时，该文件位于登录器输出根目录。发布给玩家时只交付配套的运行文件和公开配置。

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

## 来源和许可

PurpleMagic 上游自有代码采用 [GPL-3.0-only](LICENSES/PurpleMagic-GPL-3.0.txt)。分发时请保留[来源、许可及修改说明](NOTICE.md)、[工作台第三方声明](gm/web/THIRD_PARTY_NOTICES.md)、[WebView2 声明](gm/desktop/licenses/WebView2-NOTICE.txt)及相应许可，并提供受 GPL 覆盖的完整对应源码。
