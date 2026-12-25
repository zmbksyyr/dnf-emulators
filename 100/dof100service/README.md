# DNF100 本地服务端（S9A1 / Server100）

面向 WeGame DNF100 37.9.13 客户端的本地学习与测试服务端，包含 .NET 10 服务端、SQLite 存档和[三合一控制台 v4](Console/README.md)。

日常使用从 `dist\DNF控制台.exe` 开始。首次构建和本机开服见[开始使用](开始使用.md)。控制台与玩家登录器共用 [Console/src/Shared](Console/src/Shared) 中的代码。

## 单机和多账号共用 players.sqlite3

日常存档在 `dist\Server\runtime\data\players.sqlite3`。本机免登录和账号登录都读写这一个游戏库。新版首次启动会在缺少该文件时读取旧库，已有成品服存档则直接使用。用 `dist\存档快照.cmd` 可以分别取出两边已提交的完整主文件。停服复制、认证和兼容范围见[存档使用说明](Docs/OfflineMaintenance.md#直接使用成品存档)。网页 GM 可以按 UID 查账号、按 CID 查角色。

版本改动与历史验证记录见 [CHANGELOG.md](CHANGELOG.md)。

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

从[控制台](Console/README.md)的「公网」页启动时，控制台会尝试通过 Windows 防火墙放行服务端。云安全组和路由器端口映射需另行配置。服务端的组队配置示例如下。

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

1. 双击根目录 [BUILD.bat](BUILD.bat)，生成 `dist\` 成品目录。已有最新成品可跳过此步。
2. 打开 `dist\DNF控制台.exe`，首次使用时确认游戏文件夹。
3. 在「单机」页选择 `local`，点「进入游戏」自动开服。只调试服务端时点「仅启动服务器」。
4. 联机时在「局域网」或「公网」页启动服务器，再点「制作登录器」。生成的 `DNF100登录器.exe` 位于 `dist\登录器\局域网\` 或 `dist\登录器\公网\`。
5. 退出时可分别选择「关闭游戏」和「停止服务器」。

控制台用法见 [Console/README.md](Console/README.md)。本服启动后，在 **网页 GM** 中点 **打开网页 GM**。默认操作本服。选装工作区组件后可通过「存档管理」独立编辑副本并在停服后确认写回。物品发送、收藏和功能范围见 [网页 GM 使用说明](Server/GmWeb/README.md)。

启动日志在 `dist\Console\minilauncher.log`。控制台按所选游戏文件夹判断客户端是否正在运行。

## 内置精简启动器

控制台和玩家登录器都编入了同一套启动组件。相关文件如下。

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
- [三合一控制台](Console/README.md) 提供服务端启停、状态检测、日志和玩家登录器制作。
- [ClientTools](ClientTools/README.md) 仅供专项开发与测试。
- **成品**：BUILD.bat 生成自包含 Windows x64 成品目录，详见[程序包分发](Docs/Distribution.md)。

## 专项开发工具和测试插件

> 下列功能属于独立的开发工具链。日常开服、进游戏及制作玩家登录器均使用三合一控制台。

### QuickTest100

测试插件的两项功能在每次加载后默认关闭。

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

保存后重新启动服务端与客户端。在支持 GM 桥接的专项测试环境中进入角色后，按 **Enter** 打开聊天框，输入以下命令并发送（物品 ID、任务 ID 等替换为当前 PVF 的数值 ID）：

| 命令 | 说明 |
| --- | --- |
| `//item 物品ID [数量]` | 发放支持的物品；数量省略时为 1。要求城镇就绪，仍检查包格、堆叠和负重。 |
| `//quest 任务ID` | 强制接取已知且支持的任务，跳过等级与前置条件；仍检查职业分支和活动任务容量。 |
| `//questclear2 任务ID` | 写入任务完成标记并移除对应活动任务；不补发奖励、不扣交付材料。 |
| `//apc 编号 [等级] [阵营]` | 副本中召唤 APC；等级默认当前人物等级，阵营默认友方。 |
| `//kill` | 清除当前房间活怪，沿正常流程处理经验、掉落和任务进度；一次性命令。 |

未知 ID、不支持的特殊物品/任务、职业不匹配、空间不足或场景不符会被拒绝。详细权限与限制见 [GM 说明](Docs/Modules/Gm.md)。

## 服务端专项测试

```powershell
.\Tool\Commands\BUILD.bat
.\Tool\Commands\TEST.bat
.\Tool\Commands\CHECK.bat
.\Tool\Commands\START_SERVER.bat
```

构建输出位于 `Server/artifacts`。可用 `TEST.bat --group <组>` 或 `--case '<用例名称子串>'` 选择用例；`--list` 查看用例，`--rerun-failed '<JSON报告路径>'` 复跑失败项。

[根目录 BUILD.bat](BUILD.bat) 负责生成成品。产品版本见 [Console/Directory.Build.props](Console/Directory.Build.props)，编译号按日期和当天构建次数生成。详见[程序包分发](Docs/Distribution.md)。

## 目录结构

| 路径 | 内容 |
| --- | --- |
| `Server/src`、`Server/tests` | 服务端五项目源码与测试 |
| `Server/Data` | 频道脚本、`sk.dat`、资源解码配置及清单；`Script.pvf` 由本地补齐 |
| `BUILD.bat` | 一键编译成品到 `dist\` |
| `Console` | 三合一控制台和玩家登录器源码（开服、进游戏、制作登录器、账号、自动更新） |
| `Console/src/Shared/Launcher` | 控制台和玩家登录器共用的启动组件 |
| `ClientTools` | 专项开发和测试使用的独立工具链 |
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

更多说明见[开始使用](开始使用.md)和[文档目录](Docs/README.md)。
