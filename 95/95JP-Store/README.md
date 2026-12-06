<h1 align="center">S5A9 服务端协作源码</h1>

<p align="center">
  <img src="docs/assets/demo.gif" alt="95 联机演示" width="240">
</p>

<p align="center">与共同爱好者一起修复 95 联机模式的服务端，开服 or 单机请移至其他版本。</p>

---

## 2026-12-04 源码整合范围

- 已整合 `integrate/dnf95-increments-20261203` 的资产一致性修复及 `sync/gameplay-fixes-20261204` 的玩法修复，保留 95JP 旧数据兼容逻辑。
- `ReferenceSources/DNF100/Adventure` 与 `ReferenceSources/DNF100/Multiplayer` 保存用户提供的冒险团及组队团本参考源码，不参与 `Server/DfoServer` 构建。它们面向 DNF100，协议、数据库及宿主程序集与本项目不同，不能直接覆盖 95JP 实现；原说明、依赖清单和第三方许可随源码保留。
- `Tools/ClientPatches/20261203-display` 收录显示补丁工具及精确增量，相关说明位于 `docs/模块/`。此次仅收录源码和补丁资料，未运行客户端补丁，未修改客户端、PVF 或部署环境。附件中的 `server-reference` 与 `recovery-evidence` 不作为生产源码合入。

## 简介

源码包含完整服务端、内置自测、PVF 解析库和架构检查工具。源码采用 **C# / .NET 10**，数据库使用 **SQLite**。

> **使用范围**：本项目仅供自己人小范围研究和修复 95 联机，请勿对外宣传、引流、公开开服或用于售卖。单机请使用并支持原作者发布的版本，尊重原作者的劳动成果。

## 更新公告

### 2026-12-04 · 服务端同步与资产一致性修复（待合并）

