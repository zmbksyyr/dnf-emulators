# DOF 115 台改 · 自修版

[服务端](https://gitee.com/its_so_red_that_it_turns_grey/115cn-public) · [三合一启动器](https://gitee.com/its_so_red_that_it_turns_grey/115cn-console) · [组件库](https://gitee.com/its_so_red_that_it_turns_grey/115cn-components) · [三仓交接与使用说明](https://gitee.com/its_so_red_that_it_turns_grey/115cn-console/blob/main/HANDOFF.md)

**免费开源，仅供学习使用，禁止任何倒卖。** 请保留原许可证、署名及第三方使用限制。

服务端仓库维护五个工程、GM 网页、配置模板和独立存档迁移工具。控制台、玩家登录器及运行包构建已拆到三合一仓库。旧版桌面工程可从[拆分前的提交](https://gitee.com/its_so_red_that_it_turns_grey/115cn-public/tree/5e8f758bd159f2433d6ca5af8fc302f394554e37)查阅。保留的旧版分卷和清单脚本仅供历史版本维护。新平台签名更新流程见[三合一 README](https://gitee.com/its_so_red_that_it_turns_grey/115cn-console/blob/main/README.md)。

## 2026 年 12 月 31 日服务端更新

[功能边界和存档说明](1229-来源.md#副本丢物家园成就与好友私聊) 包括普通单人副本丢物与返还、家园基础状态、冒险图鉴成就与声誉、在线好友私聊。v83 追加七张表。请停服备份并成套更新五个程序集，先在副本中验证。

## 2026 年 12 月 30 日服务端更新

[本轮更新、移交来源与配置说明](1229-来源.md#2026-年-12-月-30-日--背包收藏簿与誓约) 涵盖背包整理、消耗品、任务助手、冒险图鉴、熟练度和誓约首次演出。v83 按需新增一张记录表，升级前请停服并备份。

## 单机脚本 MOD 与连招预设（源码试用）

- 服务端新增 [ModRuntime 构建与测试说明](tools/ModRuntime/README.md)。要同时使用带有单机 MOD 开关的控制台，并单独准备运行组件。仅拉取服务端代码、或使用旧版控制台不会启用。此改动没有发布到自动更新。
- 四个包保留作者文件和说明，在[控制台仓库的自带 MOD 目录](https://gitee.com/its_so_red_that_it_turns_grey/115cn-console/tree/main/release/mods)统一维护，不需要改包。脚本包放在游戏目录的 Mods/Scripts，资源包放在 Mods/Resources。在控制台的 MOD 管理中选择组件，重启单机服。
- 城镇实测看到了三名脚本角色、检测员护送和发言、西琳分身接受邀请并跨区跟随。两名西琳的副本战术未接入。聊天召唤和连招切换、实际施放仍待真客户端验证。
- 连招用原生一键连招编辑和施放。城镇输入 #cs 2 保存当前配置、#c 2 切换、#c 1 返回原生配置；可保存第 2～9 套，不提供八个独立施放键。

## 2026 年 12 月 29 日服务端增量

- 更新永久物品、品级调整箱和训练胶囊，改进连接回收及日志上限。征讨本准备房校验队伍和模式，七本按最高等级筛选主装备池，最后试炼清场后等待选层。
- 接入称号随机附魔、熟练度胶囊、武器幻化及外观收藏，刷新冒险团名、透明装扮与装备库防具阶段。v83 仅按需补表。
- 参阅[来源、使用限制和测试](1229-来源.md)。高木插件及其他作者的改编部分保留署名，禁止倒卖盗卖。可用以下命令检查本地逻辑和临时库事务。

~~~powershell
dotnet run --project tools/test-1229 -c Release
~~~

### 路由与发奖修复（同日合入）

- 注册 440 个请求编号。新增 C475 教程确认，补 12 种合成配方，称号、强化增幅、装备库、礼包、翻牌和竞拍的重发不再重复扣物或发奖。
- 迷雾誓约、阶段奖励和终末征兆的领取标记与物品同事务提交。修公会审批、贡献和活动的假成功。
- 开启同伴中继时，团本小队与普通队伍分开维护。修普通纳波尔换形、阶段锁和重连。
- 按需新增 `character_title_use_count` 表，存档版本仍为 v83。五个程序集须同版更新。
- 未完成：迷雾之神日月选择（C2193）仍拒绝处理。以上只做过本机离线测试和回环启动，未用真客户端、公网或玩家旧档验收。

## GM 与城镇功能

- 城镇假人支持邀请组队，默认关闭。在运行目录的 `config/town-bots.txt` 设置人数，范围为 0–100。公开版未附客户端伙伴模块。
- GM 页面支持生成 CDK，玩家兑换接口将奖励加入邮件队列。
- GM 网页位于 `wwwroot/gm-v18`。公开版未附职业立绘和背景图，缺图时显示文字。

## 服务端基础

- **公会结算**：在结算写事务开始前读取各成员的公会及契约加成，保留重复结算保护。
- **普通真人队**：保留自修版的邀请、直连和精锐逻辑。可为 2–4 名真人启用中继，队伍间端口隔离；端口不足时提示重新组队，不向队员返回半套端点。
- **同房加载和重连**：普通中继队等待本次进房的在线成员加载。掉线成员保留席位，重新登录原角色并选择相同副本后跟随队友当前所在房间，不会把在线队友拉回旧房。中途主动放弃则移除该席位。
- **构建与配置**：服务端工程复制建库脚本、配置示例及 GM 静态资源。请配套构建五个程序集，不要把单个 DLL 覆盖到旧版。

## 构建

在 Windows x64 上安装 [global.json](global.json) 指定的 .NET 10 SDK。从仓库根目录打开 PowerShell。

```powershell
# 服务端五个工程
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

预检不会启动游戏服。确认通过后，去掉 `--check` 才会启动。首次使用建议先用空档或隔离副本验证。

### 旧档与迁移工具

直接运行服务端会执行数据库迁移。升级前请停服，备份整个安装目录，在隔离副本上验证。切勿用真实存档做首次测试。

```powershell
dotnet build .\tools\selfrepair-save\SelfRepairSave.csproj -c Release
```

[迁移工具](tools/selfrepair-save/Program.cs) 依赖同版 Persistence 和建库脚本，只处理 `.selfrepair-<32位GUID>/candidate.db` 内的 v72–82 副本，目标版本为 v83。工具不会自动备份或替换正式存档。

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

## 验证范围

拆分后已验证服务端五个工程和独立迁移工具的 Release 构建。未进行联机测试或真实存档迁移。

许可条款见 [LICENSE](LICENSE)。反馈问题请在 [Issues](https://gitee.com/its_so_red_that_it_turns_grey/115cn-public/issues) 中注明模块、操作步骤和实际结果，避免上传账号、地址及原始录包。
