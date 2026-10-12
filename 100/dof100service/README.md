# Server100

当前主仓库为 **S9A1**，本地主分支为 `main`。服务端源码直接位于 `Server`，已移除多余的目录层；[测试插件源码](Plugins/QuickTest100/README.md)也随本仓库管理。其他旧目录仅作参考，远端上传按维护者后续指令执行。

面向匹配100版本客户端的游戏服务端研究项目，使用 **C# / .NET 10、TCP 与 SQLite**。采用 Host、Protocol、Game、Infrastructure、Tests 五项目组织，支持已有功能修复、模块内小功能、客户端已有能力补齐及有明确设计的新规则。

当前支持本地账号、角色创建/列表/选择/退出，以及 **赛丽亚房间、艾尔文防线和格兰之森入口（38/0↔38/1、38/0↔38/2）** 的特定进出、移动和恢复流程。已接入普通资产、商店/邮件、技能/任务/成长，以及格兰房间图、疲劳、死亡复活和回城恢复。显式本地战斗模式沿用客户端伤害计算，服务端验证生成怪物身份，共同提交死亡、经验、任务与永久收据，再确认通关结算。各项范围见[玩法迁移](Docs/GameplayMigration.md)；逐击服务端裁决、特殊战利品和实物翻牌奖池仍未接入；本地委托死亡可生成普通装备/金币地面资格，经正式拾取事务入库。

匹配客户端先前已实测艾尔文防线→格兰入口→幽暗密林普通难度首房间、两把已保存武器的显示，并局部核对[普通攻击与伤害压缩](Docs/Modules/Combat.md)。本轮新增玩法的自动验证与客户端UI分别记录；历史观察不能代替新增交互验收。完整范围以[功能状态](Docs/Features.md)及所属模块文档为准。

项目为非官方研究项目。本次仓库包含运行所需频道脚本、与匹配客户端相同的PVF、sk.dat和资源解码配置；具体来源见[配套资源](Docs/BundledResources.md)。不附游戏客户端、启动器二进制、NPK、原始抓包或玩家数据库。顶层许可证待定，见[许可状态](LICENSE_STATUS.md)和[第三方通知](THIRD_PARTY_NOTICES.md)。

仓库提供源码、文档和BAT，不附.NET运行时或编译输出。日常入口统一位于 S9A1 主目录：[一键启动](一键启动.bat)、[编译并启动](编译并启动.bat)、[一键关闭](一键关闭.bat)、[工具菜单](工具菜单.bat)。启动先关闭本项目旧会话，等待服务端与实时抓包窗口就绪后启动配套客户端；完整原始帧、可解码明文和错误持续写入日志，路径见[抓包说明](Docs/Capture.md)。编译并启动只编译最新代码，不执行测试。首次使用见[开始使用](开始使用.md)。

## 从这里开始

| 你的目的 | 先看哪里 | 操作入口 |
| --- | --- | --- |
| 第一次运行 | 本页“快速编译与启动” + [配置说明](Docs/Setup.md) | [一键启动.bat](一键启动.bat)，可选[工具菜单.bat](工具菜单.bat) |
| 检查配套资源是否完整 | [配套资源说明](Docs/BundledResources.md) | [CHECK_RESOURCES.bat](Tool/Commands/CHECK_RESOURCES.bat) |
| 只编译/测试 | [编译与测试](Docs/Testing.md) | [BUILD.bat](Tool/Commands/BUILD.bat)、[TEST.bat](Tool/Commands/TEST.bat) |
| 启动服务端 | [配置与运行](Docs/Setup.md) | [START_SERVER.bat](Tool/Commands/START_SERVER.bat) |
| 独立启动客户端 | [客户端启动](Docs/ClientStartup.md) | 将[ClientTools](ClientTools/README.md)复制到客户端，再用START_CLIENT.bat |
| 抓包和排错 | [抓包与故障定位](Docs/Capture.md) | [CAPTURE.bat](Tool/Commands/CAPTURE.bat) |
| 闪退和服务端异常 | [日志与崩溃诊断](Docs/Diagnostics.md) | 工具菜单第16项检查dump收集状态；一键启动自动监视并归档 |
| 修复或开发某功能 | [协作指南](CONTRIBUTING.md) → [修复阅读指南](Docs/RepairGuide.md) | 选所属模块、代码入口和测试 |
| 使用AI开发 | [AGENTS.md](AGENTS.md) → [文档索引](Docs/README.md) | [任务模板](Docs/Templates/FeatureTask.md) |
| 生成可复制程序 | [构建与分发](Docs/Distribution.md) | [PUBLISH.bat](Tool/Commands/PUBLISH.bat) |
| 将源码导入新仓库 | [仓库上传说明](Docs/RepositoryUpload.md) | 上传Repository内的完整内容，保留隐藏文件 |

