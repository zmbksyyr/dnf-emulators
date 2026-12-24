# 115US 末世录 · 公开源码与开发笔记

**2026 年 12 月 24 日源码快照**　[开发笔记](reference/README.md) · [实战排错](reference/field-guide.md) · [源码与资源边界](docs/scope.md) · [平台差异](docs/platforms.md) · [English](README.en.md)

115US 是面向 Windows 本地环境和 Linux 服务端的游戏服务项目。本仓库收录网关、账号与角色存储、玩家登录器、桌面工作台、网页管理后台、GM 桌面端与桥接程序的开发代码，同时整理多人联机、角色养成、副本、汉化和运维中的修改经验。

> **下载前请读**  
> 本次发布供阅读源码、比较版本和研究设计。游戏本体、客户端资源、运行库成品和服务器数据需另行准备。公开快照缺少部分源文件、协议模板与嵌入资源，无法直接完整构建。此次整理没有运行编译、自动测试、服务或游戏。历史文档中的测试结论仅适用于当时记录的版本和范围。

## 1. 从目标找到代码

| 想了解什么 | 从这里开始 | 下一步 |
|---|---|---|
| 本地启动、进度条、端口选择 | [工作台 LocalDesk.cs](tools/cloud-manager/LocalDesk.cs) | [频道与游戏端口 PlayerLink.cs](tools/cloud-manager/PlayerLink.cs) |
| 玩家登录、切换本地与外网 | [clientlogin 入口](windows/launcher/cmd/clientlogin/main.go) | [工作台启动参数和 server.json](windows/launcher/internal/clientlogin/workbench_windows.go) |
| 频道选择、进入城镇、房间状态 | [Windows 网关](windows/server/cmd/wireprobe) | [领域服务目录](windows/server/internal) |
| Linux 服务如何编排 | [gateway.py](linux/server/scripts/linux/gateway.py) | [服务定义](linux/server/scripts/linux/dfo115.service) · [存储辅助](linux/server/scripts/linux/storage.py) |
| 查看管理后台、活动、CDK、反馈 | [5051 后台](windows/server/cmd/gmtool) | [登录器 API](windows/server/cmd/gmtool/launcher_api.go) |
| 本地 GM 浏览资源、编辑角色 | [gmlocal](windows/launcher/gm/cmd/gmlocal) | [目录对话框](windows/launcher/gm/cmd/gmlocal/dialog.go) · [远端请求](windows/launcher/gm/cmd/gmlocal/remote.go) |
| GM 网页能打开但操作失败 | [5051 代理](windows/server/cmd/gmtool/launcher_gmbridge.go) | [GM 桥](windows/launcher/gm/cmd/gmtool) · [发放后刷新](windows/server/cmd/gmtool/launcher_gmbridge_refresh.go) |
| 装备、任务、掉落与奖励 | [资源目录解析](windows/server/internal/catalog) | [物品](windows/server/internal/inventory) · [任务](windows/server/internal/quest) · [奖励](windows/server/internal/reward) |
| 多人、公会与团本 | [社交](windows/server/internal/social) | [军团](windows/server/internal/legion) · [团本](windows/server/internal/raid) |
| 数据库与兼容升级 | [SQLite 迁移](windows/server/internal/database/sql/sqlite/migrations) | [查询](windows/server/internal/database/sql/sqlite/queries) · [存档约定](windows/server/internal/savecontract) |
| 输入法、字体、物品提示 | [客户端扩展源码](windows/client-patchs) | [显示问题记录](reference/history/display.md) |
| 查某次方案为何回退 | [按批次检索](reference/README.md) | [合并依据](reference/notes/02.md) · [验收与复盘](reference/notes/03.md) |

## 2. 下载与阅读

```sh
git clone --single-branch --branch master https://gitee.com/its_so_red_that_it_turns_grey/115us-public.git
cd 115us-public
git log -1 --oneline
```

要在后续更新时保留本地工作，先在自己的分支修改。引用问题时附上提交号、平台和文件路径。同名文件在两个平台的实现可能不同。

