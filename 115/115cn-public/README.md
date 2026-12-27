# DOF 115 台改 · 自修版 20261228_01

这里提供自修版服务端、控制台和登录器的公开源码，不是运行整包。控制台和登录器显示日期版本；为兼容旧更新器，文件版本和更新清单仍采用三段数字 `2026.1228.1`。本仓库不内置线上更新源、签名材料、私有登录模块或游戏资源。

## 本次更新

- **假人陪玩**：在控制台“插件”页开启，默认关闭。公共街区会出现名字像普通玩家的假人，可邀请组队。等级和装备跟随所在区域的副本，低级区域不会出现满级队友。公开版不带客户端伙伴模块，假人只在城镇组队，不进副本。
- **CDK**：GM 页面生成，控制台和登录器均可兑换。
- **GM 页面**：新版界面，不再使用旧的 `wwwroot/gm`。公开源码不附带职业立绘和背景图，缺图时显示文字。
- **控制台**：签名 v2 更新支持五个服务端程序集，或另加控制台和登录器模板的七文件包。自动解压配套运行库、网页和存档工具，保留已有配置。单机中继和头像使用同一个 HTTP 主机，频道另用游戏地址。
- **旧存档**：标准目录中的 v72–82 先在副本迁移到 v83，检查通过再替换；v83 保留。遇到损坏、多个候选、版本异常或非标准目录会停止。开服前再次检查，避免错开空档。

## 服务端基础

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

预检不会启动游戏服。确认通过后，去掉 `--check` 才会启动。直接运行服务端不经过下述控制台迁移流程。首次使用建议先用空档或隔离副本验证。

### 控制台和旧档升级（可选）

在 Windows x64 的 PowerShell 7 中，从仓库根目录执行。输出目录必须不存在，不要指向已有安装。

```powershell
$dist = Join-Path $PWD 'out/20261228_01'
./tools/pack-runtime.ps1 -Output $dist
dotnet publish ./tools/console/src/Console -c Release "-p:SelfRepairBundle=$dist/runtime.zip" -o "$dist/console"
dotnet build ./tools/console/src/Login -c Release -o "$dist/login"
```

1. 将生成的 `Server` 放在新安装目录下，按上文准备 `Server/config/server.json`，将三件开服数据放在 `Server/ClientData`。把 `console/DnfConsole.exe` 复制为安装目录下的 `DNF115控制台.exe`，将 `login/DNF115登录器.exe` 复制到 `Console/登录器模板/`。不要把整个输出目录分发给用户。
2. 服务端配套包 `runtime.zip` 已嵌入控制台，不是在线更新包。若不嵌入，使用同批完整 `Server` 目录，迁移需要其中的 `DnfSaveUpgrade` 和建库脚本。默认不连更新源。自行发布时才用 `UpdateSourceFile` 和 `UpdateVerifyKey` 指定自己维护的更新源文本和验签公钥；v2 使用固定路径 `/dnf115/updates/v2/`。
3. 旧版更新前先退出游戏并停服，保留原安装目录。标准存档是 `Server/data/dnf115cn.db`，升级快照位于 `自修升级备份/<批次>/存档/`。回退时恢复同一批次的程序、更新回执、配置和旧档；不要只替换几个 DLL，也不要用旧快照覆盖后续进度。自动回退七文件需发布者另行提供 `PreviousFileHashes`（上版七个相对路径到 SHA256 的 JSON 映射）和匹配的无回执备份。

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
| 升级与存档 | [v2 安装](tools/console/src/Console/ZipUpdate.cs) · [配套解压](tools/console/src/Console/ServerUpdate.cs) · [旧档检查](tools/console/src/Console/SelfRepairSave.cs) · [迁移工具](tools/selfrepair-save) |

## 验证范围

本次公开源码已通过七项目 Release 构建、迁移工具独立发布、服务端 `--help`、351 项服务端回归和 72 项合成存档检查。在隔离目录验证了 v2 五/七文件包的签名回执、重开、损坏缓存拦截，以及配套解压和 v72 升级。未覆盖真实玩家数据、桌面端在线更新交互或跨公网实战。

许可条款见 [LICENSE](LICENSE)。反馈问题请在 [Issues](https://gitee.com/its_so_red_that_it_turns_grey/115cn-public/issues) 中注明模块、操作步骤和实际结果，避免上传账号、地址及原始录包。