以下开发命令从 Repository 根目录执行。高级兼容入口集中在 Tool/Commands，底层 Server 的脚本保留。四个日常入口和高级 BAT 都会定位自身目录，可以从其他工作目录调用。

## 快速编译与启动

### 1. 准备构建环境

安装Git、[.NET 10 SDK](https://dotnet.microsoft.com/zh-cn/download/dotnet/10.0)和Windows系统PowerShell 5.1。SDK选择见[global.json](Server/global.json)：10.0.301并允许向更高feature版本滚动。确认：

```powershell
git --version
dotnet --list-sdks
```

只安装Runtime不足以编译。首次构建需要NuGet源可访问，依赖会还原；SQLite无需单独安装数据库服务。**构建和基础测试不要求客户端、PVF、profile或原始抓包。** 仓库扫描需要Python3，普通编译和基础C#测试不需要。

从远端clone的源码已是Git检出。直接START_SERVER.bat会使用现有提交；无.git的源码ZIP首次启动会自动init/add/commit，创建署名为Source archive import的本地导入快照，只用于构建身份，不配置远端或推送。初次导入使用大文件流式处理并执行Git对象完整性检查，失败不启动服务。已有Git仓库不自动提交或覆盖；源ZIP放在其他Git仓库里面时会要求先移出或自行导入。

开发者也可手动建立源码ZIP的初始提交，再单独BUILD：

```powershell
git init
git add .
git commit -m "[项目] 导入服务端源码"
```

Git提交身份未设置时，在此仓库配置自己的user.name/user.email。已有仓库不要嵌套初始化；保留已有修改后在独立分支导入。构建身份记录实际Git提交、源码摘要和程序集，导入后需重新生成本仓库自己的结果。

### 2. 编译与基础检查

```powershell
.\Tool\Commands\BUILD.bat
.\Tool\Commands\TEST.bat --suite basic
```

BUILD默认Release；Debug使用Tool/Commands/BUILD.bat -Configuration Debug。日常启动入口使用Release输出，修改代码后应重新BUILD。输出在Server/artifacts/bin，各项目单独目录；Host主程序为Serve100.Host/release/Serve100.Host.dll。Tests是内置C#测试程序，TEST.bat是实际入口，不能把dotnet test没有测试误认成通过。

日常用户可以直接运行“一键启动”：先关闭旧会话，再按源码摘要判断是否需要候选编译。“编译并启动”强制编译，两个入口均不执行测试。候选产物成功后原子替换，编译失败保留旧产物，安装失败回滚。手动基本测试由工具菜单或上述 TEST 命令执行。

### 3. 仓库已包含服务端资源

完整仓库已经包含下面四个文件，无需另外寻找旧服务器、研究资料或资源下载。服务端机器不需要DNF.exe、客户端DLL或客户端启动器：

```text
Server/Data/channel_info.etc
Server/Data/Pvf/Script.pvf
Server/Data/Pvf/sk.dat
Server/Data/Pvf/Client100Profile.json
```

Script.pvf与此次匹配客户端PVF逐字节相同，所需sk.dat和封装解码profile已配齐。Resources.ClientProfile是历史字段名，表示资源解码配置。服务端不读取或运行客户端；资源清单见[Data说明](Server/Data/README.md)。可在工具菜单选择7或运行 Tool/Commands/CHECK_RESOURCES.bat核对完整性，高级 Tool/Commands/START_SERVER也会自动检查。

仓库提供[local.example.json](Server/config/local.example.json)及[INIT_CONFIG.bat](Tool/Commands/INIT_CONFIG.bat)：

```powershell
.\Tool\Commands\INIT_CONFIG.bat
```

也可在工具菜单.bat选择8，创建忽略的Server/config/local.json。默认已指向上述Data目录；资源放在其他位置时修改Resources.Pvf、Resources.ClientProfile和Gameplay.ChannelScript。重复生成保留已有配置。默认运行无需手动创建local.json；高级 Tool/Commands/START_SERVER会生成它。本次指定的四个资源随仓库提交，本机配置和其他私有输入仍不提交。

### 4. 独立启动服务端

```powershell
.\Tool\Commands\START_SERVER.bat
```

高级 Tool/Commands/START_SERVER先检查配套资源，首次建立必要源码快照和默认local配置，自动编译后运行Host。等ResourceReady及FoundationReady。默认监听127.0.0.1，频道TCP7001、游戏TCP10019；服务端独立保持运行，等待客户端连接，不核对本机客户端、不要求研究抓包。

就绪文件为Server/runtime/next-ready.json，含本次PID、端口与Host身份；出错查看终端和[常见问题](Docs/Troubleshooting.md)。根启动BAT在交互窗口失败时等回车后关闭；自动化调用保留非零退出码，不等待输入。

### 5. 在客户端目录启动客户端

将[ClientTools](ClientTools/README.md)中的工具文件复制到完整客户端的DNF.exe旁边，自备匹配启动器放在客户端LocalTools/DNF100Launcher.exe。然后直接双击START_CLIENT.bat，或在客户端目录执行：

```powershell
.\START_CLIENT.bat
```

首次运行自动生成client-launch.local.json，已有配置不会覆盖。客户端工具使用自己的配置和client-start兼容目录，只连接已运行的服务，不读取服务端源码、DLL、数据库、PVF或就绪文件，也不启动服务端。启动器要求管理员权限，取消提示只会取消客户端启动。

当前匹配启动器和业务入口固定为本机127.0.0.1:7001/10019；分开启动不代表已经完成云端或局域网适配。部署职责及边界见[ClientStartup](Docs/ClientStartup.md)。根LAUNCH_CLIENT.bat与PRECHECK_INPUTS只保留可选同机研究流程，普通运行无需调用。

正常停止服务端使用STOP_SERVER.bat或前台Ctrl+C。不要结束其他占用端口的进程。

## 运行目录与数据

```text
仓库根/
  一键启动.bat、编译并启动.bat、一键关闭.bat、工具菜单.bat
  README.md、开始使用.md、AGENTS.md、CONTRIBUTING.md
  Docs/                         使用、修复和模块说明
  Tool/                         统一启停、候选编译及开发工具
    Commands/                   原有高级和兼容 BAT 入口
  Server/
    config/server.json          公共默认配置
    config/local.json           本机覆盖，自行创建，不提交
    Data/                       配套PVF、sk.dat、profile、频道脚本及校验清单，随仓库提供
    artifacts/bin/              构建输出，不提交
    runtime/
      data/next-local.db        首次成功运行创建
      logs/frames.jsonl         完整应用层帧诊断
      next-ready.json           当前运行身份
      stop.request              正常停止请求
      diagnostics/              抓包快照，不提交
```

运行路径以实际Next根目录解析。数据处理前正常停止自己的实例并备份runtime/data；在线复制主库可能遗漏SQLite侧文件。当前保存范围与事务约束见[存储与事务](Docs/Modules/Storage.md)。

## 一键抓包与故障材料

服务端现有日志已保存完整应用层RawHex。运行[一键启动.bat](一键启动.bat)启动游戏，重现操作后在工具菜单选择“日志快照”；快照与SHA256清单写入runtime/diagnostics。

需要IP/TCP头、重传及网络分段时，使用[CAPTURE_NETWORK.bat](Tool/Commands/CAPTURE_NETWORK.bat)调用自行安装的TShark/Npcap，选择实际网卡或loopback。应用帧与网络包用途不同，具体步骤和阅读方法见[Capture](Docs/Capture.md)。完整帧可能包含私有数据，公开Issue不要直接上传原始材料。

## 项目导航

| 路径 | 内容 | 相关文档 |
| --- | --- | --- |
| [Serve100.Host/Program.cs](Server/src/Serve100.Host/Program.cs) | 启动、依赖装配、配置与关闭 | [Setup](Docs/Setup.md) |
| [LocalEntryModule.cs](Server/src/Serve100.Host/LocalEntryModule.cs) | 账号/角色/城镇请求适配与回复顺序 | [账号角色](Docs/Modules/Entry.md)、[城镇](Docs/Modules/Town.md) |
| [PacketCodec.cs](Server/src/Serve100.Protocol/PacketCodec.cs) | 帧、长度、CRC、Channel与Game布局 | [协议依据](Docs/Protocol.md) |
| [LocalEntryPackets.cs](Server/src/Serve100.Protocol/LocalEntryPackets.cs) | 角色/城镇请求字段与回复构造 | [修复阅读指南](Docs/RepairGuide.md) |
| [GameSession.cs](Server/src/Serve100.Game/GameSession.cs) | 会话owner、串行命令与一次状态发布 | [会话与框架](Docs/Modules/Framework.md) |
| [LocalEntry.cs](Server/src/Serve100.Game/LocalEntry.cs) | 账号/角色规则、状态及接口 | [账号与角色](Docs/Modules/Entry.md) |
| [SqliteStateStore.LocalEntry.cs](Server/src/Serve100.Infrastructure/Storage/SqliteStateStore.LocalEntry.cs) | 角色存储与prepared事务 | [存储与事务](Docs/Modules/Storage.md) |
| [PvfResourceProvider.cs](Server/src/Serve100.Infrastructure/Resources/PvfResourceProvider.cs) | PVF只读资源provider | [资源说明](Docs/Modules/Resources.md) |
| [Tests/Program.cs](Server/tests/Serve100.Tests/Program.cs) | 内置测试注册、报告与身份 | [Testing](Docs/Testing.md) |
| [Docs/README.md](Docs/README.md) | 按目的、模块与影响选择文档 | [协作开发](CONTRIBUTING.md) |

## 准备修复或扩展

人类开发者先读[CONTRIBUTING](CONTRIBUTING.md)，AI先读[AGENTS](AGENTS.md)。共同按[RepairGuide](Docs/RepairGuide.md)选择所属模块，改包体才继续追Protocol/启动器消费者，改保存才继续读Storage。

流程为：明确触发与验收 → 保存失败证据 → 追解析/命令/规则/保存/回复 → 实现 → 运行受影响验证 → 更新模块文档与PR材料。允许只修模块中的一个小功能；客户端已有但服务端缺失时，可以根据消费者、资源和实际帧建立依据，不要求贡献者拥有旧服务端。

AGENTS是AI协作规则，**不表示已经配置自动AI审阅机器人**。远端CI、分支保护和审核服务需要仓库管理员另行设置，以实际运行结果为准。

## 常见问题

| 现象 | 处理 |
| --- | --- |
| 找不到dotnet或不支持net10.0 | 安装SDK，重开终端并核对global.json及dotnet --list-sdks |
| BUILD提示没有Git提交 | ZIP源码先初始化并提交；远端clone无需重复初始化 |
| START提示找不到命令或Serve100.Host.dll | 使用完整源码中的高级 Tool/Commands/START_SERVER；它自动编译。安装Git/.NET10 SDK，确认NuGet可访问 |
| NuGet还原失败 | 检查网络和NuGet源；依赖以csproj为准 |
| 提示配套PVF/profile/频道脚本缺失或损坏 | 运行CHECK_RESOURCES.bat；完整下载仓库，恢复清单列出的文件；自定义路径再检查local.json |
| 找不到服务端local.json | 直接运行高级 Tool/Commands/START_SERVER会自动生成；也可运行INIT_CONFIG.bat；默认资源已在Server/Data |
| 客户端启动器校验失败 | 在客户端目录核对完整匹配文件及Launcher路径；服务端普通启动不检查它们 |
| 端口被占用 | 核对对应进程，正常停止自己的实例；不要强杀其他服务 |
| PRECHECK_INPUTS或full要求本机客户端/原始证据 | 它们是专项兼容验收，不是普通构建/服务启动门槛 |
| 修改代码后效果未变 | 重新BUILD Release，确认运行的是本源码输出 |
| 启动失败 | 高级 Tool/Commands/START_SERVER交互失败保留窗口，读取具体错误；无SDK/Git或缺资源时不会显示FoundationReady |
| 日志发送成功但游戏没有变化 | Sent只代表本机发送；联查客户端消费者及实际UI |

完整排错表、反馈材料和避免误用旧输出的方法见[Troubleshooting](Docs/Troubleshooting.md)。提交问题附执行命令、当前版本、错误文本及复现步骤，不上传玩家库、凭据或完整私有抓包。
