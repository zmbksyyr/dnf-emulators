# DNF 模拟端开源项目聚合镜像

[![Daily mirror](../../actions/workflows/mirror.yml/badge.svg)](../../actions/workflows/mirror.yml)

把分散在 GitHub / GitLab / GitGud 的 DNF 各版本模拟端开源项目，按**游戏等级/版本**聚合成一个镜像仓库，每天定时同步上游源码。本仓库只做源码镜像与索引，不替代上游，也不修改上游代码；功能实现与问题反馈请以各上游为准。

## 项目类型说明

本聚合以 DNF 各版本**模拟端**（服务端 / 登录器 / 客户端补丁等）为主。下列项目属于**重要开源但并非传统模拟端**——它们是对原版服务端/客户端的源码重建、完全重写或源码级重制，在下方索引中以 `〔非模拟端〕` 标注：

- `60/dnf-60-server`：Java 重写 60 服务端（非基于既有模拟端改造）
- `60/dnf-classic`：Rust 源码级重制客户端 + 服务端
- `85/rednf`：台服 1031 原版服务端源码重建（替换原版 ELF）
- `86/DNF-Server-86-Version`：完全重写的 A21 服务端
- `100/dof100service`：DNF100 本地学习/测试服务端重写

其余仓库仍按模拟端（服务端 / 登录器 / GM / 客户端补丁）归类。

## 目录结构

```text
60/          60 级（2008 经典 60：Java 重写服务端 / Rust 客户端+服务端重制 / A4 服务端）
  dnf-60-server/  dnf-classic/  dnf60-a4/
70/          70S3A3（第三季第三章「异世界风云再起」）
  Server-70s3a3/  Launcher-70s3a3/
85/        台服 1031（原版服务端源码重建）
  rednf/
86/          86JP，含 S4A12（早期）与 S4A21（较完善）两代
  86JP/  86JPGMTool/  S4A12ClientPatch/  ServerS4A21/  S4A21GmTool/  S4A21ClientPatch/  DNF-Server-86-Version/
90/          90 级（90CN「轻装上阵」S5A3 / 90USDFO 自建服务端 + 登录器 + GM）
  ServerS5A3/  PurpleMagic/  DNF90GM/  90UD/
95/          95 级（95JP 魔界大战 / S5A9 多人）
  95JP-Store/  ServerS5A9/
100/         100 级（100CN：精灵之诗 100 早期 / DNF100 本地服务端 / 典藏单机版）
  poemtry-of-elves/  dof100service/  100cn-diancang/
110/         110 级（幽暗岛 / S9A5 = DOF 110 末期外传）
  110cn/  S9A5Server/  S9A5ClientPatch/
```

命名规则：**一级目录按等级/版本划分；二级目录沿用上游仓库原名，只有同名冲突时才追加后缀**。每个上游的完整提交历史都会被重写并合并进 `main` 的对应子目录，仓库只有 `main` 一条主线；重写前后的新旧 commit SHA 对照表见 [`docs/history-map/`](docs/history-map/README.md)。

## 官方版本更新图

下图整理 DNF 官方历年版本更新与等级节点，便于对照各模拟端所处的版本阶段（点击图片查看原图）。

[![DNF 官方版本更新图](官方版本更新图.png)](官方版本更新图.png)

## 按等级索引（等级 → 仓库）

### 60 · 60 版本（2008 经典 60）

