# DOF 115 台改 · 自修版服务端

以 12 月 26 日自修版的五个服务端项目为基础，加入公会结算、普通真人队 UDP 中继和断线续局。这里提供源码和本地配置模板，不是运行整包。控制台和登录器沿用本仓库的公开版，不内置更新源。

## 本次更新

- **公会结算**：在结算写事务开始前读取各成员的公会及契约加成，保留重复结算保护。
- **普通真人队**：保留自修版的邀请、直连和精锐逻辑。可为 2–4 名真人启用中继，队伍间端口隔离；端口不足时提示重新组队，不向队员返回半套端点。
- **同房加载和重连**：普通中继队等待本次进房的在线成员加载。掉线成员保留席位，重新登录原角色并选择相同副本后跟随队友当前所在房间，不会把在线队友拉回旧房。中途主动放弃则移除该席位。
- **构建与配置**：服务端工程复制建库脚本、配置示例及 GM 静态资源。请配套构建五个程序集，不要把单个 DLL 覆盖到旧版。

## 构建

Windows x64，安装 [.NET 10 SDK](global.json)。编译桌面工具还需要 Windows 桌面开发支持和 .NET Framework 4.8 目标包。从仓库根目录打开 PowerShell：

```powershell
# 整个解决方案：服务端五个项目、控制台、登录器
dotnet build .\DNF115CN.sln -c Release

# 或仅构建服务端
dotnet build .\src\DNF115CN.Server\DNF115CN.Server.csproj -c Release

$server = ".\src\DNF115CN.Server\bin\Release\net10.0"
dotnet "$server\DNF115CN.Server.dll" --help
```

## 本地配置

1. 在构建输出的 `config` 目录中，把 [server.example.json](deploy/config/server.example.json) 复制为 `server.json`。不要覆盖已有配置。
2. 在本地填写与客户端匹配的 `channel.keySuffix`。模板将此项留空，默认使用回环地址，自动注册与外部 AI 网关均关闭。公开源码不附带私有资源密钥、客户端文件、账号、存档或实际部署参数。
3. 准备自己的客户端目录（`Script.pvf`、`DNF.exe` 和 `sk.dat`）。使用独立测试副本，先执行预检：

```powershell
$client = Read-Host "请输入客户端副本目录"
dotnet "$server\DNF115CN.Server.dll" --config "$server\config\server.json" --client-directory "$client" --check
```

预检不会启动游戏服。确认通过后，去掉 `--check` 才会启动。首次使用请从空存档开始；旧版本存档应另行备份并在副本中验证。

### 组队中继

默认关闭。在 `game.bootstrap.partyWire` 中保留原配置，按需设置：

| 字段 | 默认值 | 作用 |
| --- | --- | --- |
| `peerRelayEnabled` | `false` | 开启普通真人队中继 |
| `peerRelayFirstPort` | `7300` | UDP 起始端口 |
| `peerRelayPortCount` | `64` | UDP 端口数量 |

监听使用 `gameBindAddress`，客户端收到 `advertiseAddress`。实际地址需在本地设置。`game.bootstrap.relayAddress` 与头像端点的地址应一致。UDP 端口池不同于原有 TCP 中继端口。四人队占用 12 个 UDP 端口，换人时还需要预留新的端口。客户端游戏连接和 UDP 流量需从同一地址到达服务器。

## 源码入口

| 模块 | 文件 |
| --- | --- |
| 启动与装配 | [入口](src/DNF115CN.Server/Program.cs) · [配置](src/DNF115CN.Server/DNF115CN/Server/Configuration/ServerConfig.cs) · [服务装配](src/DNF115CN.Server/DNF115CN/Server/Hosting/ServerComposition.cs) |
| 组队与中继 | [邀请](src/DNF115CN.Game/DNF115CN/Game/Protocol/Cn115PartyInvitations.cs) · [UDP 中继](src/DNF115CN.Game/DNF115CN/Game/Protocol/Cn115PeerRelay.cs) · [连接确认](src/DNF115CN.Game/DNF115CN/Game/Protocol/Handlers/Cn115PartyLinkHandler.cs) |
| 加载和续局 | [同房加载](src/DNF115CN.Game/Cn110OrdinaryRelayLoading.cs) · [队伍存档](src/DNF115CN.Game/Cn110OrdinaryPartyPersistenceR175.cs) · [副本流程](src/DNF115CN.Game/DNF115CN/Game/Protocol/Cn115QuestAdventure.cs) |
| 角色与奖励 | [角色存档](src/DNF115CN.Persistence/DNF115CN/Persistence/SqliteCharacterStore.cs) · [结算](src/DNF115CN.Game/DNF115CN/Game/Protocol/Cn115DungeonSettlement.cs) · [背包](src/DNF115CN.Game/DNF115CN/Game/Protocol/Cn115Inventory.cs) |
| 协议与资源 | [协议项目](src/DNF115CN.Protocol) · [资源读取](src/DNF115CN.Pvf/DNF115CN/Pvf/PvfArchive.cs) · [建库脚本](deploy/Schema/BootstrapSchema.sql) · [GM 页面](src/DNF115CN.Server/wwwroot/gm-v18/index.html) |
| 桌面工具 | [三合一控制台](tools/console/src/Console/DnfConsole.csproj) · [玩家登录器](tools/console/src/Login/DnfLogin.csproj) · [签名更新](tools/console/src/Console/ConsoleUpdate.cs) |

## 验证范围

本次公开源码已通过七项目 Release 构建、服务端 `--help` 及使用临时本地参数和客户端副本的 `--check`。公会、引导、组队、中继、加载和重连使用隔离存档与回环测试；不代表真实客户端跨公网、旧档升级或桌面整包联调通过。

许可条款见 [LICENSE](LICENSE)。反馈问题请在 [Issues](https://gitee.com/its_so_red_that_it_turns_grey/115cn-public/issues) 中注明模块、操作步骤和实际结果，避免上传账号、地址及原始录包。
