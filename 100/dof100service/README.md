# DNF100 本地服务端（S9A1 / Server100）

面向 WeGame DNF100 37.9.13 客户端的本地学习与测试服务端，包含 **.NET 10 服务端、SQLite 存档、DNF 控制台、控制台内置的精简启动器、资源兼容工具和客户端测试插件源码**。

当前主线把“启动客户端 → 角色选择 → 进入城镇 → 传送门切区”所需的原生链路收进仓库：`DNF控制台` 内置精简启动器，TCLS（5 个调用点）、回环频道和 native-notify 补丁均由控制台自身完成；不再启动成品 `ClientHost`，也不再加载或分发 `DNF100CN.Launcher.Kernel.dll`。

## 单机和多账号共用 players.sqlite3

日常存档在 `dist\Server\runtime\data\players.sqlite3`。控制台的单机、局域网与公网都采用注册账号登录，共用这个游戏库。新版首次启动会在缺少该文件时读取旧库，已有成品服存档则直接使用。用 `dist\存档快照.cmd` 可以分别取出两边已提交的完整主文件。停服复制、认证和兼容范围见[存档使用说明](Docs/OfflineMaintenance.md#直接使用成品存档)。网页 GM 可以按 UID 查账号、按 CID 查角色。

## 最近维护

- **控制台 v4.1.0**：账号行可直接进入游戏、点星标切换默认账号。网页 GM 增加访问密码（明文，可随时改），端口默认 5700、可修改。控制台可生成一次性 CDK，玩家通过登录器选角色兑换，复用 GM 邮件并在投递后播报。分发时把通用 `DNF100登录器.exe` 和该服的 `DNF100登录器.dnfconfig` 放在一起。
- **三合一控制台 v4.0.0（2026-12-25）**：控制台、精简登录器、外网登录器合成一套源码，界面重做。单机、局域网、公网各一页，联机时直接制作发给玩家的登录器；旧的 `Login\` 目录已删除。用法见 [Console/README.md](Console/README.md)。

- **控制台 v4 重构 + 一键编译成品**：根目录 [BUILD.bat](BUILD.bat) 直接生成成品目录 `dist\`（`DNF控制台.exe` + `Console\` + `Server\`），目标机器不用装 .NET。控制台改为原生 WinForms（左菜单右内容），服务端路径自动识别、客户端只需选文件夹；点“GM 工具”用默认浏览器打开网页 GM。旧控制台、旧 PUBLISH 发布流程、`Local-Run`/`Launcher-UI` 启动链已归档到 `100banben/_archive/S9A1-console-20261215`。
- **控制台 v3.0 合并登录器**：控制台独立放在 [Console](Console/README.md)，启停服务端、本机单机 / 开服（局域网·外网）/ 连接服务器三种模式、账号注册登录、内嵌网页 GM、调试都在一个窗口；旧 `DnfConsole`、`DnfLogin`、`ClientTools/LauncherUI` 已归档到 `100banben/_archive/S9A1-launcher-20261215`。
- **控制台 v2.5.0 内置精简启动器**：源码与 payload 位于 `Console/src/Shared/Launcher/`（原 `DnfConsole/MiniLauncher/`）；启动游戏时控制台用隐藏 `--launcher` 模式拉起同一份 `DnfConsole.dll`，界面删除了“精简版启动器 DLL”路径设置，不再需要外部 `MiniLauncher.dll`。
- **去掉成品 Kernel DLL 依赖**：native-notify 以 11 个可执行块和 39 处代码改写内嵌；仓库不再附带 `DNF100CN.Launcher.Kernel.dll`；`ClientHost`、`ClientEnhancement`、`DnfCapture` 均不启动。
- **合并上游 B 小队改动**：100 原生客户端对齐、原生 codec、协议/入口/资产修正，以及公共 `main` 的 `sk.dat`、`Client100Profile.json` 资源同步。
- **验证**：控制台 v2.5.0 构建 0 警告 0 错误；本机集成启动日志显示 TCLS/回环安装成功、检测到 `10019` 连接、内置 native-notify 写入 `blocks=11 patches=39`、启动器退出码 0，DNF 进程未加载 Kernel DLL。

完整改动、验证记录和提交清单见 [CHANGELOG.md](CHANGELOG.md)。

## 快速开始

### 环境

- Windows x64。
- .NET 10 SDK、Windows PowerShell 5.1；首次编译需要访问 NuGet。Git 可选：有 Git 仓库时构建身份记录提交/树哈希；没有 Git（或下载源码 ZIP）时按源码文件内容摘要生成构建身份，不影响编译和启动。
- 匹配的完整客户端：当前固定为 WeGame DNF100 37.9.13。启动器校验 `DNF.exe`、`DNFBase.dll`、`TenProxy.dll`，固定哈希见[内置启动器说明](Console/src/Shared/Launcher/README.md)。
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

云服务器需在安全组/NAT 放通同一 UDP 范围并保持端口映射不变；防火墙规则需要自己建，控制台不会修改。日常开服直接用控制台“公网”页，见 [Console/README.md](Console/README.md)；从控制台启动时，监听地址、公网 IP 和白名单以“公网”页为准。可在 `Server/config/local.json` 追加（示例）：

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

`RelayBindAddress`/`RelayAdvertisedAddress` 留空时分别跟随 `Server:Address`/`Server:AdvertisedAddress`。`PublicAreas` 留空=所有城镇区域互见；填写如 `["38/0","39/0","54/1"]` 后仅这些公开区域互见（队友仍保留队伍身份）。若真机确认 ACK1 偏移 5 不能改为每连接路由键，可临时设 `"DynamicRoutingKey": false` 回退固定键。普通副本由队长带队进图，希洛克/奥兹玛同一小队、魔界/流放/黑鸦组队也会一起进图；智慧、风暴航路等特殊副本仍只能单人。组队范围与待验项见 [Entry 模块](Docs/Modules/Entry-02.md#城镇互见与普通组队)。

### 启动

1. 双击仓库根目录 [BUILD.bat](BUILD.bat)，得到 `dist\` 成品目录（可以整个复制到别处用）。
2. 双击 `dist\DNF控制台.exe`（需要管理员权限，会弹 UAC）。
3. 首次选择客户端目录，注册账号。升级时原单机角色会自动转到独立注册账号，保留 UID 和角色 ID。
4. 单机页下拉选择账号，点“进入游戏”自动开服登录。也可在“账号角色”页启动、设置默认账号、右键修改账号或密码。
5. “停止服务器”只停服务端（先保存存档）；“停止游戏进程”单独结束 DNF.exe。

控制台用法见 [Console/README.md](Console/README.md)。**GM 工具** 连接运行中的 S9A1，成功写入会直接保存。**GM 完整版** 使用本机成品组件，在隔离副本上打开原版网页。可以只保存副本，或停服后确认写回本服整库。完整版本依赖同级 `service100`、本地资源及 .NET 10 运行时。入口、存档路径和功能边界见 [GM 使用说明](Server/GmWeb/README.md)。

启动器在独立子进程中运行（`DNF控制台.exe --launcher <客户端目录>`），不会阻塞控制台界面；详细日志在 `dist\Console\minilauncher.log`。单机调试可对第二个不同的注册账号请求启动新窗口，不允许重复登录当前账号。

> `Tool/Commands` 流程仍保留用于测试、抓包和排查；日常入口只有 `BUILD.bat` 和成品里的 `DNF控制台.exe`。

## 内置精简启动器

控制台把精简启动器直接编入自身，源码与 payload 位于：

- `Console/src/Shared/Launcher/Program.cs`、`NativeNotify.cs`、`NativeNotifyPayload.cs`
- `Console/src/Shared/Launcher/native-notify-blocks.bin`（作为程序集嵌入资源）

启动器只做“能进游戏并正常切换城镇/区域”所需的最小改动：

- 校验固定客户端三个文件，使用匹配客户端的启动票据和环境变量启动 `DNF.exe`。
- 在 DNF 进程内安装 5 个 TCLS 字段桩（`0x2FB6E15` / `0x2FB6E2A` / `0x2FB6E39` / `0x2FB6E49` / `0x2FB6FD5`）。
- 将 `DNF.exe+0x364736F` 的回环频道排除分支改成 NOP，放行 `127.0.0.2` 频道。
- 检测到 DNF 连接 `10019` 后安装内置 native-notify：分配 11 个可执行块（合计 57,344 字节），改写 39 处代码；主挂钩点为 `0x3A5EE2B → 0x155000000`。
- 不启动成品 `ClientHost`、`ClientEnhancement`、`DnfCapture`，不加载或依赖 `DNF100CN.Launcher.Kernel.dll`。

> 兼容性边界：native-notify 的 11 个块和 39 处改写，是在固定 WeGame 客户端上由成品 Kernel 实际写出的结果导出后内嵌的 payload，不是逐行重写的独立实现；客户端版本变化后必须重新导出并更新固定哈希。完整地址表、校验和、来源说明见[内置启动器说明](Console/src/Shared/Launcher/README.md)。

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

构建输出位于 `Server/artifacts`。可用 `TEST.bat --group <组>` 或 `--case '<用例名称子串>'` 选择用例；`--list` 查看用例，`--rerun-failed '<JSON报告路径>'` 复跑失败项。

成品（控制台 + 服务端 + GM）统一用根目录 [BUILD.bat](BUILD.bat) 生成到 `dist\`，版本号为“日期_当天第几次编译”；详见[程序包分发](Docs/Distribution.md)。

## 目录结构

| 路径 | 内容 |
| --- | --- |
| `Server/src`、`Server/tests` | 服务端五项目源码与测试 |
| `Server/Data` | 频道脚本、`sk.dat`、资源解码配置及清单；`Script.pvf` 由本地补齐 |
| `BUILD.bat` | 一键编译成品到 `dist\` |
| `Console` | 三合一控制台和玩家登录器源码（开服、进游戏、制作登录器、账号、自动更新） |
| `Console/src/Shared/Launcher` | 控制台内置的精简启动器源码、补丁表和 native-notify payload |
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

旧登录器/一键启动流程和仓库详细说明见 [开始使用.md](开始使用.md)、[Docs/README.md](Docs/README.md)。