对应合并请求：[PR #1](https://github.com/skyhen/95JP-Store/pull/1)。本次仅包含以下两批服务端修复，不包含客户端或 PVF 资源更新，也不代表正式服已部署。

- **库存同步：** 全量背包数据先完成构建，再整批进入发送队列，完成确认（ACK）排在批次末尾；补充批次发送预算、会话有效性及取消检查，降低同步中途只发送部分数据的风险。
- **交易与拍卖：** 补齐交易金币回执，并修正拍卖物品交易次数的扣减。
- **仓库取回：** 修正取回物品时目标位置的处理与回传。
- **克隆时装：** 外观来源到期后清除借用外观与染色，保留原件及物品自身核心数据、期限和徽章。
- **设置保存：** 疲劳与冒险家福利设置采用原子文件替换，避免直接覆盖目标文件造成不完整写入。
- **测试修正：** 时装 RAW 测试按现有协议的字节宽度读取，本次未修改该字段的协议输出。

**验证范围：** 仅包含这两批修改的独立源码快照已通过 Release 构建，零警告、零错误；12 个相关离线回归入口全部通过。新增 TCP 交易覆盖仅编译、未执行；匹配真实 PVF、TCP 集成及游戏内联调仍待验收。没有数据库结构迁移；回退代码不会自动撤销运行期间已经完成的资产交易。合并代码不会自动更新运行中的服务端。

## 相关链接

| 内容 | 地址 |
| --- | --- |
| 原95上游开源仓库（底板来源） | https://gitgud.io/licocon/servers5a9 |
| 客户端网盘 | https://pan.baidu.com/s/1H1E-3PzqUQT4nkEjDeIYMA?pwd=ng5n |
| 客户端 PVF / EXE 发布 | https://github.com/skyhen/95JP-Store/releases |
| 部署与客户端安装指南 | [AGENT.md](AGENT.md) |

## 快速开始

1. 安装稳定版 .NET 10 SDK（仅安装 Runtime 不能编译）。首次还原需要可访问 NuGet。
2. 在本目录打开终端，或直接用 IDE 打开 `ServerS5A9.slnx`。
3. 编译并检查入口：

```powershell
dotnet build ServerS5A9.slnx -c Release
dotnet ./Server/DfoServer/bin/Release/net10.0/DfoServer.dll --help
dotnet run --project Tools/ArchitectureCheck/ArchitectureCheck.csproj -c Release --no-build
```

`global.json` 接受稳定版 .NET 10 SDK 的较新 feature band，不要求使用某一台开发机的精确补丁版本；NuGet 包版本在项目中明确声明。构建不需要游戏 PVF 或现有玩家数据库。

## 包含内容

| 位置 | 用途 |
| --- | --- |
| `Server/DfoServer/Application` | 命令入口与应用装配 |
| `Server/DfoServer/Game` | 会话、组队、副本及团本业务 |
| `Server/DfoServer/GameWorld` | 从游戏资源建立的目录与规则 |
| `Server/DfoServer/Network` | 协议解析、处理、封包与展示投影 |
| `Server/DfoServer/Persistence`、`Sqlite` | SQLite 仓储、迁移及建表 SQL |
| `Server/DfoServer/SelfTests` | 单元、资源及 TCP 回归代码 |
| `Server/DfoServer/Resources`、`GmWeb` | 编译必须保留的配置与网页资源 |
| `Tools/PvfLib` | 只读 PVF 解析库 |
| `Tools/ArchitectureCheck` | 随主项目构建执行的分层分析器及其自测 |
| `docs` | 版本来源、已知问题、交付验证与文件校验清单 |
| `插件/` | 可选的第三方客户端 DLL 插件，每个插件一个子目录，不参与服务端构建 |

保留了已部署的组队 UDP 中继、漩涡退场／撤退和黑白世界入口置灰修复。完整 Boss 流程仍待验证；详细边界见 `docs/KNOWN_ISSUES.md`。

## 本地运行

### 需要另外准备的资源

源码包不包含玩家存档、生产数据库、生产连接配置、日志、证书、管理令牌、游戏客户端和 `Script.pvf`。运行游戏服务或资源回归时，需要团队自行提供匹配版本的 PVF，并记录其 SHA256 以便在同一资源版本上复现：

```powershell
Get-FileHash 'D:\game-resources\Script.pvf' -Algorithm SHA256
```

可选 `DisplayCompat.world.json` 是显示几何资源，本包也未携带；需要匹配客户端几何效果时单独提供。未提供时服务端使用空覆盖，不能声称与现有客户端几何配置相同。协议运行端口及客户端版本也需匹配。

### 启动示例

下面以 Windows PowerShell 为例，使用回环地址、独立端口和全新存档目录启动。先将 PVF 路径改成你本机已有文件的路径。服务端的相对资源路径以程序集目录解析，因此示例一律传绝对路径。

```powershell
$root = (Get-Location).Path
$pvf = (Resolve-Path 'D:\game-resources\Script.pvf').Path
$run = Join-Path $root ('runtime\' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
New-Item -ItemType Directory -Path $run -ErrorAction Stop | Out-Null
$dll = Join-Path $root 'Server\DfoServer\bin\Release\net10.0\DfoServer.dll'
$resources = Join-Path $root 'Server\DfoServer\Resources'
dotnet $dll --listen-ip 127.0.0.1 --server-ip 127.0.0.1 --public-address 127.0.0.1 --channel-port 15100 --game-port 15101 --native-port 15106 --channel-entry-port-base 15300 --party-relay On --party-relay-base-port 15200 --party-relay-pool 64 --gm-port 0 --gm-web-port 0 --registration-port 0 --recharge-web-port 15104 --pvf-path $pvf --resources-dir $resources --data-dir "$run\Data" --log-dir "$run\Logs" --file-logs On
```

每次使用新运行目录，避免上次的 `stop.request` 阻止启动；服务端会为该目录建立新数据库。停止时在另一个终端向该次运行的 `Logs/stop.request` 写入空白内容，或按 Ctrl+C，并等待正常退出。需要 world 文件时在运行参数末尾追加 `--display-world-path` 及其绝对路径。

`start-server.bat` / `start-server.sh` 保留原有 **Debug** 输出回退方式；使用前需执行 `dotnet build ServerS5A9.slnx -c Debug` 并传好资源参数。本包不包含配套桌面启动器项目。

## 测试

先阅读 `CONTRIBUTING.md`。核心自测包含大量用例，部分会使用临时数据库及回环端口：

```powershell
dotnet ./Server/DfoServer/bin/Release/net10.0/DfoServer.dll --selftest-core
```

缺少 PVF 时，个别资源检查会显示 `SKIP`；退出码、首个失败及实际运行范围都要保留，不可将 `SKIP` 写成通过。本次交付实际构建和测试结果见 `docs/VALIDATION.md`。

## 安全提示

源码保留默认开发账号及其演示口令摘要，详见 `Server/DfoServer/Game/Auth/LoginCredentials.cs` 和 `Server/DfoServer/Game/Auth/AuthenticationService.cs`；它们属于现有业务行为。共享源码后，团队成员可以看到该默认入口；如果要对外部署，请先评估并处理开发登录入口。不要把生产账号和令牌写回源码。

## 来源与鸣谢

- 特别鸣谢本项目「某位不愿留名的人流大夫」为 95 的长期付出。
- 服务端底板来自 **95JP 全体开发组** 的开源版本；本仓库为个人维护的联机修复分支，不代表开发组官方。
- PVF 修改参考：**王富贵**

