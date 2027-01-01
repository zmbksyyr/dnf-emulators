# 上游来源和分发说明

墨客 90 社区版使用 [Cec1c/PurpleMagic](https://github.com/Cec1c/PurpleMagic) 的本地源码快照。上游自有代码采用 **GPL-3.0-only**，见 [GPL 第三版全文](LICENSES/PurpleMagic-GPL-3.0.txt)。本工程于 2026 年 12 月 28 日为墨客 90 社区版作了修改，服务端与登录器、GM 和内辅源码分别发布。

| 目录 | 来源和修改 |
| --- | --- |
| [server/gateway](server/gateway/) | PurpleMagic 管理接口、玩家网关、公告与下载源和签名更新服务。使用独立配置，对接本地游戏接口、玩家助手和两项热更新。保留[网关声明](server/gateway/NOTICE.md)中 Cec1c/ServerS5A3 与 16ww/servers5a3 的来源记录。 |
| [登录器、GM 和内辅仓库 · launcher&gm-qq962520537](https://github.com/MoKE-S/launcher-gm-qq962520537) | 包含 PurpleMagic 1.2.3 登录器、内辅、MokeGM 和 React GM Console 的改动，以及 [GMService 和 gmindex 的构建与配置](https://github.com/MoKE-S/launcher-gm-qq962520537/blob/main/gm/services/README.md)。依赖与主题声明见[网页声明](https://github.com/MoKE-S/launcher-gm-qq962520537/blob/main/gm/web/THIRD_PARTY_NOTICES.md)。 |

分发受 GPLv3 覆盖的修改版时，应保留相应版权、修改及许可声明，按 GPLv3 提供完整对应源码和必要的构建材料。墨客品牌和启动声明不改变这些许可条件，文案中的“切勿倒卖”是社区倡议。

上游自有代码的许可不代表其他来源代码、商标、字体、游戏素材或外部依赖的许可。历史游戏代码快照未附完整许可，公开托管前需确认有分发权。本仓库没有为所有来源统一授予许可，也未附带游戏本体、PVF、运行数据库或签名私钥。
