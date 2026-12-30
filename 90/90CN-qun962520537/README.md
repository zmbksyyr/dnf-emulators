# 90CN-qq962520537

本版本是基于朱乃袜子团队二开修复的  
墨客开源，切勿倒卖。QQ 交流群 **962520537**

这里是墨客 90 社区版的**一号仓库**，基于 2026 年 12 月 28 日开源版，提供游戏服 `Mo90Server` 和玩家网关 `Mo90Gateway` 源码。Windows 登录器、内辅、MokeGM、GM 工作台网页、`GMService` 和索引工具 `gmindex` 在[二号仓库 launcher-gm-qq962520537](https://github.com/MoKE-S/launcher-gm-qq962520537)。

## 从这里开始

| 想做什么 | 按哪份说明操作 |
| --- | --- |
| 首次搭服 | [完整部署手册](部署说明.md) · [游戏服与数据库](server/deploy/README.md) · [GM 服务](https://github.com/MoKE-S/launcher-gm-qq962520537/blob/main/gm/services/README.md) |
| 已有服务器，只换 PVF | [原地更换 PVF](部署说明.md#现有部署原地更换-pvf) · [准备资源清单并在 Hub 发布](server/gateway/README.md#4-自建内容源) |
| 升级旧网关或迁移配置 | [已有部署迁移兼容配置](server/gateway/README.md#已有部署迁移兼容配置) · [更新与回退](部署说明.md#6-更新与回退) |
| 安装客户端、首次登录 GM | [Windows 安装与首次登录](部署说明.md#4-在-windows-启动-gm-和登录器) · [玩家操作手册](https://github.com/MoKE-S/launcher-gm-qq962520537/blob/main/OPERATIONS.md) |
| 进程已启动但进不了游戏 | [常见问题与日志](部署说明.md#5-常见问题与日志) · [客户端提示与频道错误码](https://github.com/MoKE-S/launcher-gm-qq962520537/blob/main/OPERATIONS.md#7-按提示排查) |

## 源码入口

| 程序 | 入口 | 用途 |
| --- | --- | --- |
| `Mo90Server` | [游戏启动入口](server/game/cmd/server/dnf90/) · [游戏逻辑](server/game/internal/services/dnfbridge/) | 账号、频道、组队、决斗场、攻坚战、地下城、背包和交易 |
| `Mo90Gateway` | [玩家网关](server/gateway/cmd/playergateway/) · [网关模板](server/gateway/config/) | HTTPS 登录、注册、内辅、公告、签名更新和私有管理接口 |


## 从源码构建

1. 从 GitHub **Code → Download ZIP** 下载两个仓库并解压，或分别克隆到同一个父目录。使用部署手册中的命令时，先去掉 ZIP 解压目录名末尾的 `-main`。
2. 在 Windows 按[二号仓库构建说明](https://github.com/MoKE-S/launcher-gm-qq962520537/blob/main/README.md#从源码构建)生成配套客户端。整仓构建取 `<输出目录>/client/mo90.release.id`，单独构建登录器取 `<登录器输出目录>/mo90.release.id`。将该文件原样交给服务端构建人员，放到 `$HOME/mo90-private/mo90.release.id`，或通过 `MO90_RELEASE_ID_FILE` 指定绝对路径。此文件不放进玩家包。
3. Linux x86-64 构建机准备 Go 1.26.5、GNU coreutils 和 Go 模块依赖。进入**一号仓库根目录**执行下列命令。构建脚本会创建 `bin`，首次构建时该子目录须尚未存在。

~~~bash
umask 077
private="$HOME/mo90-private"
mkdir -p "$private"
sh build-server.sh "$private/bin"
~~~

[build-server.sh](build-server.sh) 将两个程序写入 `$private/bin`。首次部署还需准备有权使用的 90 版游戏资源、`DNF.exe` 和配套的 `Script.pvf`。已完成构建时可跳过[部署手册](部署说明.md#1-准备程序和本机数据库)中重复的构建命令。

## 首次部署与登录

1. **启动游戏服。** 按[数据库说明](server/deploy/README.md#2-新建独立本地库)创建独立的 `mo90_local` 库，在受控运行目录配置 `game.env`。载入环境变量，使用 [run-game.sh](server/deploy/run-game.sh) 启动游戏服并等待建表完成。
2. **准备 GM。** 在二号仓库根目录执行 `sh gm/services/build.sh "$private/bin"`。进入 [gm/web](https://github.com/MoKE-S/launcher-gm-qq962520537/blob/main/gm/web/README.md) 执行 `npm ci && npm run build`，保留 `gm/web/dist`。回到二号仓库根目录，按 [GM 服务说明](https://github.com/MoKE-S/launcher-gm-qq962520537/blob/main/gm/services/README.md)设置初始访问 Token，再运行 `gm/services/prepare.sh` 生成管理配置和 PVF 索引。若另开终端，需重新设置 `private` 并载入 `game.env`。
3. **启动网关。** 按[玩家网关说明](server/gateway/README.md)准备 `gateway.json`、签名材料及玩家公开配置 `hub/profile.json`，用 [configure-public.py](server/deploy/configure-public.py) 写入玩家入口和证书指纹。首次启用 GM 时先初始化管理表，再分终端依次启动 `GMService` 和 `Mo90Gateway`。
4. **发布资源。** 按[自建内容源](server/gateway/README.md#4-自建内容源)制作并签署资源清单，在 Hub 管理页启用下载源、选择 `stable`、检查候选内容并确认发布。仅保存下载源时，玩家还拿不到新版本。
5. **交付玩家。** 按[登录器安装说明](https://github.com/MoKE-S/launcher-gm-qq962520537/blob/main/README.md#安装登录器和内辅)放好登录器和助手，`profile.json` 放在 `墨客登录器.exe` 旁。登录器完成更新后注册或登录，默认进入 **11 频道**。运营配置、签名私钥和管理凭据留在服务器。

**冷启动期间**，游戏服会读取 PVF 并加载装备合成目录。等游戏服务输出启动完成日志（如 `dnfbridge started` 或 `service started`），并确认账号接口、引导和默认频道均已监听。启用 GM 时还应看到 `external GM service ready`。玩家 HTTPS 网关能够返回当前签名的 `/launcher/v2/bootstrap.json` 后再开放登录。加载时间取决于资源和机器，进程出现时可能仍在初始化。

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

在 GM「玩家管理」下打开「深渊掉落」或「团本配置」。深渊配置在后续掉落结算时生效，团本配置在下次多人开团时生效。详见 [GM 功能与接口](https://github.com/MoKE-S/launcher-gm-qq962520537/blob/main/gm/services/功能与接口.md)和[热更新说明](https://github.com/MoKE-S/launcher-gm-qq962520537/blob/main/gm/热更新说明.md)。

## 来源与许可

网关和管理服务沿用 [Cec1c/PurpleMagic](https://github.com/Cec1c/PurpleMagic) 的相关实现。PurpleMagic 上游自有代码采用 [GPL-3.0-only](LICENSES/PurpleMagic-GPL-3.0.txt)。其他来源、修改和分发条件见 [NOTICE.md](NOTICE.md) 和[网关声明](server/gateway/NOTICE.md)。游戏本体、PVF、运行数据库和签名私钥由部署者另行准备。
