# 90CN-qq962520537

本版本是基于朱乃袜子团队二开修复的  
QQ 交流群：962520537

[登录器、GM 和内辅仓库 · launcher&gm-qq962520537](https://github.com/MoKE-S/launcher-gm-qq962520537)

> 墨客开源，切勿倒卖，交流群号：962520537

这里是墨客 90 社区版（2026 年 12 月 28 日开源版）的服务端源码。本仓库构建游戏服 `Mo90Server` 和玩家网关 `Mo90Gateway`。Windows 登录器、内辅、MokeGM 桌面端、GM 网页、`GMService` 与 PVF 索引工具 `gmindex` 由登录器、GM 和内辅仓库提供。

[**使用操作手册**](部署说明.md) · [首次登录与 GM Token](部署说明.md#4-在-windows-启动-gm-和登录器) · [常见问题与日志](部署说明.md#5-常见问题与日志) · [更新与回退](部署说明.md#6-更新与回退) · [游戏服与数据库](server/deploy/README.md) · [玩家网关与发布源](server/gateway/README.md) · [GM 服务](https://github.com/MoKE-S/launcher-gm-qq962520537/blob/main/gm/services/README.md) · [来源和许可](NOTICE.md)

## 源码入口

| 程序 | 入口 | 用途 |
| --- | --- | --- |
| `Mo90Server` | [游戏启动入口](server/game/cmd/server/dnf90/) · [游戏逻辑](server/game/internal/services/dnfbridge/) | 账号、频道、组队、决斗场、攻坚战、地下城、背包和交易 |
| `Mo90Gateway` | [玩家网关](server/gateway/cmd/playergateway/) · [网关模板](server/gateway/config/) | HTTPS 登录、注册、内辅、公告、签名更新和私有管理接口 |

第一次部署按[完整流程](部署说明.md)操作。已有配套服务端时，直接看[客户端安装与首次登录](部署说明.md#4-在-windows-启动-gm-和登录器)。GM 初始访问 Token 由部署者在准备 GM 服务时设置并单独保管。首次打开桌面端只会看到登录页。

## 从源码构建

通过 GitHub 的 **Code → Download ZIP** 下载并解压，或克隆本仓库。在 Linux x86-64 上准备 Go 1.26.5 和 GNU coreutils，从本仓库根目录执行以下命令。首次构建需能获取 Go 模块依赖或已有相应缓存。输出路径 `$HOME/mo90-private/bin` 必须是新目录。

先在 Windows 按[二号仓库构建说明](https://github.com/MoKE-S/launcher-gm-qq962520537/blob/main/README.md)生成配套客户端。将输出根目录中的 `mo90.release.id` 原样放到构建机的 `$HOME/mo90-private/mo90.release.id`，也可通过 `MO90_RELEASE_ID_FILE` 指定其他绝对路径。此文件只用于部署者构建。更换发行批次时，请同时使用对应版本的客户端和游戏服。

~~~bash
umask 077
private="$HOME/mo90-private"
mkdir -p "$private"
sh build-server.sh "$private/bin"
~~~

[build-server.sh](build-server.sh) 将 `Mo90Server` 和 `Mo90Gateway` 输出到 `$private/bin`。运行环境与数据库要求见[游戏服部署说明](server/deploy/README.md#1-构建)。完整部署还需一份有权使用的 90 客户端和配套的 `DNF.exe`、`Script.pvf`。

## 首次部署与登录

1. 按[游戏服说明第 2、3 节](server/deploy/README.md#2-新建独立本地库)创建独立的 MySQL 库 `mo90_local`，在私有目录的 `game.env` 中配置公网 IPv4、数据库连接和服务密钥。载入环境变量，用 [run-game.sh](server/deploy/run-game.sh) 启动游戏服。首次启动创建游戏表和账号表。
2. 在相邻的 `launcher-gm-qq962520537` 目录按 [GM 服务说明](https://github.com/MoKE-S/launcher-gm-qq962520537/blob/main/gm/services/README.md)执行 `sh gm/services/build.sh "$private/bin"`，使用与服务端相同的私有目录。在二号仓库的 [gm/web](https://github.com/MoKE-S/launcher-gm-qq962520537/blob/main/gm/web/README.md) 下执行 `npm ci && npm run build`，保留生成的 `gm/web/dist`。回到二号仓库根目录执行 `gm/services/prepare.sh`，生成管理配置和 PVF 索引。
3. 按[网关说明](server/gateway/README.md)准备 `gateway.json`、签名材料和公开的 `hub/profile.json`。使用 [configure-public.py](server/deploy/configure-public.py) 设置公网 HTTPS、频道地址和证书指纹。首次初始化管理表后，分终端依次启动 `GMService` 与 `Mo90Gateway`。
4. 按[网关说明第 4 节](server/gateway/README.md#4-自建内容源)创建签名资源清单、配置下载源，在本机 Hub 管理页选择 `stable` 并确认发布。向玩家提供公开的 `hub/profile.json`，签名私钥和管理凭据留在服务端。
5. 按[登录器安装说明](https://github.com/MoKE-S/launcher-gm-qq962520537/blob/main/README.md)将登录器与助手放入配套的游戏客户端目录，确保 `profile.json` 与 `墨客登录器.exe` 同级。玩家注册或登录、完成资源更新后进入游戏，首次登录默认进入 **11 频道**（TCP 10011）。

## 公网与管理端口

玩家通过公网 HTTPS 访问网关。公开配置的 `GameHost` 与服务端的 `MO90_PUBLIC_IPV4` 使用同一公网 IPv4，`BootstrapPort` 填 `17001`，`ChannelServerId` 填 `0`。九个游戏频道的 TCP 端口按 `10000 + 频道 ID` 计算。

| 用途 | 公网端口 |
| --- | --- |
| HTTPS 注册、登录、公告、更新、内辅 | TCP 18084 |
| 游戏引导 | TCP 17001 |
| 普通频道 10、11、19 | TCP 10010、10011、10019 |
| 安图恩 23、决斗匹配 75、决斗房间 76 | TCP 10023、10075、10076 |
| 卢克 181、超时空 184、帝国竞技场 187 | TCP 10181、10184、10187 |
| 组队中继 | UDP 31800–31863 |

在云安全组和主机防火墙放行表中端口，使用 NAT 时保持内外端口一致。管理服务、游戏账号内部接口和数据库使用服务器回环地址。管理人员通过本机 `http://127.0.0.1:18082/console/` 登录工作台，远程操作时将本机 18082 转发到服务器回环端口 18082。资源发布确认使用服务器本机 `http://127.0.0.1:18081/admin/` 和独立的 Hub 发布口令。

在“玩家管理”下打开“深渊掉落”或“团本配置”。深渊配置在后续掉落结算时生效，团本配置在下次多人开团时生效。操作范围见 [GM 功能与接口](https://github.com/MoKE-S/launcher-gm-qq962520537/blob/main/gm/services/功能与接口.md)和[热更新说明](https://github.com/MoKE-S/launcher-gm-qq962520537/blob/main/gm/热更新说明.md)。

## 来源与许可

网关和管理服务沿用 [Cec1c/PurpleMagic](https://github.com/Cec1c/PurpleMagic) 的相关实现。PurpleMagic 上游自有代码采用 [GPL-3.0-only](LICENSES/PurpleMagic-GPL-3.0.txt)。其他来源、修改和分发条件见 [NOTICE.md](NOTICE.md) 和[网关声明](server/gateway/NOTICE.md)。游戏本体、PVF、运行数据库和签名私钥由部署者另行准备。
