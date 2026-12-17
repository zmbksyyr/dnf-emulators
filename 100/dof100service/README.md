# DNF100 本地服务端（S9A1 / Server100）

面向 WeGame DNF100 37.9.13 客户端的本地学习与测试服务端，包含 **.NET 10 服务端、SQLite 存档、DNF 控制台、控制台内置的精简启动器、资源兼容工具和客户端测试插件源码**。

当前主线把“启动客户端 → 角色选择 → 进入城镇 → 传送门切区”所需的原生链路收进仓库：`DNF控制台` 内置精简启动器，TCLS（5 个调用点）、回环频道和 native-notify 补丁均由控制台自身完成；不再启动成品 `ClientHost`，也不再加载或分发 `DNF100CN.Launcher.Kernel.dll`。

## 单机和多账号共用 players.sqlite3

日常存档在 `dist\Server\runtime\data\players.sqlite3`。本机免登录和账号登录都读写这一个游戏库。新版首次启动会在缺少该文件时读取旧库，已有成品服存档则直接使用。用 `dist\存档快照.cmd` 可以分别取出两边已提交的完整主文件。停服复制、认证和兼容范围见[存档使用说明](Docs/OfflineMaintenance.md#直接使用成品存档)。网页 GM 可以按 UID 查账号、按 CID 查角色。

## 最近维护（2026-12-14 ~ 2026-12-16）

- **控制台 v4 重构 + 一键编译成品**：根目录 [BUILD.bat](BUILD.bat) 直接生成成品目录 `dist\`（`DNF控制台.exe` + `Console\` + `Server\`），目标机器不用装 .NET。控制台改为原生 WinForms（左菜单右内容），服务端路径自动识别、客户端只需选文件夹；点“GM 工具”用默认浏览器打开网页 GM。旧控制台、旧 PUBLISH 发布流程、`Local-Run`/`Launcher-UI` 启动链已归档到 `100banben/_archive/S9A1-console-20261215`。
- **控制台 v3.0 合并登录器**：控制台独立放在 [Console](Console/README.md)，启停服务端、本机单机 / 开服（局域网·外网）/ 连接服务器三种模式、账号注册登录、内嵌网页 GM、调试都在一个窗口；旧 `DnfConsole`、`DnfLogin`、`ClientTools/LauncherUI` 已归档到 `100banben/_archive/S9A1-launcher-20261215`。
- **控制台 v2.5.0 内置精简启动器**：源码与 payload 位于 `Console/src/MiniLauncher/`（原 `DnfConsole/MiniLauncher/`）；启动游戏时控制台用隐藏 `--launcher` 模式拉起同一份 `DnfConsole.dll`，界面删除了“精简版启动器 DLL”路径设置，不再需要外部 `MiniLauncher.dll`。
- **去掉成品 Kernel DLL 依赖**：native-notify 以 11 个可执行块和 39 处代码改写内嵌；仓库不再附带 `DNF100CN.Launcher.Kernel.dll`；`ClientHost`、`ClientEnhancement`、`DnfCapture` 均不启动。
- **合并上游 B 小队改动**：100 原生客户端对齐、原生 codec、协议/入口/资产修正，以及公共 `main` 的 `sk.dat`、`Client100Profile.json` 资源同步。
- **验证**：控制台 v2.5.0 构建 0 警告 0 错误；本机集成启动日志显示 TCLS/回环安装成功、检测到 `10019` 连接、内置 native-notify 写入 `blocks=11 patches=39`、启动器退出码 0，DNF 进程未加载 Kernel DLL。

完整改动、验证记录和提交清单见 [CHANGELOG.md](CHANGELOG.md)。

## 快速开始

### 环境

- Windows x64。
- .NET 10 SDK、Windows PowerShell 5.1；首次编译需要访问 NuGet。Git 可选：有 Git 仓库时构建身份记录提交/树哈希；没有 Git（或下载源码 ZIP）时按源码文件内容摘要生成构建身份，不影响编译和启动。
- 匹配的完整客户端：当前固定为 WeGame DNF100 37.9.13。启动器校验 `DNF.exe`、`DNFBase.dll`、`TenProxy.dll`，固定哈希见[内置启动器说明](Console/src/MiniLauncher/README.md)。
- `Script.pvf`：Git 不提供。放在 `Server/Data/Pvf/Script.pvf` 时 BUILD.bat 会带进成品；没有也行，成品控制台第一次启动服务端时会从客户端文件夹复制。本地 PVF 可以自行修改，但禁止重新加入 Git。

### 服务端配置

成品的 `dist\Server\config\local.json` 第一次编译时由 [local.example.json](Server/config/local.example.json) 生成，之后不会被覆盖。本机方案要求保留以下关键字段（模板里已经带上）：

```json
{
  "Server": {
    "AliasAddresses": ["127.0.0.2"],
    "ChannelAddressWidth": 32,
    "NativeGameCodec": true
  }
}
```

`AliasAddresses=["127.0.0.2"]`、`ChannelAddressWidth=32`、`NativeGameCodec=true` 与内置启动器的客户端票据、频道选择及原生包体配套；改回旧的 plaintext/16 字节方案后启动器不能工作。编辑时保留文件中的其他配置。

### 外网组队与 UDP

组队/城镇互见仅在 `Gameplay:LocalAccountEnabled=true`、`Server:NativeGameCodec=true` 且 `Party:Enabled=true`（默认）时启用；单机旧兼容路径不改变原有流量。外网开服还需要 `Server:RemoteAccess=true`、`Server:Address=0.0.0.0`、`Server:AdvertisedAddress=<公网IP>`、`Server:HttpPort=7000`，并放通以下端口：

- TCP：`7000`（HTTP 登录）、`7001`（频道）、`10019`（城镇）及启用的其它频道端口；
- UDP：`12311-12312`（NoPack 探测）与 `30000-30499`（服务端组队中继，默认端口池）。

云服务器需在安全组/NAT 放通同一 UDP 范围并保持端口映射不变；Windows 主机模式可由控制台“防火墙放行”同时创建 TCP 与 UDP 规则。可在 `Server/config/local.json` 追加（示例）：

```json
{
  "Party": {
    "Enabled": true,
    "EnableUdp": true,
    "RelayPortBase": 30000,
    "RelayPortCount": 500,
    "ProbeFirstPort": 12311,
    "ProbeSecondPort": 12312,
    "RelayBindAddress": "0.0.0.0",
    "RelayAdvertisedAddress": "<公网IP>",
    "PublicAreas": [],
    "InvitationSeconds": 30,
    "RequireSameSourceAddress": true,
    "DynamicRoutingKey": true
  }
}
```

`RelayBindAddress`/`RelayAdvertisedAddress` 留空时分别跟随 `Server:Address`/`Server:AdvertisedAddress`。`PublicAreas` 留空=所有城镇区域互见；填写如 `["38/0","39/0","54/1"]` 后仅这些公开区域互见（队友仍保留队伍身份）。若真机确认 ACK1 偏移 5 不能改为每连接路由键，可临时设 `"DynamicRoutingKey": false` 回退固定键。多人共享副本尚未接入，队伍内 `C15/C16` 会收到失败提示；组队范围与待验项见 [Entry 模块](Docs/Modules/Entry.md#城镇互见与普通组队)。

### 启动

1. 双击仓库根目录 [BUILD.bat](BUILD.bat)，得到 `dist\` 成品目录（可以整个复制到别处用）。
2. 双击 `dist\DNF控制台.exe`（需要管理员权限，会弹 UAC）。
3. 点“▶ 启动服务器”，等状态变成“运行中”。勾选“服务器启动后自动进游戏”则就绪后直接拉起游戏。
4. 点“进入游戏”：第一次会让你选客户端所在文件夹，控制台自己在里面找 `DNF.exe`。服务端没开时会先问是否启动。
5. “停止服务器”只停服务端（先保存存档）；“停止游戏进程”单独结束 DNF.exe。

控制台用法见 [Console/README.md](Console/README.md)。服务器就绪后，点“GM 工具”用默认浏览器打开 Host 提供的本机网页 GM（监听随机回环端口，地址记录在 `Server/runtime/gm-web.json`）。当前可查看角色、进度、背包、邮件和任务，按 PVF 目录检索并经现有邮件通道发放装备/物品（装备可设强化与武器锻造），以及调整金币/点券；在线角色还可接受、放弃、取消完成任务，进行无奖励完成或连锁任务操作，调整等级或累计经验，调整可用 SP/TP，重置今日疲劳或洗点。它不直接修改玩家库，未接入的成品服 GM 页面会被隐藏。完整边界见 [GM 说明](Docs/Modules/Gm.md#网页-gm-控制台)。

启动器在独立子进程中运行（`DNF控制台.exe --launcher <客户端目录>`），不会阻塞控制台界面；详细日志在 `dist\Console\minilauncher.log`。控制台发现已有 DNF 进程时会拒绝重复启动。

> `Tool/Commands` 流程仍保留用于测试、抓包和排查；日常入口只有 `BUILD.bat` 和成品里的 `DNF控制台.exe`。

## 内置精简启动器

控制台把精简启动器直接编入自身，源码与 payload 位于：

- `Console/src/MiniLauncher/Program.cs`、`NativeNotify.cs`、`NativeNotifyPayload.cs`
- `Console/src/MiniLauncher/native-notify-blocks.bin`（作为程序集嵌入资源）

启动器只做“能进游戏并正常切换城镇/区域”所需的最小改动：

- 校验固定客户端三个文件，使用匹配客户端的启动票据和环境变量启动 `DNF.exe`。
- 在 DNF 进程内安装 5 个 TCLS 字段桩（`0x2FB6E15` / `0x2FB6E2A` / `0x2FB6E39` / `0x2FB6E49` / `0x2FB6FD5`）。
- 将 `DNF.exe+0x364736F` 的回环频道排除分支改成 NOP，放行 `127.0.0.2` 频道。
- 检测到 DNF 连接 `10019` 后安装内置 native-notify：分配 11 个可执行块（合计 57,344 字节），改写 39 处代码；主挂钩点为 `0x3A5EE2B → 0x155000000`。
- 不启动成品 `ClientHost`、`ClientEnhancement`、`DnfCapture`，不加载或依赖 `DNF100CN.Launcher.Kernel.dll`。

> 兼容性边界：native-notify 的 11 个块和 39 处改写，是在固定 WeGame 客户端上由成品 Kernel 实际写出的结果导出后内嵌的 payload，不是逐行重写的独立实现；客户端版本变化后必须重新导出并更新固定哈希。完整地址表、校验和、来源说明见[内置启动器说明](Console/src/MiniLauncher/README.md)。

## 功能范围

服务端已接入账号、角色创建与选择、城镇/频道/传送、技能与任务、装备/背包/仓库/商店/邮件、初始装备、主线与多个副本流程，并通过原生 codec 与客户端对齐。当前逐项状态和未完成项见[功能状态](Docs/Features.md)。

- **协议**：原生游戏 codec（`Serve100.Protocol/Native`，按 `op%14` 分派 14 种分组加密）、频道别名监听、32 字节频道 IPv4 字段、原生协议包体；见[协议依据](Docs/Protocol.md)。
- **控制台/启动器**：见上；控制台同时提供服务端编译、启停、状态检测和日志。
- **扩展能力**：原登录器/客户端工具链仍包含 QuickTest100 测试插件与 GM 聊天桥接；内置精简启动器只负责最小启动和切区补丁，不加载它们。详见下文和对应文档。
- **成品**：BUILD.bat 生成自包含 Windows x64 成品目录，详见[程序包分发](Docs/Distribution.md)。

## 扩展能力：测试插件与 GM（原登录器/客户端工具）

> 内置精简启动器不加载 `ClientEnhancement`、`DnfCapture`、QuickTest100 或 GM 聊天桥接。需要以下功能时，使用原登录器/客户端工具流程（`Tool/Commands` 或兼容的 `DNF100Launcher`），并确认客户端版本与文件校验匹配。

### QuickTest100

测试插件提供怪物秒杀与移速调整。安装版本后，通过原登录器加载；每次加载后两项功能默认关闭：

| 按键 | 功能 |
| --- | --- |
| 单独 Insert（Ins） | 开关自动秒杀当前及后续房间已确认的敌对怪物；保留友方与未确认对象。 |
| 单独反引号 <code>`</code>（Esc 下方、数字 1 左侧） | 开关城镇移速 ×5、副本移速 ×3；换场景自动调整；再按恢复。 |

按住按键不会反复切换；后台输入以及 Ctrl、Shift、Alt、Win 组合键不触发。`Ctrl+Insert`、`Home`、`Ctrl+Home` 保留原游戏行为。状态与异常显示在游戏右侧系统消息页，前缀为 `[测试插件]`；可用 `.\Tool\Commands\QUICKTEST_LOG.bat` 查看日志。源码与安装说明见 [Plugins/QuickTest100](Plugins/QuickTest100/README.md)。

### GM 命令

GM 默认关闭。在 `Server/config/local.json` 的 `Gameplay` 对象中加入 `GmAccounts`（保留其他配置）：

```json
{
  "Gameplay": {
    "GmAccounts": ["local"]
  }
}
```

保存后重新启动服务端与客户端。使用支持 GM 桥接的原登录器进入角色后，按 **Enter** 打开聊天框，输入以下命令并发送（物品 ID、任务 ID 等替换为当前 PVF 的数值 ID）：

| 命令 | 说明 |
| --- | --- |
| `//item 物品ID [数量]` | 发放支持的物品；数量省略时为 1。要求城镇就绪，仍检查包格、堆叠和负重。 |
| `//quest 任务ID` | 强制接取已知且支持的任务，跳过等级与前置条件；仍检查职业分支和活动任务容量。 |
| `//questclear2 任务ID` | 写入任务完成标记并移除对应活动任务；不补发奖励、不扣交付材料。 |
| `//apc 编号 [等级] [阵营]` | 副本中召唤 APC；等级默认当前人物等级，阵营默认友方。 |
| `//kill` | 清除当前房间活怪，沿正常流程处理经验、掉落和任务进度；一次性命令。 |

未知 ID、不支持的特殊物品/任务、职业不匹配、空间不足或场景不符会被拒绝。详细权限与限制见 [GM 说明](Docs/Modules/Gm.md)。

## 编译、测试与发布

```powershell
.\Tool\Commands\BUILD.bat
.\Tool\Commands\TEST.bat
.\Tool\Commands\CHECK.bat
.\Tool\Commands\START_SERVER.bat
```

构建输出位于 `Server/artifacts`。普通修复可用 `TEST.bat --group <组>` 或 `--case '<用例名称子串>'` 运行受影响回归；`--list` 查看用例，`--rerun-failed '<JSON报告路径>'` 复跑失败项。缓存与构建说明见 [Testing](Docs/Testing.md)、[CONTRIBUTING](CONTRIBUTING.md) 和 [AGENTS](AGENTS.md)。

成品（控制台 + 服务端 + GM）统一用根目录 [BUILD.bat](BUILD.bat) 生成到 `dist\`，版本号为“日期_当天第几次编译”；详见[程序包分发](Docs/Distribution.md)。

## 目录结构

| 路径 | 内容 |
| --- | --- |
| `Server/src`、`Server/tests` | 服务端五项目源码与测试 |
| `Server/Data` | 频道脚本、`sk.dat`、资源解码配置及清单；`Script.pvf` 由本地补齐 |
| `BUILD.bat` | 一键编译成品到 `dist\` |
| `Console` | DNF 控制台源码（启停服务端、进游戏、账号、GM 入口） |
| `Console/src/MiniLauncher` | 控制台内置的精简启动器源码、补丁表和 native-notify payload |
| `ClientTools` | 原 `DNF100Launcher`、资源兼容工具等源码 |
| `Tool` | 编译、启停、抓包和发布工具 |
| `Plugins/QuickTest100` | 客户端测试插件源码 |
| `Docs` | 配置、协议、模块、测试和分发文档 |
| `CHANGELOG.md` | 最近维护与版本改动记录 |

## 资源与仓库范围

- 本仓库不提供 `Script.pvf`，也不提供游戏客户端、玩家存档、编译产物、本机配置或原始抓包。
- Git 仅跟踪[资源清单](Server/Data/resource-manifest.json)中 `IncludedInGit=true` 的三个运行资源：`Server/Data/channel_info.etc`、`Server/Data/Pvf/sk.dat`、`Server/Data/Pvf/Client100Profile.json`。修改这些资源时须同步清单和兼容性验证。
- 控制台与内置启动器不加载成品 DLL；仓库不再附带 `DNF100CN.Launcher.Kernel.dll`。
- 主分支为 `main`；当前公开仓库为 [nnlt/dof100service](https://gitee.com/nnlt/dof100service)。
- 资源来源、许可状态和第三方通知见 [Docs/BundledResources.md](Docs/BundledResources.md)、[LICENSE_STATUS.md](LICENSE_STATUS.md)、[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。

## 使用说明与免责声明

本项目由少数技术爱好者基于学习、研究与兴趣自发编写，仅在小范围内开展学习交流，不主动面向社会公众推广、传播。项目仅供个人在本机环境中进行单机学习与测试，不提供公网联机、对外运营或面向公众的在线游戏服务；程序所需的本机通信及构建依赖下载不属于上述对外服务。

本项目完全免费，不开展收费、销售、付费服务或其他商业经营活动，不以直接或间接营利为目的。请勿将本项目用于商业运营、收费服务或未经授权的对外传播。

涉及的游戏名称、商标、客户端、素材及其他第三方内容，其权利归相应权利人所有。本项目不代表相关权利人，亦不因本声明取得或授予任何第三方内容的使用、复制或传播许可。使用者应依法取得所需资源及相应使用权，并遵守适用法律与许可条款；项目许可状态及来源说明见 [LICENSE_STATUS](LICENSE_STATUS.md) 和[第三方来源与通知](THIRD_PARTY_NOTICES.md)。

本项目属于实验性软件，按现状提供，在法律允许范围内不对其稳定性、适用性或无错误运行作出保证。学习、免费及非商业用途不当然构成合法使用或免责依据；各方应依法就自身行为承担相应责任。本声明不排除或限制法律规定不得免除的责任，其效力以适用法律及实际事实为准。

旧登录器/一键启动流程和仓库详细说明见 [开始使用.md](开始使用.md)、[Docs/README.md](Docs/README.md)；开发与合入约定见 [AGENTS.md](AGENTS.md) 和 [CONTRIBUTING.md](CONTRIBUTING.md)。
