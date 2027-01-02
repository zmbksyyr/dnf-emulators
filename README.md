# DNF 模拟端开源项目聚合镜像

[![Daily mirror](../../actions/workflows/mirror.yml/badge.svg)](../../actions/workflows/mirror.yml)

按游戏等级/版本聚合 DNF 各版本模拟端开源项目，只做源码镜像与索引。功能实现与问题反馈以各上游为准；配套客户端与发布包另存在百度网盘 `DNF模拟端聚合资源/<等级>/<目录>/`，作为可运行基底，上游有更新时再补充。 维护、新增上游与网盘归档流程见 [`docs/整理规则.md`](docs/整理规则.md)。

## 目录结构

```text
60/    dnf-60-server/  dnf-classic/  dnf60-a4/  60ACT8/  act4-serve/
70/    Server-70s3a3/  Launcher-70s3a3/
85/    rednf/
86/    86JP/  86JPGMTool/  S4A12ClientPatch/  ServerS4A21/  S4A21GmTool/  S4A21ClientPatch/  DNF-Server-86-Version/
90/    ServerS5A3/  PurpleMagic/  DNF90GM/  90UD/  90CN-qun962520537/  launcher-gm-qun962520537/
95/    95JP-Store/  ServerS5A9/
100/   poemtry-of-elves/  dof100service/  100cn-diancang/  dnf100-cn-mysql/
110/   110cn/  S9A5Server/  S9A5ClientPatch/
115/   115us-public/  115cn-public/  dnf115cn-go/  retry-alley/
```

一级目录按等级/版本划分，二级目录沿用上游仓库原名。
每个上游的完整提交历史重写合并进唯一 `main`，新旧 SHA 对照见 [`docs/history-map/`](docs/history-map/README.md)；
`〔上游〕` 有原作者上游仓库并每日自动同步；
`〔网盘〕` 来源为百度网盘分享的源码包（无原作者上游，由本镜像代管）；
`〔非模拟端〕` 源码重建或完全重写，而非传统模拟端；
`〔客户端〕` 百度网盘 `DNF模拟端聚合资源/<等级>/<目录>/` 备有可运行客户端或单机整合包。

## 等级索引

### 60 · 2008 经典 60

