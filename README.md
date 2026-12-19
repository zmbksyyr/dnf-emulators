# DNF 模拟端开源项目 · 按等级聚合镜像

[![Daily mirror](../../actions/workflows/mirror.yml/badge.svg)](../../actions/workflows/mirror.yml)

把分散在 GitHub / GitLab / GitGud 的 DNF 各版本模拟端开源项目，按**游戏等级/版本**聚合成一个镜像仓库，每天定时同步上游源码。本仓库只做源码镜像与索引，不替代上游，也不修改上游代码；功能实现与问题反馈请以各上游为准。

> **与 Gitea 镜像的关系**：本仓库前身为自建 Gitea（`yourong` 账号）上的 18 个 `DNF-…` 镜像仓库，现已统一迁入 GitHub 的 `main` 单主线，Gitea 侧不再维护并计划关闭。原 Gitea 镜像名、命名方式与整理出的仓库说明已并入本 README（镜像名对照见下文「旧 Gitea 镜像名对照」）。

## 目录结构

```text
70/          70S3A3（第三季第三章「异世界风云再起」）
  Server-70s3a3/  Launcher-70s3a3/
85/        台服 1031 原版服务端源码重建
  rednf/
86/          86JP，含 S4A12（早期）与 S4A21（较完善）两代
  86JP/  86JPGMTool/  S4A12ClientPatch/  ServerS4A21/  S4A21GmTool/  S4A21ClientPatch/
90/          90CN「轻装上阵」S5A3
  ServerS5A3/  PurpleMagic/  DNF90GM/
95/          95 级（95JP 魔界大战 / S5A9 多人）
  95JP-Store/  ServerS5A9/
100/         100 级（精灵之诗，100 早期）
  poemtry-of-elves/
110/         110 级（幽暗岛 / S9A5 = DOF 110 末期外传）
  110cn/  S9A5Server/  S9A5ClientPatch/
```

命名规则：**一级目录按等级/版本划分；二级目录沿用上游仓库原名，只有同名冲突时才追加后缀**。每个上游的完整提交历史都会被重写并合并进 `main` 的对应子目录，仓库只有 `main` 一条主线；重写前后的新旧 commit SHA 对照表见 [`docs/history-map/`](docs/history-map/README.md)。

### 旧 Gitea 镜像名对照（已停用）

Gitea 侧曾按全 ASCII 规则 `DNF-{等级/季度}-{组件}-{项目}-{作者ID}` 统一命名（等级/季度开头便于排序分组，作者取上游 owner、不写中文贴吧昵称）。迁移后这些名字不再使用，仅作旧记录对照：

| 本仓库目录 | 等级/季度 | 组件 | 原 Gitea 镜像名 |
|---|---|---|---|
| [`70/Server-70s3a3`](70/Server-70s3a3) | 70S3A3 | 服务端 | `DNF-70S3A3-Server-Meowmeow-creator` |
| [`70/Launcher-70s3a3`](70/Launcher-70s3a3) | 70S3A3 | 启动器 | `DNF-70S3A3-Launcher-Meowmeow-creator` |
| [`85/rednf`](85/rednf) | 1031TW（台服 1031） | 服务端（源码重建） | `DNF-1031TW-Rebuild-Server-LoyieKing` |
| [`86/86JP`](86/86JP) | 86JP-S4A12 | 服务端 | `DNF-86JP-S4A12-Server-rewio` |
| [`86/86JPGMTool`](86/86JPGMTool) | 86JP-S4A12 | GM 工具 | `DNF-86JP-S4A12-GMTool-rewio` |
| [`86/S4A12ClientPatch`](86/S4A12ClientPatch) | 86JP-S4A12 | 客户端补丁 | `DNF-86JP-S4A12-ClientPatch-rewio` |
| [`86/ServerS4A21`](86/ServerS4A21) | 86JP-S4A21 | 服务端 | `DNF-86JP-S4A21-Server-rewio` |
| [`86/S4A21GmTool`](86/S4A21GmTool) | 86JP-S4A21 | GM 工具 | `DNF-86JP-S4A21-GMTool-rewio` |
| [`86/S4A21ClientPatch`](86/S4A21ClientPatch) | 86JP-S4A21 | 客户端补丁 | `DNF-86JP-S4A21-ClientPatch-rewio` |
| [`90/ServerS5A3`](90/ServerS5A3) | 90CN-S5A3 | 服务端 | `DNF-90CN-S5A3-Server-Cec1c` |
| [`90/PurpleMagic`](90/PurpleMagic) | 90CN-S5A3 | 登录器 / GM | `DNF-90CN-S5A3-LauncherGM-Cec1c` |
| [`90/DNF90GM`](90/DNF90GM) | 90CN-S5A3 | GM 工具 | `DNF-90CN-S5A3-GMTool-Cec1c` |
| [`95/95JP-Store`](95/95JP-Store) | 95JP-S5A9 | 服务端（社区联机修复） | `DNF-95JP-S5A9-Community-skyhen` |
| [`95/ServerS5A9`](95/ServerS5A9) | 95JP-S5A9 | 服务端 | `DNF-95JP-S5A9-Server-Cec1c` |
| [`100/poemtry-of-elves`](100/poemtry-of-elves) | 100CN | 服务端 | `DNF-100CN-ElvesPoem-Server-ilzr1314` |
| [`110/110cn`](110/110cn) | 110CN（幽暗岛） | 服务端 | `DNF-110CN-YouanIsland-Server-1906879626` |
| [`110/S9A5Server`](110/S9A5Server) | S9A5（DOF 110 末期） | 服务端 | `DNF-S9A5-Server-DogDogWoW` |
| [`110/S9A5ClientPatch`](110/S9A5ClientPatch) | S9A5（DOF 110 末期） | 客户端补丁 | `DNF-S9A5-ClientPatch-DogDogWoW` |

