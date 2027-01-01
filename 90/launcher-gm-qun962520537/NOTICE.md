# 上游来源和分发说明

本工程的登录器、GM 工作台网页及 GM 管理接口相关代码来自 [Cec1c/PurpleMagic](https://github.com/Cec1c/PurpleMagic) 的本地源码快照。上游自有代码采用 **GPL-3.0-only**，见 [GPL 第三版全文](LICENSES/PurpleMagic-GPL-3.0.txt)。本工程于 2026 年 12 月 28 日为墨客 90 社区版作了修改。

| 目录 | 来源和修改 |
|---|---|
| client/launcher | PurpleMagic 1.2.3 的 Windows 启动入口、Flutter 界面和 .NET 引擎。使用墨客标识，适配本版玩家协议、开源声明和内辅。 |
| gm/backend | GMService 和 gmindex 的 Go 源码，提供 GM 管理接口和 PVF 索引工具。构建与配置见[管理服务说明](gm/services/README.md)。 |
| gm/web | PurpleMagic 的 React GM Console，参考与 90 版配套的控制台快照。替换品牌，接入同源的深渊掉落与团本配置页面。依赖与主题声明见 [网页声明](gm/web/THIRD_PARTY_NOTICES.md)。 |
| gm/desktop | MokeGM 的 Windows WebView2 桌面工程。依赖的 [WebView2 SDK 许可](gm/desktop/licenses/WebView2-LICENSE.txt)和[第三方声明](gm/desktop/licenses/WebView2-NOTICE.txt)随源码保留。 |

分发受 GPLv3 覆盖的修改版时，应保留相应版权、修改及许可声明，按 GPLv3 提供完整对应源码和必要的构建材料。墨客品牌和启动声明不改变这些许可条件，文案中的“切勿倒卖”是社区倡议。

上游自有代码的许可不代表其他来源代码、商标、字体、游戏素材或外部依赖的许可。历史游戏代码快照未附完整许可，公开托管前需确认有分发权。本仓库没有为所有来源统一授予许可，也未附带游戏本体、PVF、运行数据库或签名私钥。
