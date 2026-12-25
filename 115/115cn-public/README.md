# DOF 115 台改 服务端

DOF 115 台改的游戏服务端、三合一控制台和玩家登录器源码。服务端以 1.0.3 版本为基础重建，使用 C# 和 SQLite。公开版更新于 2026-12-25。

| 组件 | 源码入口 | 当前状态 |
| --- | --- | --- |
| 服务端 | [程序入口](src/DNF115CN.Server/Program.cs)、[配置加载](src/DNF115CN.Server/DNF115CN.Server.Configuration/ServerConfig.cs)、[服务装配](src/DNF115CN.Server/DNF115CN.Server.Hosting/ServerComposition.cs) | 公开五个模块的源码、工程文件和协议加密表，Release 编译通过。 |
| 角色与任务 | [角色存档](src/DNF115CN.Persistence/DNF115CN.Persistence/SqliteCharacterStore.cs)、[技能](src/DNF115CN.Game/DNF115CN.Game.Protocol/Cn115Skills.cs)、[任务进度](src/DNF115CN.Game/DNF115CN.Game.Protocol/Cn115QuestRuntime.cs) | 包含技能学习与重置、连招保存、击杀计数和任务材料收集。 |
| 组队与副本 | [组队邀请](src/DNF115CN.Game/DNF115CN.Game.Protocol/Cn115PartyInvitations.cs)、[副本流程](src/DNF115CN.Game/DNF115CN.Game.Protocol/Cn115QuestAdventure.cs)、[通关结算](src/DNF115CN.Game/DNF115CN.Game.Protocol/Cn115DungeonSettlement.cs) | 包含邀请响应、房间推进、怪物经验和通关结算。公开版未做联机验收。 |
| 掉落与背包 | [怪物掉落](src/DNF115CN.Game/DNF115CN.Game.Protocol/PvfMonsterDrops.cs)、[物品拾取](src/DNF115CN.Game/DNF115CN.Game.Protocol/Cn115Inventory.cs)、[背包存档](src/DNF115CN.Persistence/DNF115CN.Persistence/SqliteInventoryStore.cs) | 包含掉落抽取、背包格分配、材料堆叠和 SQLite 事务写入。 |
| 装备与邮件 | [装备附魔](src/DNF115CN.Game/DNF115CN.Game.Protocol/Cn115EquipmentEnhancements.cs)、[邮件系统](src/DNF115CN.Game/DNF115CN.Game.Protocol/Cn115Mail.cs) | 包含附魔处理、邮件收发和附件领取。 |
| 协议与资源 | [掉落消息](src/DNF115CN.Protocol/DNF115CN.Protocol.Game/DungeonDropCn115.cs)、[背包列表](src/DNF115CN.Protocol/DNF115CN.Protocol.Game/InventoryListCn115.cs)、[PVF 读取](src/DNF115CN.Pvf/DNF115CN.Pvf/PvfArchive.cs) | 提供消息结构与资源解析代码，不含客户端资源和私有密钥。 |
| 三合一控制台 | [主界面](tools/console/src/Console/ConsoleWindow.cs)、[开服管理](tools/console/src/Console/Core.cs)、[工程文件](tools/console/src/Console/DnfConsole.csproj) | 基于 .NET 10，Release 编译通过。提供单机、局域网、公网模式设置及存档备份。 |
| 玩家登录器 | [登录界面](tools/console/src/Login/LoginWindow.cs)、[启动流程](tools/console/src/Shared/Support/GameRun.cs)、[工程文件](tools/console/src/Login/DnfLogin.csproj) | 基于 .NET Framework 4.8，Release 编译通过。公开版通过常规方式启动客户端。 |

## 目录结构

```text
115cn-public/
├── DNF115CN.sln                 服务端、控制台和登录器的解决方案
├── src/
│   ├── Directory.Build.props     服务端共用编译设置
│   ├── DNF115CN.Server/         服务端入口、配置与网络服务
│   ├── DNF115CN.Game/           角色、任务、副本与物品逻辑
│   ├── DNF115CN.Protocol/       游戏消息、数据结构与内嵌加密表
│   ├── DNF115CN.Persistence/    SQLite 存储与事务
│   └── DNF115CN.Pvf/            PVF 文件与数据表解析
├── tools/console/
│   ├── Directory.Build.props    桌面工具共用的版本设置
│   └── src/
│       ├── Console/             三合一控制台
│       ├── Login/               玩家登录器
│       └── Shared/              共用界面、配置与诊断组件
├── LICENSE                     许可文件
└── README.md
```

## 编译

在 Windows x64 上安装 .NET 10 SDK。完整解决方案还包含 .NET Framework 4.8 的玩家登录器，需要 .NET Framework 4.8 目标包。首次构建会从 NuGet 还原依赖。在仓库根目录打开 PowerShell：

```powershell
# 全部工程：服务端、三合一控制台、玩家登录器
dotnet build .\DNF115CN.sln -c Release
```

只编译服务端及其依赖：

```powershell
dotnet build .\src\DNF115CN.Server\DNF115CN.Server.csproj -c Release
```

服务端输出位于 `src\DNF115CN.Server\bin\Release\net10.0`，生成后可检查可执行文件：

```powershell
dotnet .\src\DNF115CN.Server\bin\Release\net10.0\DNF115CN.Server.dll --help
```

也可以单独编译桌面工具：

```powershell
# 三合一控制台
dotnet build .\tools\console\src\Console\DnfConsole.csproj -c Release

# 玩家登录器
dotnet build .\tools\console\src\Login\DnfLogin.csproj -c Release
```

输出位于各工程的 `bin\Release` 目录。使用 Visual Studio 时，直接打开上表中的工程文件即可。

## 源码导读

以普通副本的物品拾取为例，掉落生成、背包分配和存档写入分开处理：

1. [PvfOrdinaryRewards](src/DNF115CN.Game/DNF115CN.Game.Protocol/PvfOrdinaryRewards.cs) 调用 [PvfMonsterDrops.Roll](src/DNF115CN.Game/DNF115CN.Game.Protocol/PvfMonsterDrops.cs) 计算怪物掉落。
2. [Cn115QuestAdventure](src/DNF115CN.Game/DNF115CN.Game.Protocol/Cn115QuestAdventure.cs) 接收拾取请求，调用 [Cn115Inventory.PlanGroundPickup](src/DNF115CN.Game/DNF115CN.Game.Protocol/Cn115Inventory.cs) 查找空位或可合并的物品堆。对应背包栏已满且无法堆叠时，物品仍留在地上。
3. 分配成功后，`ApplyGroundPickup` 调用 [SqliteInventoryStore.ApplyDungeonReward](src/DNF115CN.Persistence/DNF115CN.Persistence/SqliteInventoryStore.cs)，在事务中写入物品变更。

本仓库提供源码，不含客户端、服务端运行包、玩家存档或部署配置。构建命令会生成服务端和桌面工具；直接开服还需要自行准备客户端数据和服务端配置。

许可条款见 [LICENSE](LICENSE)。反馈问题请在 [Issues](https://gitee.com/its_so_red_that_it_turns_grey/115cn-public/issues) 中注明模块、操作步骤和实际结果。