```text
windows/
  server/                 dfolan 模块，Windows 服务端
  launcher/               dfolauncher 模块，玩家登录器及辅助工具
    gm/                   dfolauncher/gm 独立模块
    third_party/          登录器引用的本地 WebView2 依赖
  legacy-launcher/        较早的 C# 启动器和 GM 界面
  client-patchs/          客户端扩展，沿用原目录拼写
  mods/                   模组示例和管理界面
  scripts/                原工程构建与资源协助脚本
linux/
  server/                 Linux 服务端分支
  launcher/               云服配套的 Windows 登录器和 GM
  client-patchs/          云服分支中的配套扩展
tools/
  cloud-manager/          Windows 桌面工作台及输入配置处理
  cloud-sync/             云服资料同步相关代码
  server-launcher/        C# 服务端启动和网络检查
  equipment/              装备模拟器网页与代理
  skills/                 技能词条生成页面和辅助代码
reference/                按问题、批次、专题整理的经验
docs/                     发布范围、差异与文件摘要
```

`linux/launcher` 的目录名标记所配套的服务端。它包含 Windows UI 代码，不能由路径推断运行平台。对照两个版本时，请从 [平台差异清单](docs/platforms.md) 开始。这里的 `windows/server` 与 `linux/server` 分别对应原工程的 `server/work/dfo-lan`。仓库根目录没有统一的 `go.mod`。

## 3. 组件之间如何协作

```text
工作台 ── 选择客户端、检查端口、编排单机服务 ──→ 本地环境
   └──── 导出玩家连接配置 ──→ 独立玩家登录器
                                  ├──→ 5051 登录与分发接口
                                  └──→ 游戏端 → 频道目录 → 游戏网关
                                                              ├─ 内容目录与领域服务
管理者 → 桌面 GM / 浏览器 → 5051 管理后台 → GM 桥            └─ SQLite
                                    └──→ 在线刷新通知 → 网关
```

### 本地启动与外网配置

本地工作台检查客户端目录、预检端口并等待关联服务就绪。工作台拉起登录器时传入客户端路径，登录器先确认 `DFO.exe` 与同目录 `Script.pvf` 存在，再使用本地目标。工作台与登录器各自拥有进程生命周期，退出登录器后服务可能仍在运行。

独立启动登录器时，程序可以从所在目录读取 `server.json`。下例仅演示字段，示例地址不能用于连接真实服务器。

```json
{
  "version": 1,
  "ip": "192.0.2.10"
}
```

此格式只携带版本和 IPv4 地址。已锁定的分发目标会拒绝导入。请把管理配置、SSH 连接信息和玩家配置分开保存。当前外网导入代码构造的是 HTTP 地址，实际部署前应评估传输保护和访问边界。

| 组件 | 工作台单机配置 | 排查提示 |
|---|---|---|
| 登录与管理 | 5051 | 登录与管理共用进程时仍应单独限制管理入口 |
| GM 资源桥 | 5052 | 检查后台代理、桥接进程及资源加载是否各自正常 |
| 频道目录 | 首选 7001，备用 27001–27032 | 以工作台实际选中的端口为准 |
| 游戏监听 | 7101–7146，共 46 个 | 本机工作台使用回环地址 127.0.0.2 |

以上取自本次 [PlayerLink.cs](tools/cloud-manager/PlayerLink.cs)。旧版启动器、独立网关和云服可能使用其他范围，部署时应核对相应分支的活动配置。端口表用于读代码和排查冲突，请勿据此向公网开放整组管理端口。

### 三个 GM 入口

1. **管理后台**位于服务端 `cmd/gmtool`。处理管理页面、登录器接口、运营配置和 `/gm/` 代理。
2. **GM 桥**位于登录器独立模块 `gm/cmd/gmtool`。根据宿主提供 HTTP 或标准输入输出接口。两个 `gmtool` 的包名相近，构建时要记录模块和输出名称。
3. **桌面 GM** 位于 `gm/cmd/gmlocal`。Windows 管理机负责界面和本地资源检索，涉及玩家数据的操作交由授权服务处理。图片不可见时先看本地资源加载，写入失败再查后端操作与授权。

### 规则、存档与多人状态

- **内容来源**　从 [gamedata](windows/server/internal/gamedata) 找到读取入口，追到 catalog 的索引和脚本解析，再看领域服务执行。历史导出 JSON 仍可能存在，先确认当前程序是否读取该文件。
- **状态归属**　账号、角色、在线会话、队伍与副本各自有生命周期。组队问题要分别记录两个玩家的视角，观察邀请、入场、换房、掉线与回城。
- **持久化**　现行存储使用 SQLite。检查实际打开的路径和迁移编号。一致性备份应覆盖已提交的数据，仅复制正在写入的主数据库文件可能漏掉 WAL 中的内容。
- **交易与通知**　道具到账、流水落库、在线客户端刷新是三个观察点。遇到界面未刷新先核对交易结果，重复发放可能产生重复奖励。

## 4. 开发环境与构建前提