| 目录 | 组件 | 代码作者 | 贴吧作者 / 原帖 | 版本阶段与进度 |
|---|---|---|---|---|
| [`dnf-60-server`](60/dnf-60-server) 〔非模拟端〕 | 服务端 / 登录器 / 补丁 / Web 控制台 | onlyGuo | 张萌萌的 · 2026-12-20 13:41 · [p/11314177799](https://tieba.baidu.com/p/11314177799)《我把 2008 年的那个 DNF，又重写了》 | Java 27 + Spring Boot 4.2 + Netty + Vue 3.6 + MySQL 8.4，Docker Compose 一键部署；210 个协议脚本用 JavaScript 跑在 GraalJS 上，Web 控制台内 Monaco 编辑保存即生效热更新，频道增删/改端口/转 PVP 即时生效；网页直接编辑 PVF 并让自带登录器自动同步更新，支持 MCP（AI 运维）、DDNS/固定 IP；自带客户端补丁与登录器让老客户端在新 Windows 运行。在「进化之光」客户端上测试通过，理论上支持大部分 60 版本；仓库不含游戏资源，需自备客户端，仅供学习交流、禁止商用。楼主在帖中说明只重制了服务端（客户端重写尝试后因逻辑复杂、手感差异放弃），60 各小版本协议仍有差异、正逐一适配，后续计划支持 macOS 与 Web 控制台编辑 IMG。历史中的 `client-patch/DNF_test.exe`（约 24.6 MiB）超 20 MB 阈值，同步时从历史和快照中剔除。 |
| [`dnf-classic`](60/dnf-classic) 〔非模拟端〕 | 客户端 + 服务端 | 1moreScene | 薄许烟一缕_ · 2026-12-20 23:01 · [p/11315560536](https://tieba.baidu.com/p/11315560536)《rust开源重制客户端&服务端发布》 | 以本地 Citris 60 客户端为参考（楼主称基于 Citris60 开源模拟端、耗时一周重制），用 Rust 源码级重制 DNF60 客户端+服务端，目标跨平台；已接入资源版本清单、PVF 原格式读写、ANI 与 UI 记录解析、NPK/IMG 读取、UI 窗口与离屏渲染、wav/MP3 音效与背景音乐；玩法覆盖频道选区、角色创建、装备强化/附魔/增幅/异界气息、徽章、金库、商城、邮件、材料、副职业、副本、怪物 AI/APC、组队联机、聊天、GM 指令、PVP 全链路、提前回城虚弱、异常状态结算、任务（转职/觉醒）、新手引导与 wgpu 跨平台绘制；客户端内存约 200 MB、服务端约 400 MB；原帖称发布包约 0.9 GB，但帖内与 GitHub 仓库（0 Release / 0 Tag）均未给出下载链接，需按仓库 README 自行构建并用 `tools/package_windows.py` 打包。AGPL-3.0-only；完整游戏运行与脚本语义仍在开发。 |
| [`dnf60-a4`](60/dnf60-a4) | 服务端 / 客户端补丁 / 登录器 / GM | 唐泽雪穗狐 | 无贴吧原帖；作者 2026-11-18 源码包（附腾讯文档导航 DQnNIZU5QZkRSYXVG、QQ 群 952793303 / 904449703） | 按客户端二进制逆向实现的 DNF `CHINA_SEASON2_ACT5` 60 级服务端（非基于既有模拟端源码）：Java 25 + Maven + Netty 4.2 + SQLite（HikariCP），单进程单库、本地回环连接，7 字节下行包头且 packetId 为 u16；含入口与游戏服务，覆盖账号角色、背包装备、技能任务、强化/增幅/附魔/分解/合成、装扮合成、商城点券、摆摊/邮件、公会/好友/师徒、PVP、死亡之塔、远古地下城、副本掉落与通关奖励、疲劳、反外挂、A4 加解密与脚本审计等模块；`GM命令.txt` 提供 `#levelto`、`#add item`、`#upgrade` 等聊天栏 GM 指令；`tools/A5` 为 C++ 客户端补丁与插件接口（a5patch/a5tersafe/a5font/ext_host、DumpReport 代理及开发/插件规范文档），`登录器/` 含花枝 6 系协议 C++ 登录网关（注册/登录/改密/CDK/公告/版本）、WPF .NET Framework 4.7.2 x86 `A4Launcher` 与注入式 `a4popuppatch.dll`（接管 ACT4 QoL 公告窗文字/自动关闭/禁止弹出）；AGPL-3.0，`NOTICE.md` 声明作者不接受商业使用、不接 issue/PR、不维护（原仓库已 archived），第三方二进制已从公开包移除，需自备客户端与 `Script.pvf`；源码包 728 个文件（约 5 MB），无超 20 MB 文件。 |

### 70 · 70S3A3（第三季第三章「异世界风云再起」）

| 目录 | 组件 | 代码作者 | 贴吧作者 / 原帖 | 版本阶段与进度 |
|---|---|---|---|---|
| [`Server-70s3a3`](70/Server-70s3a3) | 服务端 | Meowmeow-creator | NA、、 · [p/11286611562](https://tieba.baidu.com/p/11286611562)《70S3A3 CN模拟端 2.0》 | 以 FG175 的 145 份源码为基线，现有 150 份开发候选 / 155 份联合修复候选，稳定区与研究区分离；楼主在 2.0 帖 Q&A 称「基本完结」，后续只修影响游戏的新 BUG，GM 工具 BUG 已修，PVF 可自定义；CI 只验证结构与编译，真人游戏验收需独立环境。 |
| [`Launcher-70s3a3`](70/Launcher-70s3a3) | 启动器 | Meowmeow-creator | NA、、 · 2025-11-12 · [p/11188162551](https://tieba.baidu.com/p/11188162551)《70S3A3 CN模拟端源码 v0.8》 | Tauri 2 + Rust + TypeScript；一键起服、查存档账号角色、本机 GM。作者称距首版二十天修复了数百个群友汇报的 BUG，开源相对完善的单机版本，并承诺持续更新、完善组队与 PVP；起服/角色/GM 已实测，清图/自动拾取已接入但未在真实客户端验证。 |

### 85 · 台服 1031（原版服务端源码重建）

| 目录 | 组件 | 代码作者 | 贴吧作者 / 原帖 | 版本阶段与进度 |
|---|---|---|---|---|
| [`rednf`](85/rednf) 〔非模拟端〕 | 服务端（源码重建） | LoyieKing | 紫烟阿夜 · 2025-10-14 · [p/11104835079](https://tieba.baidu.com/p/11104835079)《rednf - 台服服务端源码重建版，源码公开！》 | 14 个 `df_*_r` 服务由 C++ / CMake 重建，可直接替换原版 ELF；提供 Docker、MySQL 初始化、启停脚本、拍卖行机器人；运行时源自 llnut 的清风 1031。作者称 24 年挖坑、今年 6 月重启并完成，用 llnut 客户端 + PVF 玩到 35 级，仍有新 BUG 发现。`secsvr` 三件套暂无一键构建、仍用原版；CC BY-NC-SA 4.0，禁止商用。 |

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
| [`DNF-Server-86-Version`](86/DNF-Server-86-Version) 〔非模拟端〕 | 服务端 + GM 后台 | Gloria-GK-406 | 落叶丶无痕😇 · 2026-12-20 18:06 · [p/11314895277](https://tieba.baidu.com/p/11314895277)《【JP 86 A21】0.4.2 服务端堂堂发布》 | 日服 Act.86 的 .NET 10 服务端（致谢 rewio 的 ServerS4A21 开源基础）；单进程含游戏服务、登录网关与网页 GM 后台，默认 SQLite 开箱即用，提供 Windows/Linux 自包含发布包（当前 Release v0.4.2，2026-12-21 发布）；已实现角色成长、技能/转职/觉醒、地下城/深渊/塔/异界、掉落/翻牌/袖珍罐、装备强化/增幅、分解/合成、副职业、商店/拍卖/金币寄售、契约/黑钻、组队匹配、公会/结婚、任务/邮件/宠物/决斗场及数十个限时活动；数据帧解析/领域实现/持久化分层，PVF 按需读取（内存映射+有界解压缓存），多线程所有权模型；AGPL-3.0-only；目标补齐 A21 全部协议，仍在持续更新。楼主在原帖中称服务端为完全重写（并非 rewio 版）、功能覆盖与内存占用优于 rewio 版，兼容 rewio 登录器，GM 工具 1/2 已内置无需单独安装，并公布交流 QQ 群 1127289592。 |

### 90 · 90 级（90CN「轻装上阵」S5A3：V218 Final → V221 完结封版 / 90USDFO 自建 90 服务）

| 目录 | 组件 | 代码作者 | 贴吧作者 / 原帖 | 版本阶段与进度 |
|---|---|---|---|---|
| [`ServerS5A3`](90/ServerS5A3) | 服务端 | Cec1c | 袜子不干怎么办 · [p/11121850723](https://tieba.baidu.com/p/11121850723)《『90CN轻装上阵』从服务端到登陆器和GM工具——完全开源分享》；发布帖 [p/11259934353](https://tieba.baidu.com/p/11259934353) | 代码源自 16ww/servers5a3；Go + Docker + MariaDB，120 频道表、双组 Buff、公会、排行、组队中继、PVF 镜像，GPLv3；公开包更新至 V221 双版本累计包（Pack A 无剑影 / Pack B 含剑影）。楼主称修复工作尚未完全完成；切勿裸跑二进制，须用 Docker 配置生成器与推荐预设。 |
| [`PurpleMagic`](90/PurpleMagic) | 登录器 / 网关 / GM | Cec1c | 袜子不干怎么办 · [p/11259934353](https://tieba.baidu.com/p/11259934353)《『轻装上阵』PurpleMagic V218 Final-发布》 | Flutter 登录器 + Go 服务 + React GM Console + .NET 引擎 + MariaDB；玩家登录更新、PVF 索引、自动福利、活动管理、QQ 绑定，兼容 S5A3/S5A9。作者称本发布版为项目组公开完结封版，三团本功能基本修好，重构级性能优化做到两百人在线不卡。 |
| [`DNF90GM`](90/DNF90GM) | 独立 Web GM | Cec1c | 袜子不干怎么办 · 同上 | 从 ServerS5A3 提取；账号/角色查询、PVF 物品搜索、邮件发物、福利规则、持久回执、在线状态与活动配置管理；部署需 MariaDB、匹配 PVF 与私有管理 API v1 凭据。发布帖称三团本功能基本修好。 |
| [`90UD`](90/90UD) | 服务端 / 登录器 / GM 后台 / 组队中继 | 90USDFO（jzy76471795-eng） | Meroy鑫 · 2026-12-22 20:11 · [p/11322391183](https://tieba.baidu.com/p/11322391183)《90US 自上次 GitHub 同步以来的更新记录》 | 一套可自建的 90 级游戏服务：Python 3.12.10 服务端（账号会话、频道与角色、城镇与副本、PVF 加载、SQLite 游戏库，源码含 MySQL 适配）+ Go 1.26 GM 后台（账号/角色/邮件/CDK/公告/操作审计、客户端签名发布记录与验签导入、WinRM 运维）+ Go 1.26 组队中继（协调、授权与路径验证，支持玩家间 UDP/WSS 直连）+ WPF/.NET 玩家登录器（注册登录、CDK、签名资源清单逐文件更新与中断回滚）；Windows 自建包，2026-12-22 同步现役 1.5.40 RC9（六频道配套、换线确认热修、称号宝珠、兽人英雄礼盒等）；不含游戏资源与签名构建输入，需自备匹配客户端、`Script.pvf`、运行资源、数据库及实例自己的 HTTPS 证书/管理令牌，仅作自建学习用途；帖内楼中楼提供配套客户端百度网盘；未附 LICENSE 文件；历史中 `gm_manager/cmd/player-launcher/assets/original/RotatingBackground3.png`（约 24.8 MB）超 20 MB 被剔除。 |

### 95 · 95JP（魔界大战联机修复 / S5A9 多人）

| 目录 | 组件 | 代码作者 | 贴吧作者 / 原帖 | 版本阶段与进度 |
|---|---|---|---|---|
| [`95JP-Store`](95/95JP-Store) | 服务端（非官方联机修复分支） | skyhen | 苍茫云海间▫ · 2025-12-13 · [p/11286142819](https://tieba.baidu.com/p/11286142819)《95JP开源贴 12.12》 | C#/.NET 10 + SQLite，含 PVF 解析库、自测、架构检查、第三方客户端插件；保留 UDP 组队中继、漩涡退场/撤退、黑白世界入口修复。楼主称「魔界大战修复得差不多了」，不接众筹、纯热爱；鸣谢 95JP 开发组等，完整 Boss 流程待验证。 |
| [`ServerS5A9`](95/ServerS5A9) | 服务端（S5A9 多人） | Cec1c | 袜子不干怎么办 · [p/11276759986](https://tieba.baidu.com/p/11276759986)《说好的95版本》；关联帖 [p/11275355355](https://tieba.baidu.com/p/11275355355)、[p/11275664459](https://tieba.baidu.com/p/11275664459) | C#/.NET 10 + Docker/MariaDB 10.11+，Rust 零 GC UDP 组队边车，PVF 只读解析与 Roslyn 架构守卫；覆盖魔界大战、普雷、超时空漩涡、泰波尔斯。作者称 SQLite 转 MariaDB 是为支撑多人高并发，SQLite 仅历史留档、后续不再维护。 |

### 100 · 100CN（精灵之诗 100 早期 / DNF100 S9A1 本地服务端）

| 目录 | 组件 | 代码作者 | 贴吧作者 / 原帖 | 版本阶段与进度 |
|---|---|---|---|---|
| [`poemtry-of-elves`](100/poemtry-of-elves) | 服务端 | ilzr1314 | 雠花无情 · 2025-12-12 · [p/11284699384](https://tieba.baidu.com/p/11284699384)《Poetry of elves 服务端源码 + 客户端》 | dof 单机游戏吧原帖，帖内 base64 解出的仓库地址与本仓库一一对应，已确认。V34.1.6.0 客户端；C#/.NET 10 + 文件存储，含 GM Web、服务端管理器、测试探针。进度：账号注册登录、角色存档；主线任务已接入未完整测完；拍卖行机器人自动上架/补货/扫货、金币寄售；洞察之眼、魔界大战、流放者山脉可进可打，黑鸦之境与团本处理中、团本未开；作者 2026-12-15 又修复点券共享、成长胶囊、地图背包分类等。 |
| [`dof100service`](100/dof100service) 〔非模拟端〕 | 服务端 + GM 控制台（DNF100） | nnlt（城北徐公没我帅） | 唐泽雪穗狐 · 2026-12-14 21:48 · [p/11292994537](https://tieba.baidu.com/p/11292994537)《Y佬100cn版本开源客户端可以复用告别mod时代》 | DNF100 本地学习/测试服务端（S9A1 / Server100），面向 WeGame DNF100 37.9.13 客户端；.NET 10 + SQLite，`BUILD.bat` 一键生成 `dist/`（原生 WinForms「DNF控制台.exe」+ `Server/`，目标机无需装 .NET），控制台集成启停、本机单机 / 局域网·外网开服 / 连服、内置精简启动器（TCLS 5 个调用点、回环频道、native-notify 11 块 39 处改写）与网页 GM，不再加载或分发 `DNF100CN.Launcher.Kernel.dll`（HEAD 已移除，历史中最大 blob 10.28 MB 未超 20 MB 阈值）；已实现账号/角色创建选择、城镇频道传送、技能任务、装备背包仓库商店邮件、主线与多副本、原生 codec、外网组队 UDP 中继（多人共享副本尚未接入）、GM 聊天命令（`//item` `//quest` `//questclear2` `//apc` `//kill`）与 QuickTest100 测试插件源码（后两者需原登录器/客户端工具链，内置精简启动器不加载）；`Script.pvf` 与客户端不随仓库（首次启动可从客户端目录复制，禁止再提交进 Git）；顶层许可证待定（`LICENSE_STATUS.md`，非开源许可，第三方组件保留各自 LICENSE），仅声明个人本机单机学习测试、不提供公网联机或对外运营。仓库自 2026-10-11 起提交、持续更新；帖内另附配套客户端「100客户端-Y」网盘 https://pan.baidu.com/s/1mEIW1furSG8LO2GppW49AQ?pwd=BLG0 （提取码 BLG0）与导航资源站 https://docs.qq.com/doc/DQnNIZU5QZkRSYXVG 。 |
| [`100cn-diancang`](100/100cn-diancang) | 服务端 / 启动器 / MOD 与 GM 管理 / 客户端组件 | 100CN典藏单机版作者（源码包未署名） | 无贴吧原帖；随 2026-12-22《100CN 典藏单机版 V1.0 正式版》源码包发布 | 100CN 典藏单机版 V1.0（国服 100 级、本地独立单机）修复源码，对应 1.0 增量修复 `20261222-065933`：C#/.NET 10 服务端 `02-开发源码/精灵的诗歌/src/FreshRoot`（在精灵之诗 FreshRoot 上修复转职/职业体验/技能学习/无色消耗/称号进度/初装发放等），WinForms + WebView2 启动器 `100CN启动器`（启动器/GM/MOD 管理界面，内置 12,795 份本版修复文件，改后构建自动重打包），`MOD管理核心`（PVF 合并与物品检索）、`独立运行/启动单机.cs`（调用 Windows 自带 .NET Framework 4.x csc 入口）及可选 C++ 客户端组件 `us100_client.dll` / `us100_shortcuts.dll`（需 VS2022 Build Tools + Windows SDK）；`一键编译.cmd` / `build.ps1` 以 .NET 10 SDK + PowerShell 7 离线编译，`构建支持/离线包` 附 Npgsql 9.0.3、Microsoft.Extensions.* 8.0.2、WebView2 1.0.3179.45，`构建支持/内嵌资源` 附 CN100.ModRuntime/Repairs/Items；更新公告 37 节覆盖独立单机、启动器与真宽屏、角色职业/觉醒、主线任务、副本/周常/团本/未央幻境/永恒大陆、装备打造、活动、典藏装扮与 MOD、GM/网吧特权等；不含客户端、第三方引擎源码、存档与私钥，未附 LICENSE 文件（第三方组件保留各自许可）；源码包 13,724 个文件（约 97 MB），最大 11.47 MB，无超 20 MB 文件。 |

### 110 · 110CN 幽暗岛 / S9A5（DOF 110 末期外传）

| 目录 | 组件 | 代码作者 | 贴吧作者 / 原帖 | 版本阶段与进度 |
|---|---|---|---|---|
| [`110cn`](110/110cn) | 服务端（110 幽暗岛） | 1906879626 | 银耳而😄 · 2025-12-05 · [p/11260941469](https://tieba.baidu.com/p/11260941469)《110台改，幽暗岛版本开源》 | 发布时仓库曾为 `dev110cn/110cn`，源码保留 100 级历史命名；C#/.NET 10 + MySQL 8.4，含云服登录器、GM 管理台、抓包工具、启动器、资源兼容工具与插件源码；覆盖 110 装备体系、巴卡尔/幽暗岛军团与攻坚、公会拍卖。实验性、小范围学习交流；跑 110CN 需启用 `Client110BridgeEnabled` 与 `Client110Profile.json`。 |
| [`S9A5Server`](110/S9A5Server) | 服务端（S9A5 = DOF 110 末期） | DogDogWoW | DNF超级狂热者 · 2025-12-15 · [p/11297075420](https://tieba.baidu.com/p/11297075420)《[开源] DOF 110 创新世纪·第十章·外传 公开》 | 对应 110→115 前最后一版（官方【神兽相伴 史诗之路】，2024.11.21 形态，喂养已删）；CN 原生汉化、原生字体、特色/暖暖齐全。Rust + SQLite，频道目录、普通/幽暗岛频道、本机网页管理，开放 AI 修复流程。测试版，仅 DC 频道活动，DB v1，当前仅单本地账号、多人玩法待完善。 |
| [`S9A5ClientPatch`](110/S9A5ClientPatch) | 客户端补丁（S9A5） | DogDogWoW | DNF超级狂热者 · 同上 | Windows x64 宿主 `GameNative.dll`（日志、网络限制、异常转储、插件加载；首次异常转储、网络限制、插件加载默认生效）、`MultiInstance.dll`（隔离命名互斥体实现多开）、SPV1 x64 插件接口；开关见 `client.ini` / `GameNative.ini`；与服务器同属测试版、DC 频道活动。 |

## 上游最后提交日期（自动生成）

<!-- LAST-UPDATE:START -->
| 仓库 | 上游最后提交日期 |
|---|---|
| `60/dnf-60-server` | 2026-12-23 |
| `60/dnf-classic` | 2026-12-22 |
| `60/dnf60-a4` | 2026-11-18 |
| `70/Launcher-70s3a3` | 2026-10-30 |
| `70/Server-70s3a3` | 2026-10-30 |
| `85/rednf` | 2026-10-20 |
| `86/86JP` | 2026-08-19 |
| `86/86JPGMTool` | 2026-08-07 |
| `86/DNF-Server-86-Version` | 2026-12-22 |
| `86/S4A12ClientPatch` | 2026-08-07 |
| `86/S4A21ClientPatch` | 2026-09-21 |
| `86/S4A21GmTool` | 2026-08-30 |
| `86/ServerS4A21` | 2026-11-24 |
| `90/90UD` | 2026-12-22 |
| `90/DNF90GM` | 2026-10-16 |
| `90/PurpleMagic` | 2026-12-22 |
| `90/ServerS5A3` | 2026-12-17 |
| `95/95JP-Store` | 2026-12-15 |
| `95/ServerS5A9` | 2026-12-19 |
| `100/100cn-diancang` | 2026-12-22 |
| `100/dof100service` | 2026-12-22 |
| `100/poemtry-of-elves` | 2026-12-22 |
| `110/110cn` | 2026-12-22 |
| `110/S9A5ClientPatch` | 2026-12-15 |
| `110/S9A5Server` | 2026-12-17 |
<!-- LAST-UPDATE:END -->

由 Daily mirror 每次同步时读取各上游默认分支最后一次提交日期并自动更新，无需手工维护。

## 自动化与克隆方式

[`.github/workflows/mirror.yml`](.github/workflows/mirror.yml) 每天北京时间 06:00（cron `0 22 * * *`）自动运行，也可在 Actions 页面手动触发。

- **单一 `main` 主线**：每个上游仓库都会被完整克隆，先用 `git filter-repo --strip-blobs-bigger-than 20M` 剔除历史中超过 20 MB 的大文件，再用 `--to-subdirectory-filter <等级>/<目录>` 把该上游的全部历史重写进对应子目录，最后把重写后的默认分支历史合并进 `main`。因此所有文件都在等级子目录下：`git log -- 86/ServerS4A21` 可查看该上游的完整历史，`git log --follow -- 86/ServerS4A21/README.md` 可追踪单个文件；上游的变更只发生在各自上游仓库，本仓库不会向上游推送。
- **版本追溯（`docs/history-map/`）**：历史重写会改变提交 SHA。每次运行都会把 `git filter-repo` 生成的新旧 SHA 对照表写入 [`docs/history-map/<等级>__<目录>.tsv`](docs/history-map/README.md)（`old` 为上游原始 SHA，`new` 为合并进本仓库后的 SHA；`new` 为全零表示该提交剔除大文件后变空被丢弃），并随 `main` 提交。可据此在上游仓库与本仓库之间互相定位任意提交。
- **大文件瘦身**：`95JP-Store` 历史中包含「再战魔界」客户端资产的 90 MB 分卷（7z / pvf / exe），全量历史会让仓库膨胀 600 MB 以上；剔除单个超过 20 MB 的 blob 后保留全部提交的作者、时间、说明与其他文件历史，`main` 的 `95/95JP-Store/` 当前内容仍保存上游最新完整快照（HEAD 仅约 47 MB，最大文件 1.65 MB）。`dnf-60-server` 的 `client-patch/DNF_test.exe`（约 24.6 MiB）也超过阈值，重写后从历史与快照中一并剔除，其余文件完整。`90UD` 历史中的 `gm_manager/cmd/player-launcher/assets/original/RotatingBackground3.png`（约 24.8 MB）同样超过阈值，重写后从历史与快照中一并剔除（同一目录下其余登录器背景图均小于 7 MB，保留）。`dnf60-a4` 与 `100cn-diancang` 为新收录的独立源码包（分别来自作者 2026-11-18 与 2026-12-22 的网盘发布），初次导入即完整保留全部文件，最大单文件 0.63 MB / 11.47 MB，均未触及 20 MB 阈值。该 20 MB 阈值对所有上游统一生效，除此之外其余上游历史上没有超过 20 MB 的文件。
- **幂等与容错**：上游无新提交时，重写得到的提交 SHA 与上次完全一致，合并为 no-op，不会产生空提交；上游有新提交时只合并新增历史。某个上游克隆或合并失败时输出 warning 并保留 `main` 中现有内容，不会中断其他仓库同步。

## 来源、许可与免责声明

- 各仓库代码著作权归各自上游作者与贡献者所有，本聚合只做镜像与索引，不改变上游许可。
- `rednf` 为 CC BY-NC-SA 4.0 禁止商用；90CN 轻装上阵项目组声明 GPLv3、完全公益、反对商用；`dnf-classic` 与 `DNF-Server-86-Version` 为 AGPL-3.0-only；`dof100service` 顶层许可证待定（`LICENSE_STATUS.md` 明示非开源许可，第三方组件保留各自 LICENSE），仅声明个人本机单机学习测试、不提供公网联机或对外运营；`dnf-60-server` 声明仅供学习和技术交流、禁止商用；`90UD` 未附 LICENSE 文件（仓库内仅有第三方组件自带许可声明），许可状态需向上游确认；`dnf60-a4` 为 AGPL-3.0，另附 `NOTICE.md` 声明作者不接受商业使用、不接 issue/PR 且不维护；`100cn-diancang` 未附 LICENSE 文件（仅第三方组件保留各自许可），许可状态需确认；其余以各自上游 README 为准。
- 仅用于开源代码保存、研究、学习，不提供官方游戏服务，不隶属于任何游戏开发商或发行商。
- "可运行"仅表示本地能起服，不代表所有功能经过真实客户端/网络/生产数据验证；使用前请自行确认所在地法律法规与数据安全要求。