| 目录 | 组件 | 来源（作者 · 贴吧作者与原帖） | 说明 |
|---|---|---|---|
| [`dnf-60-server`](60/dnf-60-server) 〔上游〕 〔非模拟端〕 | 服务端 / 登录器 / 补丁 / Web 控制台 | onlyGuo · 张萌萌的 2026-12-20 [p/11314177799](https://tieba.baidu.com/p/11314177799)《我把 2008 年的那个 DNF，又重写了》 | Java 27 + Spring Boot 4.2 + Netty + Vue 3 + MySQL 8.4；Java 重写 60 服务端，210 个协议脚本走 GraalJS 热更新，含 Web 控制台、PVF 编辑、登录器与客户端补丁；仅重制服务端，在「进化之光」客户端测试通过；`client-patch/DNF_test.exe`（约 24.6 MiB）超 20 MB 被剔除。 |
| [`dnf-classic`](60/dnf-classic) 〔上游〕 〔非模拟端〕 | 客户端 + 服务端 | 1moreScene · 薄许烟一缕_ 2026-12-20 [p/11315560536](https://tieba.baidu.com/p/11315560536)《rust开源重制客户端&服务端发布》 | Rust 源码级重制 60 客户端 + 服务端（参考 Citris 60），目标跨平台；已接入 PVF/ANI/UI/NPK/音效与频道、角色、装备、副本、组队、PVP 等；发布包约 0.9 GB 但无公开下载链接，需按 README 自行构建打包。 |
| [`dnf60-a4`](60/dnf60-a4) 〔网盘〕 〔客户端〕 | 服务端 / 客户端补丁 / 登录器 / GM | 唐泽雪穗狐 2026-11-18 源码包；无贴吧原帖 | 按客户端二进制逆向的 `CHINA_SEASON2_ACT5` 60 级服务端，Java 25 + Netty 4.2 + SQLite；覆盖账号角色、技能任务、强化/增幅/附魔、商城、公会、PVP、死亡之塔、副本等，附 C++ 客户端补丁、登录网关、WPF 启动器与 GM 指令；需自备客户端与 `Script.pvf`。 |
| [`60ACT8`](60/60ACT8) 〔上游〕 〔客户端〕 | 服务端 / 登录器 / GM / 客户端补丁 / 网页 GM | Faker567 · 贴吧用户_att8AGK 2026-12-28 [p/11344319037](https://tieba.baidu.com/p/11344319037)《60ACT8暗夜降临（开源）》 | ACT8（第一季第八章「暗夜降临」）客户端脱壳与服务端模拟，GPL-3.0；单仓库双发布线 V（原版净化）/ V1.0（自研扩展，含 105 度游戏管家、51 项活动、时装分解与宠物转化），共用 .NET 服务端 `Citris60.Server`（`VanillaEdition` 开关），含玩家/万能一键登录器、远程网页 GM 与客户端补丁；客户端基础包与两版 Overlay 走 Release 分卷分发；仓库内部分二进制文件为 Git LFS 指针（上游 LFS 对象不可用），需从上游 Release 或网盘获取，未实测；网盘 `60/60ACT8/` 备有 `1228ACT8开源(发布版V1.0).7z`、`1228ACT8开源（发布版V）.7z`（各约 1.4G）、`（通用）60ACT8核心文件.docx` 与 `（1228下午初版，账号无法注册补丁）60ACT8_20261228_hotfix.zip`。 |
| [`act4-serve`](60/act4-serve) 〔上游〕 〔客户端〕 | 服务端 / GM | q997822739-afk · 唐泽雪穗狐 2026-11-25 [p/11229512168](https://tieba.baidu.com/p/11229512168)《ACT4开源修复仓库分享后续更新都发这》 | Java 服务端，面向 60 级 CHINA_SEASON2_ACT5（ACT4）客户端逆向实现，AGPL-3.0；含游戏逻辑、网络层、协议、PVF 解析、数据持久化与 GM 命令，侧重群服外网与组队/附魔/决斗场/公会技能修复；无 Release，仓库无超 20 MB 文件与 Git LFS 指针，不含客户端与 PVF，需自备客户端；网盘 `60/act4-serve/` 备有原帖分享的 `2K唐泽雪穗狐60ACT4修复外网源码` 目录（6 个文件），未实测。 |

### 70 · 70S3A3

| 目录 | 组件 | 来源（作者 · 贴吧作者与原帖） | 说明 |
|---|---|---|---|
| [`Server-70s3a3`](70/Server-70s3a3) 〔上游〕 〔客户端〕 | 服务端 | Meowmeow-creator · NA、、 [p/11286611562](https://tieba.baidu.com/p/11286611562)《70S3A3 CN模拟端 2.0》 | FG175 基线 145 份源码，现 150 份开发 / 155 份联合修复候选，稳定区与研究区分离；CI 仅验证结构与编译；楼主称「基本完结」，只修影响游戏的 BUG。 |
| [`Launcher-70s3a3`](70/Launcher-70s3a3) 〔上游〕 | 启动器 | Meowmeow-creator · NA、、 2025-11-12 [p/11188162551](https://tieba.baidu.com/p/11188162551)《70S3A3 CN模拟端源码 v0.8》 | Tauri 2 + Rust + TypeScript；一键起服、查存档账号角色、本机 GM；起服/角色/GM 已实测，清图与自动拾取代码已接但未真实验证。 |

### 85 · 台服 1031

| 目录 | 组件 | 来源（作者 · 贴吧作者与原帖） | 说明 |
|---|---|---|---|
| [`rednf`](85/rednf) 〔上游〕 〔非模拟端〕 | 服务端（源码重建） | LoyieKing · 紫啊阿夜 2025-10-14 [p/11104835079](https://tieba.baidu.com/p/11104835079)《rednf - 台服服务端源码重建版，源码公开！》 | 台服 1031 原版服务端源码重建，14 个 `df_*_r` 服务由 C++/CMake 重建、可直接替换原版 ELF；含 Docker、MySQL 初始化、启停脚本与拍卖行机器人；`secsvr` 三件套暂无一键构建；作者称不含 PVF 与客户端，仍计划逆向客户端并继续更新。 |

### 86 · 86JP（S4A12 / S4A21）

| 目录 | 组件 | 来源（作者 · 贴吧作者与原帖） | 说明 |
|---|---|---|---|
| [`86JP`](86/86JP) 〔上游〕 | 服务端 | rewio · 风骑士；原帖未定位，相关帖 [p/10810758139](https://tieba.baidu.com/p/10810758139)《【DXF】S4A12客户端+源码发布》（贝拉贝拉的头巾 2026-06-21，未确认同源） | S4A12 服务端研究版（Patch/Server/Tool/Docs），BUG 较多，需自备 `Script.pvf`，不带预编译产物；基线库 `86jp-database-v1`。 |
| [`86JPGMTool`](86/86JPGMTool) 〔上游〕 | Web GM | rewio · 风骑士；同上 | S4A12 独立 Web GM，操作 `inventory.db` 与 `Script.pvf`（端口 5050）；支持账号、角色、背包、任务、装备、属性编辑。 |
| [`S4A12ClientPatch`](86/S4A12ClientPatch) 〔上游〕 | 客户端补丁 | rewio · 风骑士；同上 | `Az.dll` 经 `GameGaurd.dll` 加载插件，提供控制台日志、自定义收发包、阻止客户端最小化；`86JP.ini` 配置。 |
| [`ServerS4A21`](86/ServerS4A21) 〔上游〕 | 服务端 | rewio · 风骑士；相关讨论 [p/11256337453](https://tieba.baidu.com/p/11256337453) | S4A21 服务端研究版，持续补副本、背包/GM、拍卖与持久化；BUG 较多，不再附种子库，需自备 `inventory.db`；A12/A21 的 ItemCore 与 DLL 不通用。 |
| [`S4A21GmTool`](86/S4A21GmTool) 〔上游〕 | Web GM | rewio · 风骑士；同上 | S4A21 独立 Web GM（端口 5051），适配 99 字节 ItemCore 与新背包/任务/称号/成就表，仅兼容 A21 数据库。 |
| [`S4A21ClientPatch`](86/S4A21ClientPatch) 〔上游〕 | 客户端补丁 | rewio · 风骑士；同上 | `az.dll` 修复 EXE IAT、明文字符串、socket staging 与回城 UDP 监听，加载 `GameGaurd.dll` 插件；含 Extensions 扩展示例。 |
| [`DNF-Server-86-Version`](86/DNF-Server-86-Version) 〔上游〕 〔客户端〕 〔非模拟端〕 | 服务端 + GM 后台 | Gloria-GK-406 · 落叶丶无痕😇 2026-12-20 [p/11314895277](https://tieba.baidu.com/p/11314895277)《【JP 86 A21】0.4.2 服务端堂堂发布》 | .NET 10 日服 Act.86 服务端（致谢 rewio ServerS4A21），单进程含游戏服务、登录网关与网页 GM，SQLite 开箱即用；覆盖角色、技能、副本、装备、商店、组队、公会、任务、决斗场与活动，目标补齐 A21 全部协议；兼容 rewio 登录器；当前 Release v0.4.4（2026-12-27）；网盘备有 0.4.0 单机包 `DNFClient-0.4.0-OneKey.zip`。 |

### 90 · 90CN S5A3 / 90USDFO

| 目录 | 组件 | 来源（作者 · 贴吧作者与原帖） | 说明 |
|---|---|---|---|
| [`ServerS5A3`](90/ServerS5A3) 〔上游〕 〔客户端〕 | 服务端 | Cec1c · 袜子不干怎么办 [p/11121850723](https://tieba.baidu.com/p/11121850723)、发布帖 [p/11259934353](https://tieba.baidu.com/p/11259934353) | 90CN Go 服务端，Docker + MariaDB，120 频道表、双组 Buff、公会、排行、组队中继、PVF 镜像；公开包至 V221（Pack A 无剑影 / Pack B 含剑影）；须用 Docker 配置生成器，切勿裸跑二进制；网盘 `PurpleOnline/` 备有 `2026.11.3_Client.7z` 与脱敏 Docker 配置包。 |
| [`PurpleMagic`](90/PurpleMagic) 〔上游〕 | 登录器 / 网关 / GM | Cec1c · 袜子不干怎么办 [p/11259934353](https://tieba.baidu.com/p/11259934353)《『轻装上阵』PurpleMagic V218 Final-发布》 | 玩家登录器 + 更新网关 + React GM Console + .NET 引擎 + MariaDB；支持 PVF 索引、自动福利、活动管理、QQ 绑定，兼容 S5A3/S5A9；作者称公开完结封版。 |
| [`DNF90GM`](90/DNF90GM) 〔上游〕 | 独立 Web GM | Cec1c · 袜子不干怎么办；同上 | 从 ServerS5A3 提取；账号/角色查询、PVF 物品搜索、邮件发物、福利规则、在线状态与活动配置；需 MariaDB 与匹配 PVF。 |
| [`90UD`](90/90UD) 〔上游〕 〔客户端〕 | 服务端 / 登录器 / GM 后台 / 组队中继 | 90USDFO（jzy76471795-eng） · Meroy鑫 2026-12-22 [p/11322391183](https://tieba.baidu.com/p/11322391183)《90US 自上次 GitHub 同步以来的更新记录》 | 90USDFO 自建 90 服务：Python 3.12 服务端 + Go GM 后台与组队中继 + WPF 登录器；现役 1.5.40 RC9；不含游戏资源与签名构建输入，需自备客户端、`Script.pvf` 等；`RotatingBackground3.png`（约 24.8 MB）超阈值被剔除；网盘备有 `90UD-客户端-v2026.12.02-hotfix.2-完整.zip`，12 月 22 日 RC9 更新采用手动覆盖根目录登录器与签名清单。 |
| [`90CN-qun962520537`](90/90CN-qun962520537) 〔上游〕 〔客户端〕 | 服务端 / 玩家网关 | MoKE-S · 远古之王菠萝地 2026-12-31 [p/11357363220](https://tieba.baidu.com/p/11357363220)《【免费开源】自费修复版自认为几乎完美的90CN》 | 墨客 90CN 社区版一号仓库，基于朱乃袜子团队（Cec1c/PurpleMagic、ServerS5A3）2026-12-28 开源版二开修复；Go 1.26.5 游戏服 `Mo90Server` + 玩家网关 `Mo90Gateway`（MySQL 8.0.18+），重点修复三团本攻坚组队/断线重连/战况同步、PK 匹配与自由 PK，GM 支持深渊掉落与团本配置热更新；自有代码 NOTICE 标注 GPL-3.0-only，无 Release，仓库无超 20 MB 文件与 Git LFS 指针；不含客户端/PVF/运行库，需配合二号仓 `launcher-gm-qun962520537` 与自备 90 客户端；原帖另附夸克客户端网盘与网盘 `90/90CN-qun962520537/` 备有 `墨客90CN开源客户端.7z.001`～`.007`（7 个分卷，约 12.3 GB）；未实测。 |
| [`launcher-gm-qun962520537`](90/launcher-gm-qun962520537) 〔上游〕 | 登录器 / 内辅 / GM 桌面端与网页后台 / 管理服务 | MoKE-S · 远古之王菠萝地 2026-12-31 [p/11357363220](https://tieba.baidu.com/p/11357363220)《【免费开源】自费修复版自认为几乎完美的90CN》 | 墨客 90CN 社区版二号仓库，Go + TypeScript/React + C# + Dart/Flutter + C++，含 Windows 墨客登录器、内辅（顺图/拾取/分解/出售及品级过滤）、MokeGM 桌面端、React GM 工作台网页、`GMService` 与 PVF 索引工具 `gmindex`；沿用 Cec1c/PurpleMagic 1.2.3 桌面实现并改用墨客品牌，GPL-3.0-only（见 LICENSES/NOTICE），无 Release，仓库无超 20 MB 文件与 Git LFS 指针；需自备含 `DNF.exe`、`Script.pvf` 与 `app/K7P4.dll` 等三份 DLL 的 90 客户端（同帖客户端已归档于 `90/90CN-qun962520537/`）；未实测。 |

### 95 · 95JP / S5A9

| 目录 | 组件 | 来源（作者 · 贴吧作者与原帖） | 说明 |
|---|---|---|---|
| [`95JP-Store`](95/95JP-Store) 〔上游〕 〔客户端〕 | 服务端（联机修复） | skyhen · 苍茫云海间▫ 2025-12-13 [p/11286142819](https://tieba.baidu.com/p/11286142819)《95JP开源贴 12.12》 | C#/.NET 10 + SQLite，含 PVF 解析库、自测与架构检查；保留 UDP 组队中继、漩涡退场/撤退、黑白世界入口修复；作者称魔界大战修复得差不多，完整 Boss 流程待验证；网盘备有 `再战魔界-正式服客户端-20261203.zip`。 |
| [`ServerS5A9`](95/ServerS5A9) 〔上游〕 〔客户端〕 | 服务端（S5A9 多人） | Cec1c · 袜子不干怎么办 [p/11276759986](https://tieba.baidu.com/p/11276759986)《说好的95版本》；关联 [p/11275355355](https://tieba.baidu.com/p/11275355355)、[p/11275664459](https://tieba.baidu.com/p/11275664459) | C#/.NET 10 + Docker/MariaDB 10.11+，Rust 零 GC UDP 组队边车；覆盖魔界大战、普雷、超时空漩涡、泰波尔斯；SQLite 仅历史留档、不再维护；网盘 `PurpleOnline-95/` 备有 `DNF95玩家端_v20261207.1.7z.001~004` 分卷与本地适配登录器。 |

### 100 · 100CN

| 目录 | 组件 | 来源（作者 · 贴吧作者与原帖） | 说明 |
|---|---|---|---|
| [`poemtry-of-elves`](100/poemtry-of-elves) 〔上游〕 〔客户端〕 | 服务端 | ilzr1314 · 雒花无情 2025-12-12 [p/11284699384](https://tieba.baidu.com/p/11284699384)《Poetry of elves 服务端源码 + 客户端》 | 100CN 精灵之诗 V34.1.6.0 本地服务端，C#/.NET 10 + 文件存储，含 GM Web、管理器与测试探针；已接入账号/角色/城镇/技能/任务/仓库/组队/新手副本，主线等部分未完整测完；作者称仍在测试补齐其他角色建号流程；网盘备有 `DNF_SEASON4_OB_V34.1.6.0.rar`。 |
| [`dof100service`](100/dof100service) 〔上游〕 〔客户端〕 | 服务端 + GM 控制台 | nnlt（城北徐公没我帅） · 唐泽雪穗狐 2026-12-14 [p/11292994537](https://tieba.baidu.com/p/11292994537)《Y佬100cn版本开源客户端可以复用告别mod时代》 | DNF100（S9A1）本地学习/测试服务端，.NET 10 + SQLite，`BUILD.bat` 一键生成 WinForms 控制台 + `Server/`；面向 WeGame DNF100 37.9.13，内置精简启动器与网页 GM；仅个人本机单机学习测试；原帖称后续更新不再开新帖，并给出同作者 `gitee.com/nnlt/dnf-gmtool` 线索（未纳入聚合）；网盘 `100客户端-Y/` 备有 `DNF100-37.9.13.0.7z.001~007`。 |
| [`100cn-diancang`](100/100cn-diancang) 〔网盘〕 〔客户端〕 | 服务端 / 启动器 / MOD 与 GM / 客户端组件 | 100CN 典藏单机版作者（源码包未署名）；随 2026-12-22 V1.0 源码包发布，无贴吧原帖 | 100CN 典藏单机版 V1.0 修复源码（`20261222-065933`）：.NET 10 服务端（精灵之诗 FreshRoot 分支）、WinForms + WebView2 启动器、MOD 管理核心与 C++ 客户端组件；不含客户端、第三方引擎源码与存档。 |
| [`dnf100-cn-mysql`](100/dnf100-cn-mysql) 〔上游〕 | 服务端 / 登录器 / GM 后台 / 部署工具 | hackno0 · 林深迷了路 2026-12-23 [p/11324385521](https://tieba.baidu.com/p/11324385521)《100cn开源 单机改联网-重构数据库-适配登录器GM后台》 | 基于甘之克少 100CN 典藏单机版的联机测试快照，C#/.NET + MySQL 8.4（Docker）+ 简易注册登录器与 GM 后台，Linux 服务端 + Windows x64 客户端；当前 Release v0.1.0-test 附 31 卷约 33.1 GB 客户端分卷与运行包，仅提供搭建、注册登录与 GM 测试入口，任务/副本/商城待逐项验证；仓库无超 20 MB 文件与 LFS 指针；未实测。 |

### 110 · 110CN 幽暗岛 / S9A5

| 目录 | 组件 | 来源（作者 · 贴吧作者与原帖） | 说明 |
|---|---|---|---|
| [`110cn`](110/110cn) 〔上游〕 〔客户端〕 | 服务端（110 幽暗岛） | 1906879626 · 银耳而😄 2025-12-05 [p/11260941469](https://tieba.baidu.com/p/11260941469)《110台改，幽暗岛版本开源》 | 110CN 幽暗岛服务端，C#/.NET 10 + MySQL 8.4，含云登录器、GM 管理台、抓包与资源工具及客户端插件；覆盖 110 装备体系、巴卡尔/幽暗岛、公会拍卖等；实验性项目；跑 110CN 需启用 `Client110BridgeEnabled` 与 `Client110Profile.json`；网盘备有 `DNF_SEASON4_OB_V34.3.1.2_Full.exe` 及 17 个分卷，原帖另附夸克网盘更新链接。 |
| [`S9A5Server`](110/S9A5Server) 〔上游〕 | 服务端（S9A5） | DogDogWoW · DNF超级狂热者 2025-12-15 [p/11297075420](https://tieba.baidu.com/p/11297075420)《[开源] DOF 110 创新世纪·第十章·外传 公开》 | S9A5 服务端，Rust + SQLite；频道目录、普通/幽暗岛频道、本机网页管理；测试版，DB v1，当前仅单本地账号，多人玩法待完善。 |
| [`S9A5ClientPatch`](110/S9A5ClientPatch) 〔上游〕 | 客户端补丁（S9A5） | DogDogWoW · DNF超级狂热者；同上 | Windows x64 宿主 `GameNative.dll`（日志、网络限制、异常转储、插件加载）+ `MultiInstance.dll` 多开；提供 SPV1 x64 插件接口。 |

### 115 · 115CN / 115US 末世录

| 目录 | 组件 | 来源（作者 · 贴吧作者与原帖） | 说明 |
|---|---|---|---|
| [`115us-public`](115/115us-public) 〔上游〕 〔客户端〕 | 服务端 / 登录器 / GM 后台 / 桌面工作台 / 客户端补丁 | its_so_red_that_it_turns_grey · 若言 2026-12-24 [p/11330378574](https://tieba.baidu.com/p/11330378574)《[2027]提前的元旦礼物-115US单机/外网/汉化[开源]》 | 115US 末世录 2026-12-24 公开源码快照，Go 1.26 + .NET 10 + C/C++，含 Windows/Linux 双平台服务端、登录器、GM 后台与工作台及 292 批次开发笔记；作者自述已做成单机/外网双模式（Windows 或 Ubuntu 均可跑）、「目前只能说能玩」，10 月 19 日基于开源版本构建群服并有 200+ 群友参与反馈；原帖楼中楼另分享 `20261224更新包_工作台2.2.2与登录器.zip`；公开快照缺少部分源文件、协议模板与嵌入资源，无法直接完整构建；网盘 `DNF模拟端聚合资源/115/115us-public/` 备有 `115US独立客户端.zip`（52.2 GB）；未实测。 |
| [`115cn-public`](115/115cn-public) 〔上游〕 | 服务端 / 三合一控制台 / 登录器 / GM 页面 | its_so_red_that_it_turns_grey · 若言 2026-12-25 [p/11334070582](https://tieba.baidu.com/p/11334070582)《[2027]提前的元旦礼物2-115CN单机/外网[开源]》 | 115CN 台改（国服 115 级 CN56 1.0.3 重建）公开源码：五个服务端程序集 + 控制台 + 玩家登录器，C#/.NET 10 + SQLite，MulanPSL-2.0；含假人陪玩、CDK 兑换、GM 页面与旧存档迁移；公开版不含更新源、签名材料、客户端与游戏资源，需自备客户端；原帖楼中楼分享的 `115台改CN-丢客户端启动.zip`（912 MB，含 `作者信息.txt` 与 `解压到国服转换补丁/`）与 `三合一_1.0.2.zip`（1.1 GB，含 `DNF115-1.0.2/`）已归档至网盘 `115/115cn-public/`；上游 2026-12-29 仍在更新；未实测。 |
| [`dnf115cn-go`](115/dnf115cn-go) 〔上游〕 〔客户端〕 | 服务端 / 登录器 / 客户端补丁 / 工具 | weilan19971018-sudo · 贴吧用户_JWS5DaZ 2026-12-26 [p/11335609789](https://tieba.baidu.com/p/11335609789)《115台改太初之路修复和开源。》 | 115CN 太初之路（56.5.15.0）自研 Go 服务端 + Go 登录器 v3 源码，AGPL-3.0；含 `dstr.dat` 客户端补丁与只读 PVF 解析脚本；登录/选角/入城、装备穿戴、强化增幅/锻造/装备升级等已实机或单测，任务链、进图结算与团本未完成；不含客户端与 PVF，需自备 56.5.15.0 客户端；网盘 `115/dnf115cn-go/` 备有 `DNF太初之路.rar`（约 50.7 GB，太初之路 56.5.15.0 客户端本体）；未实测。 |
| [`retry-alley`](115/retry-alley) 〔上游〕 〔客户端〕 | 服务端 / 启动器 / GM 后台 | yuanshenqd · 贴吧用户_0aEWPty 2026-12-30 [p/11349732242](https://tieba.baidu.com/p/11349732242)《【发一个大佬做的端，开源】》 | 115CN 国庆版本（客户端基线 56.2.17.0）C#/.NET 10 服务端研究项目，含服务端、WPF 启动器、GM 管理后台与 SQLite 存档模块，提供源码构建与本机预检流程，不含预编译运行包、客户端、配置与存档；未标注许可证、无 Release，仓库无超 20 MB 文件与 Git LFS 指针；网盘 `115/retry-alley/` 备有原帖分享的 `115cn.zip`（约 51.7 GB）与 `v5优化版.zip`（约 255.4 MB），未实测。 |

## 上游最后提交日期（自动生成）

<!-- LAST-UPDATE:START -->
| 仓库 | 上游最后提交日期 |
|---|---|
| `60/60ACT8` | 2026-12-31 |
| `60/act4-serve` | 2026-12-10 |
| `60/dnf-60-server` | 2027-01-01 |
| `60/dnf-classic` | 2027-01-02 |
| `60/dnf60-a4` | 2026-11-18 |
| `70/Launcher-70s3a3` | 2026-10-30 |
| `70/Server-70s3a3` | 2026-10-30 |
| `85/rednf` | 2026-10-20 |
| `86/86JP` | 2026-08-19 |
| `86/86JPGMTool` | 2026-08-07 |
| `86/DNF-Server-86-Version` | 2027-01-02 |
| `86/S4A12ClientPatch` | 2026-08-07 |
| `86/S4A21ClientPatch` | 2026-09-21 |
| `86/S4A21GmTool` | 2026-08-30 |
| `86/ServerS4A21` | 2026-11-24 |
| `90/90CN-qun962520537` | 2026-12-31 |
| `90/90UD` | 2026-12-29 |
| `90/DNF90GM` | 2026-10-16 |
| `90/PurpleMagic` | 2026-12-25 |
| `90/ServerS5A3` | 2026-12-28 |
| `90/launcher-gm-qun962520537` | 2026-12-30 |
| `95/95JP-Store` | 2026-12-15 |
| `95/ServerS5A9` | 2026-12-19 |
| `100/100cn-diancang` | 2026-12-22 |
| `100/dnf100-cn-mysql` | 2026-12-24 |
| `100/dof100service` | 2027-01-01 |
| `100/poemtry-of-elves` | 2026-12-30 |
| `110/110cn` | 2027-01-02 |
| `110/S9A5ClientPatch` | 2026-12-15 |
| `110/S9A5Server` | 2027-01-01 |
| `115/115cn-public` | 2026-12-31 |
| `115/115us-public` | 2026-12-24 |
| `115/dnf115cn-go` | 2026-12-26 |
| `115/retry-alley` | 2026-12-29 |
<!-- LAST-UPDATE:END -->

由 Daily mirror 同步时自动刷新，请勿手工编辑。

## 自动化与克隆方式

- [`.github/workflows/mirror.yml`](.github/workflows/mirror.yml) 每天北京时间 06:00（cron `0 22 * * *`）自动运行，也可在 Actions 页面手动触发。
- 每个上游完整克隆后，用 `git filter-repo --strip-blobs-bigger-than 20M --to-subdirectory-filter <等级>/<目录>` 重写历史并合并进 `main`；无新提交时幂等跳过，单个上游失败只告警，不影响其他仓库。
- 历史中超过 20 MB 的文件会被剔除（`dnf-60-server` 的 `DNF_test.exe`、`ServerS5A9` 的 90 MB 分卷、`90UD` 的 `RotatingBackground3.png`），需要这些文件请到上游或网盘发布包获取。

## 来源与说明

- 源码著作权归各上游作者，本镜像只做收集、保存与索引，不修改上游代码。
- 「版本阶段与进度」来自上游 README 或贴吧原帖的作者自述，未在真实客户端逐项验证；贴吧信息只记录可核实的作者、日期与原帖链接。
- 仅用于开源代码保存、学习与研究，不提供游戏服务，不隶属于任何游戏开发商或发行商。
