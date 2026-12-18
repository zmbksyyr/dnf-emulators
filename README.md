# DNF 模拟端开源项目 · 按等级聚合镜像

[![Daily mirror](../../actions/workflows/mirror.yml/badge.svg)](../../actions/workflows/mirror.yml)

把分散在 GitHub / GitLab / GitGud 的 DNF 各版本模拟端开源项目，按**游戏等级/版本**聚合成一个镜像仓库，每天定时同步上游源码。本仓库只做源码镜像与索引，不替代上游，也不修改上游代码；功能实现与问题反馈请以各上游为准。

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

命名规则：**一级目录按等级/版本划分；二级目录沿用上游仓库原名，只有同名冲突时才追加后缀**。仓库根目录只保留一份 `.mirror-meta.json`，统一记录全部上游地址与对应 commit。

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
| [`Server-70s3a3`](70/Server-70s3a3) | 服务端 | Meowmeow-creator | NA、、 · [p/11286611562](https://tieba.baidu.com/p/11286611562)《70S3A3 CN模拟端 2.0》 | 以 FG175 的 145 份源码为基线，现有 150 份开发候选 / 155 份联合修复候选，稳定区与研究区分离；楼主称"基本完结"，后续只修影响游戏的新 BUG，GM 工具 BUG 已修，PVF 可自定义；CI 只验证结构与编译。 |
| [`Launcher-70s3a3`](70/Launcher-70s3a3) | 启动器 | Meowmeow-creator | NA、、 · [p/11188162551](https://tieba.baidu.com/p/11188162551)《70S3A3 CN模拟端源码 v0.8》 | Tauri 2 + Rust + TypeScript；一键起服、查存档账号角色、本机 GM。v0.8 距首版二十天修了数百个 BUG，承诺后续持续更新、补组队与 PVP；清图/自动拾取已接入但未在真实客户端验证。 |

### 85 · 台服 1031（原版服务端源码重建）

| 目录 | 组件 | 代码作者 | 贴吧作者 / 原帖 | 版本阶段与进度 |
|---|---|---|---|---|
| [`rednf`](85/rednf) | 服务端（源码重建） | LoyieKing | 紫烟阿夜 · [p/11104835079](https://tieba.baidu.com/p/11104835079)《rednf - 台服服务端源码重建版，源码公开！》 | 14 个 `df_*_r` 服务由 C++ / CMake 重建，可直接替换原版 ELF；提供 Docker、MySQL 初始化、启停脚本、拍卖行机器人。作者称 24 年挖坑、今年 6 月重启并完成，用 llnut 客户端 + PVF 玩到 35 级。`secsvr` 三件套暂无一键构建；CC BY-NC-SA 4.0，禁止商用。 |

### 86 · 86JP（S4A12 早期 / S4A21 较完善）

**S4A12（第 4 季第 12 章，早期，最早停更）**

| 目录 | 组件 | 代码作者 | 贴吧作者 / 原帖 | 版本阶段与进度 |
|---|---|---|---|---|
| [`86JP`](86/86JP) | 服务端 | rewio | 风骑士（贴吧署名）· 原帖未定位；相关帖 [p/10810758139](https://tieba.baidu.com/p/10810758139) | 含 Patch/Server/Tool/Docs 与 PvfProxy；研究完善阶段、BUG 较多；不再附预编译产物，需自备 `Script.pvf`，基线库 `86jp-database-v1`。 |
| [`86JPGMTool`](86/86JPGMTool) | Web GM | rewio | 风骑士 · 同上 | 独立进程操作 `inventory.db` 与 `Script.pvf`，端口 5050；账号/角色/背包/任务/装备/属性/点数编辑。 |
| [`S4A12ClientPatch`](86/S4A12ClientPatch) | 客户端补丁 | rewio | 风骑士 · 同上 | `ijl15.dll` 用原版 IJL，`Az.dll` 固定加载 `GameGaurd.dll` 插件链；控制台日志、自定义收发包、阻止客户端最小化。 |

**S4A21（第 4 季第 21 章，较完善）**

| 目录 | 组件 | 代码作者 | 贴吧作者 / 原帖 | 版本阶段与进度 |
|---|---|---|---|---|
| [`ServerS4A21`](86/ServerS4A21) | 服务端 | rewio | 风骑士 · 相关帖 [p/11256337453](https://tieba.baidu.com/p/11256337453) | 持续补业务规范、副本、背包/GM、副职业、ClockService、拍卖与持久化；BUG 较多；不带 SQLite 种子库，需自备或生成 `inventory.db`。 |
| [`S4A21GmTool`](86/S4A21GmTool) | Web GM | rewio | 风骑士 · 同上 | 由 A12 工具迁移，端口 5051，适配 A21 的 99 字节 ItemCore 与新背包/任务/称号/成就表；仅兼容 A21 数据库。 |
| [`S4A21ClientPatch`](86/S4A21ClientPatch) | 客户端补丁 | rewio | 风骑士 · 同上 | `az.dll` 修复 EXE IAT、明文字符串与加密改 memcpy、socket staging、回城 UDP 监听修复，加载 `GameGaurd.dll` 插件；含 Extensions 扩展示例。 |

### 90 · 90CN「轻装上阵」S5A3（V218 Final → V221 完结封版）

| 目录 | 组件 | 代码作者 | 贴吧作者 / 原帖 | 版本阶段与进度 |
|---|---|---|---|---|
| [`ServerS5A3`](90/ServerS5A3) | 服务端 | Cec1c | 袜子不干怎么办 · [p/11121850723](https://tieba.baidu.com/p/11121850723)《『90CN轻装上阵』从服务端到登陆器和GM工具——完全开源分享》；发布帖 [p/11259934353](https://tieba.baidu.com/p/11259934353) | Go + Docker + MariaDB，120 频道表、双组 Buff、公会、排行、组队中继、PVF 镜像，GPLv3；公开包更新至 V221 双版本累计包（Pack A 无剑影 / Pack B 含剑影）。楼主称修复工作尚未完全完成；切勿裸跑二进制。 |
| [`PurpleMagic`](90/PurpleMagic) | 登录器 / 网关 / GM | Cec1c | 袜子不干怎么办 · [p/11259934353](https://tieba.baidu.com/p/11259934353)《『轻装上阵』PurpleMagic V218 Final-发布》 | Flutter 登录器 + Go 服务 + React GM + .NET 引擎 + MariaDB；登录更新、PVF 索引、自动福利、活动管理、QQ 绑定，兼容 S5A3/S5A9。公开完结封版，作者称"两百人在线不卡"。 |
| [`DNF90GM`](90/DNF90GM) | 独立 Web GM | Cec1c | 袜子不干怎么办 · 同上 | 从 ServerS5A3 提取；账号/角色查询、PVF 物品搜索、邮件发物、福利规则、持久回执、在线状态与活动配置管理；需 MariaDB、匹配 PVF 与私有管理 API 凭据。 |

### 95 · 95JP（魔界大战联机修复 / S5A9 多人）

| 目录 | 组件 | 代码作者 | 贴吧作者 / 原帖 | 版本阶段与进度 |
|---|---|---|---|---|
| [`95JP-Store`](95/95JP-Store) | 服务端（联机修复分支） | skyhen | 苍茫云海间▫ · [p/11286142819](https://tieba.baidu.com/p/11286142819)《95JP开源贴 12.12》 | C#/.NET 10 + SQLite，含 PVF 解析库、自测、架构检查、第三方客户端插件；保留 UDP 组队中继、漩涡退场/撤退、黑白世界入口修复。楼主称"魔界大战修复得差不多了"，不接众筹、纯热爱；完整 Boss 流程待验证。 |
| [`ServerS5A9`](95/ServerS5A9) | 服务端（S5A9 多人） | Cec1c | 袜子不干怎么办 · [p/11276759986](https://tieba.baidu.com/p/11276759986)《说好的95版本》 | C#/.NET 10 + Docker/MariaDB 10.11+，Rust 零 GC UDP 组队边车，PVF 只读解析与 Roslyn 架构守卫；覆盖魔界大战、普雷、超时空漩涡、泰波尔斯。由 SQLite 转向 MariaDB 以支撑多人高并发，SQLite 仅历史留档。 |

### 100 · 100CN 精灵之诗（100 早期）

| 目录 | 组件 | 代码作者 | 贴吧作者 / 原帖 | 版本阶段与进度 |
|---|---|---|---|---|
| [`poemtry-of-elves`](100/poemtry-of-elves) | 服务端 | ilzr1314 | 雠花无情 · [p/11284699384](https://tieba.baidu.com/p/11284699384)《Poetry of elves 服务端源码 + 客户端》 | 帖内 base64 解出的仓库地址与本仓库一一对应，已确认。V34.1.6.0 客户端；C#/.NET 10 + 文件存储，含 GM Web、服务端管理器、测试探针。进度：账号注册登录、角色存档；主线任务已接入未完整测完；拍卖行机器人、金币寄售；洞察之眼、魔界大战、流放者山脉可进可打，黑鸦之境与团本处理中。 |

### 110 · 110CN 幽暗岛 / S9A5（DOF 110 末期外传）

| 目录 | 组件 | 代码作者 | 贴吧作者 / 原帖 | 版本阶段与进度 |
|---|---|---|---|---|
| [`110cn`](110/110cn) | 服务端（110 幽暗岛） | 1906879626 | 银耳而😄 · [p/11260941469](https://tieba.baidu.com/p/11260941469)《110台改，幽暗岛版本开源》 | C#/.NET 10 + MySQL 8.4，含云服登录器、GM 管理台、抓包工具、启动器、资源兼容工具与插件源码；覆盖 110 装备体系、巴卡尔/幽暗岛军团与攻坚、公会拍卖。实验性、小范围学习交流；跑 110CN 需启用 `Client110BridgeEnabled` 与 `Client110Profile.json`。 |
| [`S9A5Server`](110/S9A5Server) | 服务端（S9A5 = DOF 110 末期） | DogDogWoW | DNF超级狂热者 · [p/11297075420](https://tieba.baidu.com/p/11297075420)《[开源] DOF 110 创新世纪·第十章·外传 公开》 | 对应 110→115 前最后一版（官方【神兽相伴 史诗之路】，2024.11.21 形态，喂养已删）。Rust + SQLite，频道目录、普通/幽暗岛频道、本机网页管理。测试版，仅 DC 频道活动，DB v1，当前仅单本地账号。 |
| [`S9A5ClientPatch`](110/S9A5ClientPatch) | 客户端补丁（S9A5） | DogDogWoW | DNF超级狂热者 · 同上 | Windows x64 宿主 `GameNative.dll`（日志、网络限制、异常转储、插件加载）、`MultiInstance.dll`（隔离命名互斥体实现多开）、SPV1 x64 插件接口；开关见 `client.ini` / `GameNative.ini`。 |

## 自动化与克隆方式

[`.github/workflows/mirror.yml`](.github/workflows/mirror.yml) 每天北京时间 06:00（cron `0 22 * * *`）自动运行，也可在 Actions 页面手动触发。

- **快照（`main` 分支）**：一级目录按等级、二级目录按上游原名存放各上游默认分支的当前内容，用 `git clone --depth 1` 取快照并排除上游 `.git`；每次内容有变化生成一个 `Sync upstream source <时间>` 提交，便于对比两次同步之间的差异。上游的变更只发生在各自上游仓库，本仓库不会向上游推送。
- **完整历史（`mirror/` 分支）**：每个上游的完整 commit 历史另存为隔离命名空间，与 `main` 的快照目录树互不干扰：
  - 分支：`mirror/<等级>/<目录>/<上游分支>`，如 `mirror/70/Server-70s3a3/main`；
  - 标签：`mirror/<等级>/<目录>/<上游 tag>`；
  - 上游的所有分支与 tag 都会镜像（`ServerS5A3` 自带 149 个分支、194 个 tag，`mirror/90/ServerS5A3/*` 会占大多数，属正常现象）；每日只在上游有新提交或引用变化时更新。
  - 查看历史：`git log mirror/86/ServerS4A21/master`，或 `git clone -b mirror/95/ServerS5A9/main --single-branch <本仓库地址>`。
  - **`.github/workflows/` 说明**：GitHub 禁止默认 `GITHUB_TOKEN` 推送改动过工作流文件的提交。本仓库已配置细粒度 PAT 作为 Actions Secret `MIRROR_PUSH_TOKEN`（仅本仓库；Contents: Read and write、Workflows: Read and write；有效期至 2027-12-19），历史分支 **100% 保留上游 `.github/workflows/` 文件**（唯一例外是 `95JP-Store` 的 >20 MB 大文件瘦身）。若删除该 Secret，workflow 会回退到 `GITHUB_TOKEN` 并先用 `git filter-repo` 从历史分支剔除 `.github/workflows/` 路径（提交的作者、时间、说明与其他文件历史仍保留；`main` 快照目录内上游 workflow 文件不受影响）；若令牌过期或失效，历史镜像步骤会推送失败，更新该 Secret 即可恢复。
- **`95JP-Store` 历史瘦身**：该上游历史中包含「再战魔界」客户端资产的 90 MB 分卷（7z / pvf / exe），全量镜像会让仓库膨胀 600 MB 以上。推送历史前用 `git filter-repo --strip-blobs-bigger-than 20M` 剔除单个超过 20 MB 的 blob，保留全部 78 条提交的作者、时间、说明与其他文件的历史；`main` 的 `95/95JP-Store/` 快照仍保存上游最新完整内容（HEAD 仅约 47 MB，最大文件 1.65 MB）。
- **版本追溯**：仓库根目录只保留一份 [`.mirror-meta.json`](.mirror-meta.json)，按仓库统一记录上游地址、快照对应的 commit SHA、提交时间与镜像时间；各仓库目录内不单独存放元数据文件。
- 某个上游克隆失败时保留现有快照与对应历史分支，输出 warning，不会中断其他仓库同步。

## 来源、许可与免责声明

- 各仓库代码著作权归各自上游作者与贡献者所有，本聚合只做镜像与索引，不改变上游许可。
- `rednf` 为 CC BY-NC-SA 4.0 禁止商用；90CN 轻装上阵项目组声明 GPLv3、完全公益、反对商用；其余以各自上游 README 为准。
- 仅用于开源代码保存、研究、学习，不提供官方游戏服务，不隶属于任何游戏开发商或发行商。
- "可运行"仅表示本地能起服，不代表所有功能经过真实客户端/网络/生产数据验证；使用前请自行确认所在地法律法规与数据安全要求。