| 工程 | 源码中声明的环境 | 需要另行准备 |
|---|---|---|
| [Windows 服务端](windows/server/go.mod)、[Linux 服务端](linux/server/go.mod) | Go 1.26.0，SQLite | 协议模板、相应的资源读取实现、匹配的游戏数据与配置 |
| [玩家登录器](windows/launcher/go.mod) | Go 1.26.0，Windows WebView2，本地 replace | WebView2 运行时与加载器、嵌入资源、版本图标等 |
| [GM 子模块](windows/launcher/gm/go.mod) | 独立 Go 模块 | 兼容层模板、图标和本地资源，连接时需要授权服务 |
| [工作台](tools/cloud-manager/SshManager.csproj) | .NET 10 Windows Forms，SSH.NET | 项目声明的 GroupCard.png 和发布所需的配套文件 |
| 客户端扩展 | C、C++、Python、部分汇编 | 与各子项目匹配的编译器、SDK 和获授权的资源 |

**此快照无法直接完成全量构建。** 读取 [缺件及来源说明](docs/scope.md) 后，在独立副本中准备依赖。部分历史脚本假设原工程的目录结构、盘符或安装位置，运行前应检查输入、输出和覆盖目标。请勿直接在有玩家存档的环境运行。

下表可用于定位构建入口。它们仅描述源码组织，本次未执行。

| 目标 | 工作目录 | 入口 |
|---|---|---|
| Windows 游戏网关 | `windows/server` | `./cmd/wireprobe` |
| Linux 网关及管理服务 | `linux/server` | `./cmd/wireprobe`、`./cmd/gmtool`、`./cmd/dfo-tool` |
| 管理 CLI 与内容检查 | 对应平台的 `server` | `./cmd/admin`、`./cmd/dfo-tool` |
| 玩家登录器 | `windows/launcher` | [build-clientlogin.ps1](windows/launcher/build/build-clientlogin.ps1) |
| 桌面 GM | `windows/launcher` | [build-gmlocal.ps1](windows/launcher/build/build-gmlocal.ps1)，代码位于独立的 `gm` 模块 |
| 工作台 | `tools/cloud-manager` | `SshManager.csproj`，程序入口为 [Program.cs](tools/cloud-manager/Program.cs) |

## 5. 修改经验与反馈

[独立参考目录](reference/README.md)收录 292 个历史批次和 265 篇专题索引。每类标明有正文摘录的数量。要找某次修复，先读 [实战排错](reference/field-guide.md)，再查批号和后续反馈。原讨论、候选、设计草案和实机确认的范围各不相同。

| 时间 | 适合回看的问题 |
|---|---|
| 2026 年 10 月 | 角色身份、多人互见、组队入场、GM 在线刷新、门票扣除和事务 |
| 2026 年 11 月 | Linux 数据盘、字体排版、职业移植回退、装备库绑定与品级 |
| 2026 年 12 月 | 工作台分工、选服进度、独立登录器配置及中文选字 |

本快照中工作台项目版本为 **2.2.2**，Windows 玩家登录器入口版本为 **1.1.1**。中文角色名选字上屏有专项确认。工作台自动处理输入配置、独立补丁界面和角色创建完整流程需要分别验证。版本号不代表整个仓库已经验收。

提交问题时建议附上以下信息。请用虚构名称和最小示例，删去玩家标识、管理凭据和网络地址。

```text
提交号与平台
使用入口及模块版本
前置条件与最短复现步骤
预期表现与实际表现
首次出现的版本、可复现次数
已排除的原因和仍未验证的范围
脱敏后的错误摘要
```

## 6. 来源、许可与致谢

感谢 [115US 原项目](https://gitgud.io/fuckworld/115/-/tree/main)、[qifei 的登录器项目](https://gitgud.io/qifei/115us-dfolauncher) 和各依赖项目的作者及社区贡献者。以上为项目资料记录的来源，当前快照包含后续修改。

仓库保留建库时已有的[木兰宽松许可证第 2 版](LICENSE)，并在 [Windows](windows/LICENSE) 和 [Linux](linux/LICENSE) 树中保留服务端来源工程的 GPLv3 文本。根许可证不覆盖另有许可的代码，也不代表有权重新许可第三方作品。登录器、GM、WebView2、MinHook 等请分别核对原项目声明、源码文件头和所附许可。未明确授权的材料请先向权利人确认使用和分发范围。

请仅使用有权使用的客户端及数据。公开库不提供游戏资源下载、玩家数据库或任何可用于管理实际服务器的凭据。