## 版本阶段速览（避免混淆）

- **86 有两代**：`S4A12` 更早、最先停更；`S4A21` 更晚、相对完善。两者 ItemCore 结构不同，数据库与 DLL 不可混用。
- **110 目录含两类**：`110cn` 是 110 幽暗岛（110中期）；`S9A5Server` / `S9A5ClientPatch` 对应 S9A5 = DOF 110「创新世纪·第十章·外传」，是 110→115 前最后一版（2024.11.21 末期形态，喂养模式已删除）。
- **100 精灵之诗是早期在研**：V34.1.6.0，主线到天帷巨兽，团本未开。
- **rednf 不是模拟端**：对台服 1031 原版服务端 ELF 的 C++ 逆向重建，单列 `85/`。

## 官方版本更新图

下图整理 DNF 官方历年版本更新与等级节点，便于对照各模拟端所处的版本阶段（点击图片查看原图）。

[![DNF 官方版本更新图](官方版本更新图.png)](官方版本更新图.png)

## 按等级索引（等级 → 仓库）

### 70 · 70S3A3（第三季第三章「异世界风云再起」）

| 目录 | 组件 | 代码作者 | 贴吧作者 / 原帖 | 版本阶段与进度 |
|---|---|---|---|---|
| [`Server-70s3a3`](70/Server-70s3a3) | 服务端 | Meowmeow-creator | NA、、 · [p/11286611562](https://tieba.baidu.com/p/11286611562)《70S3A3 CN模拟端 2.0》 | 以 FG175 的 145 份源码为基线，现有 150 份开发候选 / 155 份联合修复候选，稳定区与研究区分离；楼主在 2.0 帖 Q&A 称「基本完结」，后续只修影响游戏的新 BUG，GM 工具 BUG 已修，PVF 可自定义；CI 只验证结构与编译，真人游戏验收需独立环境。 |
| [`Launcher-70s3a3`](70/Launcher-70s3a3) | 启动器 | Meowmeow-creator | NA、、 · 2025-11-12 · [p/11188162551](https://tieba.baidu.com/p/11188162551)《70S3A3 CN模拟端源码 v0.8》 | Tauri 2 + Rust + TypeScript；一键起服、查存档账号角色、本机 GM。作者称距首版二十天修复了数百个群友汇报的 BUG，开源相对完善的单机版本，并承诺持续更新、完善组队与 PVP；起服/角色/GM 已实测，清图/自动拾取已接入但未在真实客户端验证。 |

### 85 · 台服 1031（原版服务端源码重建）

| 目录 | 组件 | 代码作者 | 贴吧作者 / 原帖 | 版本阶段与进度 |
|---|---|---|---|---|
| [`rednf`](85/rednf) | 服务端（源码重建） | LoyieKing | 紫烟阿夜 · 2025-10-14 · [p/11104835079](https://tieba.baidu.com/p/11104835079)《rednf - 台服服务端源码重建版，源码公开！》 | 14 个 `df_*_r` 服务由 C++ / CMake 重建，可直接替换原版 ELF；提供 Docker、MySQL 初始化、启停脚本、拍卖行机器人；运行时源自 llnut 的清风 1031。作者称 24 年挖坑、今年 6 月重启并完成，用 llnut 客户端 + PVF 玩到 35 级，仍有新 BUG 发现。`secsvr` 三件套暂无一键构建、仍用原版；CC BY-NC-SA 4.0，禁止商用。 |

### 86 · 86JP（S4A12 早期 / S4A21 较完善）

**S4A12（第 4 季第 12 章，早期，最早停更）**

| 目录 | 组件 | 代码作者 | 贴吧作者 / 原帖 | 版本阶段与进度 |
|---|---|---|---|---|
| [`86JP`](86/86JP) | 服务端 | rewio | 风骑士（贴吧署名）· 原帖未定位；相关帖 [p/10810758139](https://tieba.baidu.com/p/10810758139)《【DXF】S4A12客户端+源码发布》 | 含 Patch/Server/Tool/Docs 与 PvfProxy；处于研究完善阶段、BUG 较多；不再附预编译产物，需自备 `Script.pvf`，基线库 `86jp-database-v1`。 |
| [`86JPGMTool`](86/86JPGMTool) | Web GM | rewio | 风骑士 · 同上 | 独立进程操作 `inventory.db` 与 `Script.pvf`，端口 5050；账号/角色/背包/任务/装备/属性/点数编辑。源码自包含可独立构建，win-x64 完整回归，linux-x64 仅验证到发布产物层。 |
| [`S4A12ClientPatch`](86/S4A12ClientPatch) | 客户端补丁 | rewio | 风骑士 · 同上 | `ijl15.dll` 用原版 IJL，`Az.dll` 固定加载 `GameGaurd.dll` 插件链，由后者加载其他插件；控制台日志、自定义收发包、阻止客户端最小化。偏研究型补丁工程，`86JP.ini` 可配置调用链与开关。 |

**S4A21（第 4 季第 21 章，较完善）**

| 目录 | 组件 | 代码作者 | 贴吧作者 / 原帖 | 版本阶段与进度 |
|---|---|---|---|---|
| [`ServerS4A21`](86/ServerS4A21) | 服务端 | rewio | 风骑士 · 相关讨论 [p/11256337453](https://tieba.baidu.com/p/11256337453)（帖文称「rewio大佬的86S4A21」） | 含 Patch/Server/Tool/Docs，持续补业务规范、副本、背包/GM、副职业、ClockService、拍卖与持久化；BUG 较多；不再附 SQLite 种子库，需自备或生成 `inventory.db`。A12 与 A21 的 ItemCore 结构不同，数据库与 DLL 不可混用。 |
| [`S4A21GmTool`](86/S4A21GmTool) | Web GM | rewio | 风骑士 · 同上 | 由 A12 工具迁移，端口 5051，适配 A21 的 99 字节 ItemCore 与新背包/任务/称号/成就表；源码自包含可独立构建，仅兼容 A21 数据库。 |
| [`S4A21ClientPatch`](86/S4A21ClientPatch) | 客户端补丁 | rewio | 风骑士 · 同上 | `az.dll` 修复 EXE IAT、明文字符串与加密改 memcpy、socket staging、回城 UDP 监听修复，加载 `GameGaurd.dll` 插件；含 Extensions 扩展示例；README 有完整调用链与构建部署说明。 |

### 90 · 90CN「轻装上阵」S5A3（V218 Final → V221 完结封版）

| 目录 | 组件 | 代码作者 | 贴吧作者 / 原帖 | 版本阶段与进度 |
|---|---|---|---|---|
| [`ServerS5A3`](90/ServerS5A3) | 服务端 | Cec1c | 袜子不干怎么办 · [p/11121850723](https://tieba.baidu.com/p/11121850723)《『90CN轻装上阵』从服务端到登陆器和GM工具——完全开源分享》；发布帖 [p/11259934353](https://tieba.baidu.com/p/11259934353) | 代码源自 16ww/servers5a3；Go + Docker + MariaDB，120 频道表、双组 Buff、公会、排行、组队中继、PVF 镜像，GPLv3；公开包更新至 V221 双版本累计包（Pack A 无剑影 / Pack B 含剑影）。楼主称修复工作尚未完全完成；切勿裸跑二进制，须用 Docker 配置生成器与推荐预设。 |
| [`PurpleMagic`](90/PurpleMagic) | 登录器 / 网关 / GM | Cec1c | 袜子不干怎么办 · [p/11259934353](https://tieba.baidu.com/p/11259934353)《『轻装上阵』PurpleMagic V218 Final-发布》 | Flutter 登录器 + Go 服务 + React GM Console + .NET 引擎 + MariaDB；玩家登录更新、PVF 索引、自动福利、活动管理、QQ 绑定，兼容 S5A3/S5A9。作者称本发布版为项目组公开完结封版，三团本功能基本修好，重构级性能优化做到两百人在线不卡。 |
| [`DNF90GM`](90/DNF90GM) | 独立 Web GM | Cec1c | 袜子不干怎么办 · 同上 | 从 ServerS5A3 提取；账号/角色查询、PVF 物品搜索、邮件发物、福利规则、持久回执、在线状态与活动配置管理；部署需 MariaDB、匹配 PVF 与私有管理 API v1 凭据。发布帖称三团本功能基本修好。 |

### 95 · 95JP（魔界大战联机修复 / S5A9 多人）

| 目录 | 组件 | 代码作者 | 贴吧作者 / 原帖 | 版本阶段与进度 |
|---|---|---|---|---|
| [`95JP-Store`](95/95JP-Store) | 服务端（非官方联机修复分支） | skyhen | 苍茫云海间▫ · 2025-12-13 · [p/11286142819](https://tieba.baidu.com/p/11286142819)《95JP开源贴 12.12》 | C#/.NET 10 + SQLite，含 PVF 解析库、自测、架构检查、第三方客户端插件；保留 UDP 组队中继、漩涡退场/撤退、黑白世界入口修复。楼主称「魔界大战修复得差不多了」，不接众筹、纯热爱；鸣谢 95JP 开发组等，完整 Boss 流程待验证。 |
| [`ServerS5A9`](95/ServerS5A9) | 服务端（S5A9 多人） | Cec1c | 袜子不干怎么办 · [p/11276759986](https://tieba.baidu.com/p/11276759986)《说好的95版本》；关联帖 [p/11275355355](https://tieba.baidu.com/p/11275355355)、[p/11275664459](https://tieba.baidu.com/p/11275664459) | C#/.NET 10 + Docker/MariaDB 10.11+，Rust 零 GC UDP 组队边车，PVF 只读解析与 Roslyn 架构守卫；覆盖魔界大战、普雷、超时空漩涡、泰波尔斯。作者称 SQLite 转 MariaDB 是为支撑多人高并发，SQLite 仅历史留档、后续不再维护。 |

### 100 · 100CN 精灵之诗（100 早期）

| 目录 | 组件 | 代码作者 | 贴吧作者 / 原帖 | 版本阶段与进度 |
|---|---|---|---|---|
| [`poemtry-of-elves`](100/poemtry-of-elves) | 服务端 | ilzr1314 | 雠花无情 · 2025-12-12 · [p/11284699384](https://tieba.baidu.com/p/11284699384)《Poetry of elves 服务端源码 + 客户端》 | dof 单机游戏吧原帖，帖内 base64 解出的仓库地址与本仓库一一对应，已确认。V34.1.6.0 客户端；C#/.NET 10 + 文件存储，含 GM Web、服务端管理器、测试探针。进度：账号注册登录、角色存档；主线任务已接入未完整测完；拍卖行机器人自动上架/补货/扫货、金币寄售；洞察之眼、魔界大战、流放者山脉可进可打，黑鸦之境与团本处理中、团本未开；作者 2026-12-15 又修复点券共享、成长胶囊、地图背包分类等。 |

### 110 · 110CN 幽暗岛 / S9A5（DOF 110 末期外传）

| 目录 | 组件 | 代码作者 | 贴吧作者 / 原帖 | 版本阶段与进度 |
|---|---|---|---|---|
| [`110cn`](110/110cn) | 服务端（110 幽暗岛） | 1906879626 | 银耳而😄 · 2025-12-05 · [p/11260941469](https://tieba.baidu.com/p/11260941469)《110台改，幽暗岛版本开源》 | 发布时仓库曾为 `dev110cn/110cn`，源码保留 100 级历史命名；C#/.NET 10 + MySQL 8.4，含云服登录器、GM 管理台、抓包工具、启动器、资源兼容工具与插件源码；覆盖 110 装备体系、巴卡尔/幽暗岛军团与攻坚、公会拍卖。实验性、小范围学习交流；跑 110CN 需启用 `Client110BridgeEnabled` 与 `Client110Profile.json`。 |
| [`S9A5Server`](110/S9A5Server) | 服务端（S9A5 = DOF 110 末期） | DogDogWoW | DNF超级狂热者 · 2025-12-15 · [p/11297075420](https://tieba.baidu.com/p/11297075420)《[开源] DOF 110 创新世纪·第十章·外传 公开》 | 对应 110→115 前最后一版（官方【神兽相伴 史诗之路】，2024.11.21 形态，喂养已删）；CN 原生汉化、原生字体、特色/暖暖齐全。Rust + SQLite，频道目录、普通/幽暗岛频道、本机网页管理，开放 AI 修复流程。测试版，仅 DC 频道活动，DB v1，当前仅单本地账号、多人玩法待完善。 |
| [`S9A5ClientPatch`](110/S9A5ClientPatch) | 客户端补丁（S9A5） | DogDogWoW | DNF超级狂热者 · 同上 | Windows x64 宿主 `GameNative.dll`（日志、网络限制、异常转储、插件加载；首次异常转储、网络限制、插件加载默认生效）、`MultiInstance.dll`（隔离命名互斥体实现多开）、SPV1 x64 插件接口；开关见 `client.ini` / `GameNative.ini`；与服务器同属测试版、DC 频道活动。 |

## 自动化与克隆方式

[`.github/workflows/mirror.yml`](.github/workflows/mirror.yml) 每天北京时间 06:00（cron `0 22 * * *`）自动运行，也可在 Actions 页面手动触发。

- **单一 `main` 主线**：每个上游仓库都会被完整克隆，先用 `git filter-repo --strip-blobs-bigger-than 20M` 剔除历史中超过 20 MB 的大文件，再用 `--to-subdirectory-filter <等级>/<目录>` 把该上游的全部历史重写进对应子目录，最后把重写后的默认分支历史合并进 `main`。因此所有文件都在等级子目录下：`git log -- 86/ServerS4A21` 可查看该上游的完整历史，`git log --follow -- 86/ServerS4A21/README.md` 可追踪单个文件；上游的变更只发生在各自上游仓库，本仓库不会向上游推送。
- **为什么不再需要专用令牌**：上游的 `.github/workflows/` 经子目录重写后位于 `86/ServerS4A21/.github/workflows/` 这类普通路径，永远到不了仓库根目录的 `.github/workflows/`。GitHub 对默认 `GITHUB_TOKEN` 的限制只针对根目录工作流文件，因此同步 workflow 只用默认令牌即可推送，不需要 PAT、`MIRROR_PUSH_TOKEN` 或任何其他 Secret。
- **版本追溯（`docs/history-map/`）**：历史重写会改变提交 SHA。每次运行都会把 `git filter-repo` 生成的新旧 SHA 对照表写入 [`docs/history-map/<等级>__<目录>.tsv`](docs/history-map/README.md)（`old` 为上游原始 SHA，`new` 为合并进本仓库后的 SHA；`new` 为全零表示该提交剔除大文件后变空被丢弃），并随 `main` 提交。可据此在上游仓库与本仓库之间互相定位任意提交。
- **`95JP-Store` 历史瘦身**：该上游历史中包含「再战魔界」客户端资产的 90 MB 分卷（7z / pvf / exe），全量历史会让仓库膨胀 600 MB 以上。剔除单个超过 20 MB 的 blob 后保留全部提交的作者、时间、说明与其他文件历史；`main` 的 `95/95JP-Store/` 当前内容仍保存上游最新完整快照（HEAD 仅约 47 MB，最大文件 1.65 MB）。该 20 MB 阈值对所有上游统一生效，其余上游历史上没有超过 20 MB 的文件，不受影响。
- **幂等与容错**：上游无新提交时，重写得到的提交 SHA 与上次完全一致，合并为 no-op，不会产生空提交；上游有新提交时只合并新增历史。某个上游克隆或合并失败时输出 warning 并保留 `main` 中现有内容，不会中断其他仓库同步。
- **历史沿革**：早期版本曾把完整历史另存为 `mirror/<等级>/<目录>/<上游分支>` 分支与 `mirror/...` 标签，并依赖带 Workflows 权限的 `MIRROR_PUSH_TOKEN`；该方案已废弃，相关分支、标签、Secret 与根目录 `.mirror-meta.json` 均已清理。

## 来源、许可与免责声明

- 各仓库代码著作权归各自上游作者与贡献者所有，本聚合只做镜像与索引，不改变上游许可。
- `rednf` 为 CC BY-NC-SA 4.0 禁止商用；90CN 轻装上阵项目组声明 GPLv3、完全公益、反对商用；其余以各自上游 README 为准。
- 仅用于开源代码保存、研究、学习，不提供官方游戏服务，不隶属于任何游戏开发商或发行商。
- "可运行"仅表示本地能起服，不代表所有功能经过真实客户端/网络/生产数据验证；使用前请自行确认所在地法律法规与数据安全要求。
