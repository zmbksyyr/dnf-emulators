# 90CN-qq962520537

本版本是基于朱乃袜子团队二开修复的  
墨客开源，切勿倒卖。QQ 交流群 **962520537**

这里是墨客 90 社区版的**一号仓库**，基于 2026 年 12 月 28 日开源版，提供游戏服 `Mo90Server` 和玩家网关 `Mo90Gateway` 源码。Windows 登录器、内辅、MokeGM、GM 工作台网页、`GMService` 和索引工具 `gmindex` 在[二号仓库 launcher-gm-qq962520537](https://github.com/MoKE-S/launcher-gm-qq962520537)。

## 从这里开始

**[第一次搭服，按完整部署手册第 1 至 4 节操作](部署说明.md#1-准备程序和本机数据库)**　·　[已有服务只换 PVF](部署说明.md#现有部署原地更换-pvf)　·　[玩家安装与登录](https://github.com/MoKE-S/launcher-gm-qq962520537/blob/main/OPERATIONS.md#1-首次安装与目录选择)

本页按一台带公网 IPv4 的 Linux x86-64 服务器、一台 Windows x64 构建机和默认完整网关模板说明。两个仓库提供源码。请另备有权使用的完整 90 版客户端，确保玩家、游戏服和 GM 使用同一批 `DNF.exe` 与 `Script.pvf`。

## 首次部署与登录

| 顺序 | 在哪里操作 | 具体步骤 |
| --- | --- | --- |
| 1. 下载两仓 | Windows 和 Linux | 从[一号仓](https://github.com/MoKE-S/90CN-qq962520537)和[二号仓](https://github.com/MoKE-S/launcher-gm-qq962520537)分别点 **Code → Download ZIP**。Linux 上并排解压为 `90CN-qq962520537`、`launcher-gm-qq962520537`，去掉解压目录名的 `-main` 后缀 |
| 2. 先构建客户端 | Windows，二号仓 | 按[构建说明](https://github.com/MoKE-S/launcher-gm-qq962520537/blob/main/README.md#从源码构建)运行 `Build.ps1`。将 `<输出目录>/client/mo90.release.id` 单独交给服务端构建人员。玩家不需要此文件 |
| 3. 构建服务和网页 | Linux，两仓的父目录 | 按[第 1 节](部署说明.md#1-准备程序和本机数据库)依次构建一号仓的游戏服和网关、二号仓的 `GMService` 和 `gmindex`，最后生成 `gm/web/dist`。保留整个网页输出目录 |
| 4. 建库并启动游戏服 | Linux，一号仓 | [创建独立数据库](server/deploy/README.md#2-新建独立本地库)，[生成 `game.env`](server/deploy/README.md#3-准备环境变量)，填写玩家可达的公网 IPv4，放行[玩家端口](#公网与管理端口)。按[第 2 节](部署说明.md#2-启动游戏服务)运行 `run-game.sh`，等建表和频道启动完成 |
| 5. 准备 GM 和网关 | Linux，先二号仓再一号仓 | 按[第 3 节](部署说明.md#3-准备-gm-和自建发布源)保存独立的 GM 初始 Token，运行 `prepare.sh` 生成配置与索引。再按[网关手册](server/gateway/README.md#1-构建与目录)准备完整模板、签名材料和公网配置，首次初始化管理表 |
| 6. 启动并发布 | Linux，分别使用独立终端 | 先启动 [GMService](https://github.com/MoKE-S/launcher-gm-qq962520537/blob/main/gm/services/README.md#3-启动)，再启动 [Mo90Gateway](server/gateway/README.md#3-初始化与启动)。按[自建内容源](server/gateway/README.md#4-自建内容源)生成清单，在 Hub 选择 `stable`、检查候选内容并确认发布 |
| 7. 登录进城 | Windows | 按[第 4 节](部署说明.md#4-在-windows-启动-gm-和登录器)安装运行文件，把公开的 `hub/profile.json` 放在 `墨客登录器.exe` 旁。选择含 `DNF.exe` 的目录，先完成登录器更新，再更新资源，登录后选 **11 频道**、选角进城 |

**首次启动请等频道就绪。** 游戏服读取 PVF 和装备合成目录时，账号接口可能已可用。按[冷启动说明](部署说明.md#冷启动与服务就绪)确认引导、默认频道和 GM 服务已就绪，玩家网关能返回本次发布的签名启动文档后再开放登录。日常重启可直接看[重启顺序](部署说明.md#首次部署后怎样重启)。

## 从源码构建

- **Windows** 按[二号仓工具清单](https://github.com/MoKE-S/launcher-gm-qq962520537/blob/main/README.md#从源码构建)准备 PowerShell 7.4 以上、.NET 8 SDK、Flutter、Visual Studio 2022 C++ 桌面组件、Windows SDK 和 CMake。构建 GM 网页还需 Node.js 和 npm。
- **Linux** 准备 Go 1.26.5、MySQL 8.0.18 以上、Node.js 22.12 以上和 npm。[游戏服依赖表](server/deploy/README.md#1-构建)列出系统工具，网关及资源发布还需 OpenSSL 1.1.1 以上、jq、curl 和 ss。

首次完整部署用[两仓构建命令](部署说明.md#1-准备程序和本机数据库)。下方命令仅构建一号仓的两个程序，已完成整套构建时跳过。先把对应批次的 `mo90.release.id` 放到 `$HOME/mo90-private`，也可通过 `MO90_RELEASE_ID_FILE` 指定绝对路径。在一号仓根目录运行 [build-server.sh](build-server.sh)，脚本要求 `bin` 子目录尚未创建。

~~~bash
umask 077
private="$HOME/mo90-private"
mkdir -p "$private"
sh build-server.sh "$private/bin"
~~~

## 管理员首次登录

部署人员在运行 `prepare.sh` 前生成并保存至少 32 字节的独立随机令牌，首次打开 `MokeGM.exe` 时填写这个值。[GM 桌面端](https://github.com/MoKE-S/launcher-gm-qq962520537/blob/main/gm/desktop/README.md#直接连接远端管理服务)支持受控远程连接。异地管理请按手册准备 Git for Windows、连接配置和经核实的主机记录。管理工具和凭据仅供管理员保管。

在 GM「玩家管理」下打开「深渊掉落」或「团本配置」。深渊配置在后续掉落结算时生效，团本配置在下次多人开团时生效。详见 [GM 功能与接口](https://github.com/MoKE-S/launcher-gm-qq962520537/blob/main/gm/services/功能与接口.md)和[热更新说明](https://github.com/MoKE-S/launcher-gm-qq962520537/blob/main/gm/热更新说明.md)。

## 只更新 Script.pvf

**登录器只下载需要更新的 `Script.pvf`，并校验玩家已有的 `DNF.exe`。** 资源清单需要同时列出这两个文件。

| 清单路径 | `Downloadable` | 玩家端处理 |
| --- | --- | --- |
| `client/DNF.exe` | `false` | 校验现有 EXE 的摘要。若版本不符，需换用配套客户端 |
| `client/Script.pvf` | `true` | 对比摘要，需要更新时下载并安装这一个文件 |

1. 先留存可用的上一批文件，确定最终 PVF。按[原地更换步骤](部署说明.md#现有部署原地更换-pvf)同步游戏服读取文件、GM 索引及相关配置的 PVF 摘要。打包后若又修改了 PVF，按最终文件重新生成关联产物。
2. 在同一下载源和发布频道下递增资源清单的 `Sequence`，重新签署清单，在 Hub 检查候选版本并确认发布。正常更新时玩家重开登录器即可按提示完成安装。登录器应用更新另用递增的版本号。
3. 已分发的 PVF 需要回退时，恢复配套的游戏文件和索引，再用**更大的资源序号**重新发布可用内容。已接收新版的登录器会拒绝序号更低的清单。

**需要手工补包时**，按[二号仓库的手动覆盖说明](https://github.com/MoKE-S/launcher-gm-qq962520537/blob/main/OPERATIONS.md#pvf-升级与手动覆盖)准备同服同批的 `Script.pvf`、`profile.json`、`.purplemagic/state/standard/bootstrap.json`。最后一项取自已发布的签名启动文档，验签后保留原文。该路径适用于已初始化的标准便携版。新装客户端请先正常启动，让登录器自行创建状态目录和归属标记。不要把维护者的整个缓存目录打包。

## 公网与管理端口

下表为开源版默认值。`GameHost` 与 `MO90_PUBLIC_IPV4` 使用同一公网 IPv4，`BootstrapPort` 默认 `17001`，`ChannelServerId` 默认 `0`。频道的 TCP 端口按 `10000 + 频道 ID` 计算。

| 用途 | 公网端口 |
| --- | --- |
| HTTPS 注册、登录、公告、更新、内辅 | TCP 18084 |
| 游戏引导 | TCP 17001 |
| 普通频道 10、11、19 | TCP 10010、10011、10019 |
| 安图恩 23、决斗匹配 75、决斗房间 76 | TCP 10023、10075、10076 |
| 卢克 181、超时空 184、帝国竞技场 187 | TCP 10181、10184、10187 |
| 组队中继 | UDP 31800–31863 |

在云安全组和主机防火墙同时放行表中端口。使用 NAT 时保持内外端口一致。管理服务、内部账号接口与数据库只在服务器内部提供服务。远程管理时通过受控转发访问 GM 的 `/console/`。Hub 的 `/admin/` 使用独立发布口令。

## 常见问题

| 现象 | 先处理什么 |
| --- | --- |
| 能看公告，进不了频道 | 公告走 HTTPS。按[日志定位表](部署说明.md#5-常见问题与日志)分别确认引导入口和目标频道，区分 `ChannelServerId` 与玩家看到的频道号 |
| 发布后没有触发自动更新 | 在 Hub 比对已发布的来源、频道和序号，再确认客户端连接同一入口。仅替换服务器上的 PVF 不会更新玩家安装目录 |
| GM 首次打开未显示 Token | 初始 Token 由部署者准备 GM 服务时设置。首次登录使用该值，轮换后使用最新值 |
| GM 能登录，物品查询或操作失败 | 对照游戏服使用的最终 PVF，核对 GM 索引、管理配置摘要、管理表和网页输出路径 |


## 源码入口

| 程序 | 入口 | 用途 |
| --- | --- | --- |
| `Mo90Server` | [游戏启动入口](server/game/cmd/server/dnf90/) · [游戏逻辑](server/game/internal/services/dnfbridge/) | 账号、频道、组队、决斗场、攻坚战、地下城、背包和交易 |
| `Mo90Gateway` | [玩家网关](server/gateway/cmd/playergateway/) · [网关模板](server/gateway/config/) | HTTPS 登录、注册、内辅、公告、签名更新和私有管理接口 |

## 来源与许可

网关和管理服务沿用 [Cec1c/PurpleMagic](https://github.com/Cec1c/PurpleMagic) 的相关实现。PurpleMagic 上游自有代码采用 [GPL-3.0-only](LICENSES/PurpleMagic-GPL-3.0.txt)。其他来源、修改和分发条件见 [NOTICE.md](NOTICE.md) 和[网关声明](server/gateway/NOTICE.md)。游戏本体、PVF、运行数据库和签名私钥由部署者另行准备。
