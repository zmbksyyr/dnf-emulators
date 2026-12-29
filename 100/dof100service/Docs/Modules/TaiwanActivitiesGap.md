# 台湾 DNF100CN-Perfect 全部活动对照与本服缺口

2026-12-29 · S9A1 · 只读研究，仅新增本文件，不改代码、测试、旧表或旧文档。

## 0. 结论摘要

### 0.1 版本与读取口径

- 台湾：`D:\baidu_tongbu\BaiduSyncdisk\源码参考\DNF100CN-Perfect`，`origin/main = 008545f026744185e0f70a173646c5207199045d`（2026-12-29 00:03:26 +0800）。全部文件用 `git -C ... show origin/main:<路径>` 读取，未使用落后工作树。范围为 `02-开发源码/精灵的诗歌/src/FreshRoot/Activities03/` 全部 62 个文件，以及同目录 `GameServer.Festival*.cs`、`ActivityControl.cs`、`ActivityControl.Calendar03.cs`、`ActivityPulse03.cs`、`Activities03` 引用的根目录活动文件。
- 典藏 1.3：`100CN典藏单机版-1.3公开基础源码.zip`（17,349 条目）。确认包含同路径的 62 个 `Activities03` 文件及 `GameServer.FestivalItems/FestivalPass/FestivalPrivilege/FestivalRaidReceipts/FestivalReceipts/FestivalRoutes/FestivalTime/FestivalWeek`、`ActivityControl.cs`；未逐文件做字节 diff。
- 精灵 `poemtry-of-elves`：只有 `src/FreshRoot/ActivityControl.cs`、`GameServer.FestivalNative.cs`、`GameServer.FestivalPanels.cs` 三份活动相关根文件，没有 `Activities03` 这一整套。
- 115 自修版：`DNF115自修版-完整源码-20261226.zip`（2,587 条目）只有 `Cn115ActivityEvents.cs`、`PvfActivityEventScript(s)Parser.cs`、`SqliteActivityEventStore.cs` 等，不包含 `Activities03` 这套活动实现；115 仅作活动事件/在线计时等机制旁证。`115cn-main.zip`、`115CN服务端源码_20261201_1824.zip` 同样没有 `Activities03`。
- 本服：`S9A1/Server/src`、`Server/tests`、`Docs/Modules`，客户端版本 37.9.13.0；`S9A1/Server/Data/Pvf/Script.pvf` 索引 2,524,461 条路径，`stackable` 80,791 条、`equipment` 212,487 条。台湾源码注释和客户端样本多处标 38.9.12.0，是本报告区分“本版能落地”与“异版专属”的主要依据。
- 证据表：`笔记/交接记录/客户端115交叉扫修-20261229/115-03-请求总对照.csv`、`115-05`、`115-06`、`115-11`；`客户端全量扫描-20261229`；`S9A1/Docs/典藏版专项复查-20261222/39-活动控制与本地证据.tsv`；`_work/business-audit-1228/业务分发对照.csv`。

### 0.2 本服现在实际“看得见”的活动

1. 客户端登录 N108 模板（`Server/src/Serve100.Protocol/Native/NativeFinishedTemplates.cs:12`，解码后 1,688 字节）固定的 20 个活动号：
   `143, 266, 374, 414, 462, 482, 2395, 2449, 2514, 2520, 2531, 2535, 2554, 2563, 2583, 2585, 2602, 2615, 4170, 4171`；附加项 `2363, 2520`。
   当前 `NativeFinishedModule.cs:221` 删除 2531（回归活动未具备资格时不推）、补 2378（公会红包页签）；其余行保留模板。
2. 本服 `LocalServerActivities.Current = [4171, 2520, 2554]`（`Serve100.Game/LocalServerActivities.cs:12`）。`LocalFateModule.cs:318-327` 在 C120（非首登原生模式）会重发一个只允许 `4171/2520/2554` 的 N108，协议层 `LocalFatePackets.EventVisibility108` 明确拒绝其他活动号（`Serve100.Protocol/LocalFatePackets.cs:153-164`）。**新增活动必须同时处理这条路径，否则可能被三项旧列表覆盖；本报告未实测该覆盖行为。**
3. GM 活动中心管理表（`Serve100.Host/GmNativeGlobal.Events.cs:14-31`）只有 15 行：`4170, 374, 4171, 2585, 143, 2531, 2615, 2520, 2554, 2583, 2602, 387, 2586, 228, 115`。其中 `387/2586/228/115` 不在 N108 模板的 20 个号里（`387` 由自身 N1761 及抓包流程驱动，`2586` 由 C1877/N2047 驱动）。
4. 本报告查到的活动实现入口：`4171`、`2520`、`2615`、`2483/2484`（含 `C1632/C1633/C1769`）、`387`、`2586`、`143`（本服是裂缝注视者，不是台湾的袖珍罐碎片）、`2535`、`2552`、`2554`、`4170`、`2585`、`2602`、`2531`、红玉的诅咒/伪墓/红玉匣。其余台湾活动在本服没有业务处理器。

### 0.3 核心缺口

- **本版 PVF 有完整 UI/数据/道具、本服完全没接，且可用共享请求号进入**：**2208 累计签到、313 累积在线得好礼、601 像素勇士大创造、2557 飞空艇传说**；另有 **368/851/2107 升级加速作战**（资源存在但实现量大）。
- **台湾默认活动清单中本版客户端资源/道具不足，不能按“台湾有就照搬”**：`2370 花篮、2403 黄金之沙、2365 骑士大竞猜、2637 熊猫对对胖、2347/322 果汁机、4180/4181/4182/4188/10003 精灵系、2646 圣域降临、427 奇迹缝纫机、389/615/2636 土罐系、320 合金战士、2631 魂·异界`。详见第 2 节。
- **不是缺口**：红玉/古墓/红玉匣、4171、2520、2615、2483/2484+C1632/33/1769、387、2586、2535、2552、2554、4170、2585、2602、143（裂缝）均已实现或主体已接，不列入下一批推荐。
- **门槛**：`601/2557/2208/313/368` 都不在当前 N108 模板中，`GmNativeGlobal.Activities` 也没有；要落地必须先补“ActivityPulse/N108 活动号下发 + 推荐图/活动计数底座”，否则客户端没有入口，或只有空窗口。

## 1. 活动总表

状态口径：**已实现**＝本服有完整或主体业务，并有文档/回归；**部分**＝只覆盖部分入口/计数/子机制；**缺失**＝本服无该活动业务；**不适用/异版**＝本版客户端（37.9.13.0）缺 UI、数据、发放道具或请求证据；**过期/缺资源**＝历史上存在，本版有零散资源但奖励道具/入口不足。所有“PVF 存在”均为本次实际查询本机 `Script.pvf` 的结果，逐条见第 4 节。

### 1.1 本版可落地且本服缺失（按可落地性排序）

| 页签：活动（活动号） | 台湾入口/方法 | 请求/通知与 115-03 证据 | 本服现有模块/文件 | 状态 | 本版 PVF/道具 | 可落地性/优先级 | 备注 |
|---|---|---|---|---|---|---|---|
| **飞空艇传说（2557）** | `Activities03/GameServer.FestivalAirship.cs`（`SailAsync`、`ChangeFleetAsync`、`ShipyardAsync`）；`GameServer.SkyView03.cs`（`HandleSky03Async`、`N2072`）；`SkyRoutes03.cs`；`SkyTrade03.cs`；`SkyChanges03.cs`；`AirMap.Pvf.cs`；`SideMissions.cs`/`SideShops03.cs`；`FestivalPlay.Pvf.cs`；`SideMissions.Pvf.cs` | C681 事件 2557（`PandaMatch.cs:121` 派发 `HandleSky03Async`）；C680 事件 2557 刷新（`SkyView03.cs:154-169`）；C507 航空补给（`UseAirSupply03`）；C21 贸易/船坞商店；N2072 航行 68B/船坞 140B/货舱 1024B；115-03：C680 应答 `037BDBD2`、C681 应答 `033AF442`、C507 应答 `0003320F`、C21 应答 `033E946A`，均本版固定发送且本服已装通用入口 | **无**；`Server/src` 无 2557、无 `FestivalAirship`/`Sky*` | **缺失** | **全**：`live/event/chn/2021/0617_flyingshipstory/` 共 1,040 条路径；含 `mission.evt`、`item.evt`、`map/map_01..30.evt`、`objectmaps.lst`；39 个 XUI（sailing/shipyard/trade/hud/场景）；25/25 个抽样奖励/材料道具在 `stackable`（490022037、490022061、490022553…） | **高**（大机制；与 601 共用 SideMissions/SideShops/FestivalPlay） | 不在当前 N108 模板，需新增 2557 活动号与完整记录；奖励道具 PVF 固定期限为 2021-08-05 左右，需沿用本服现有 `ResourceExpiration`/礼盒到期覆盖策略并逐项核对 |
| **像素勇士大创造（601）** | `PixelTown.cs`、`PixelCustomers03.cs`、`PixelEquipment03.cs`、`PixelExpedition03.cs`、`PixelDecoration03.cs`、`PixelView03.cs`；数据 `PixelGoods03.Pvf.cs`、`PixelGradesCN.Pvf.cs`、`PixelMonsters.Pvf.cs`、`FestivalPlay.Pvf.cs`（房屋/费用/等级）；`SideMissions.cs`/`SideShops03.cs` | C680/C681 事件 601（`PandaMatch.cs:120`、`PixelView03.cs:147/153`、`PixelTown.cs`）；C507/C160/C510 使用/开箱；C21 商店；115-03：C680/C681/C507/C21 已组装同号，本服只有通用 `LocalCommerceModule`/`LocalCommunicatorModule`，无事件 601 分支 | **无**；`Server/src` 无 Pixel/Festival/SideShop | **缺失** | **全**：`event/chn_event/210311_bitandfigther/` 与 `event/bitandfigther/` 共 3,238 条路径；`bitandfightereventinfo.evt`（5,205B）、`itemscript.lst`、`expedition/*.evt`、`item/equipment/*.evt`；2020/2021 两套 XUI 共 69 个；39 表记 46 件本服事件道具，抽查 490020712/713/714/721 均在索引 | **高**（内容量最大；实现量最大，7 个服务端文件+数据表） | 不在 N108 模板；需新增 601 完整记录（台湾 `ActivityControl` 用 601 短记录也可，但开启后需实测）；固定期限道具同上 |
| **累计签到（2208）** | `Activities03/GameServer.WeekAttendance.cs`（`HandleWeek03Async`、`PublishWeek03Async`、`CardForWeek03`、N1084）；计数由 `GameServer.RecommendedClear03.cs` + `CharStore.RecommendedWins03.cs` 经 `ApplyRecommendedTasks03` 推进 | C1107 本版固定发送 `02A12CDB`、应答注册 `0001CEAB`（115-03 当前未接）；C681 事件 2208（`PandaMatch.cs:124`）；N1084（459B 日签/周签共用表）；`ActivityControl` 活动号 2208 | **无**；现有 `LocalPeriodConnectionModule`（387）、`LocalDailyAttendanceModule`（2586）都不是 2208 | **缺失** | **全**：`event/chn_event/chn_totalattendance.evt`（270B）；`ui/event/20200723_weeklyattendance/main.xui`、`ui/event/weeklyattendanceevent/weeklyattendanceevent.xui`、`eventtotalattendancecheckwindow.xui`；9/9 个道具（490022652–58、490022661/662）在 `stackable` | **高（首批最小闭环）** | 不在 N108 模板；需要推荐图通关/补签计数。现成 `LocalActivityFacts` 已能产 recommended 通关/死亡事实（`LocalActivityFacts.cs:50-76`）；台湾代码仅约 170 行 |
| **累积在线得好礼（313，HoneyTime）** | `Activities03/GameServer.HoneyTime.cs`（`HandleHoneyAsync`、`PublishHoneyAsync`、`HoneyBook`）；`FestivalTime` 在线计时；活动号 313 | C680 事件 313 刷新/领奖（`HandleHoneyAsync`）；N1294 固定分组 9/10/11/22B；115-03：C680 已装通用入口、应答 `037BDBD2`，但本服无 313 分支；`ActivityControl` 的补缺清单含 313 `累积在线得好礼`（2347 为存储键） | **无**；387 的在线计时/签到与之不同（387 是 5400 秒周签到；313 是 30 分钟档、每日 120 分钟、5 日周期） | **缺失** | **全**：`event/honeytime.evt`（390B）；`ui/event/dfo/2021/0223/honeytime/honeytime.xui`；490021322/324/625/775 均在 `stackable`（其中 490021322 为 `[期限]` 2021-05-20 礼盒） | **高（首批，小到中）** | 不在 N108 模板；需复用 387 的在线时长事务/上下线结清；道具固定期限需按既有覆盖处理。与 2347/322 旧果汁机不是同一套 |
| **升级加速作战（368/851/2107）** | 根目录 `GameServer.LevelAcceleration.cs`、`GameServer.BladeSong.cs`、`BladeSongCatalog.cs`、`CharStore.Growth*` 等；2107 控制 368（选角）与 851（任务奖励）别名；ActivityControl 的 `ImplementedEventIds`/`VisibleEventIds` 处理别名联动 | C680 事件 320/368/851/2107 分支（本服 `LocalPeriodConnection` 只接 387）；N1588、N108；N108 模板没有 368/851/2107；GM 管理表也没有 | **活动层无**；本服有零散的刃影任务/升级券/道具使用，不等于活动角色绑定、57 个加速图、等级段和任务奖 | **缺失** | **存在**：`etc/levelacceleration/levelacceleration.etc`、`ui/levelacceleration/*`（11 个 XUI）、`contents/2021/charactergrowth/etc/characgrowtheventdungeon.etc`、`event/songofbladespeceventscript.evt`、`event/characgrowtheventdungeondrop.cos`；39 表记 11 件事件道具（10316669–73、10319948–53） | **中高（资源齐但工作量最大）** | 57 个加速图、角色绑定/换角、等级段、疲劳、清图药剂、首登礼包、刃影同号图均需逐项核；建议排在 2208/313/601/2557 之后 |

### 1.2 本服已实现/部分（不列入下一批推荐）

| 活动/系统 | 台湾入口/文件 | 请求/通知与 115-03 证据 | 本服模块/文件 | 状态 | 本版 PVF/备注 |
|---|---|---|---|---|---|
| **红玉的诅咒 / 伪墓 / 红玉匣 / 红玉合成** | `Activities03/GameServer.Ruby03.cs`、`RubyWindow.cs`、`RubyChest03.cs`、`RubyMix.cs`、`RubyFloor03.cs`、`RubyTombs.cs`、`CharStore.Ruby03.cs`、`CharStore.RubyTombs.cs`、`RubyFloor03.Pvf.cs`、`RubyTombs.Pvf.cs` | C1719 选箱、C1875 合成、N1736/1737/1738、C21 红玉商店 400000201；常驻内容无活动号；115-03 C21 已装通用入口 | `LocalRubyCurse`、`LocalRubyRoutes`、`LocalRubyTreasure`、`LocalRubyCompound`、`LocalRubyProjection`、`LocalDungeonCatalog.Ruby`；`Docs/Modules/RubyCurse.md`；`RubyCurseTests`/`RubyExtensionTests` | **已实现（主体）** | `etc/curseofbloodyfruit/curseofbloodyfruitparameter.etc`、`dungeon/kcontents3/curseofbloodyfruit/curseofbloodyfruit_01f..60f.dgn` 及 MAP 均在本版；六种宝箱 10312271–74、10319994、10319996 在索引。边界：本服按 seed 选普通层变体、非原生随机；台湾 `Ruby03.cs` 的 10312077/490025972 拾取后 40 秒被动未接，且 490025972 在本版索引缺失。不推荐重复做 |
| **命运抉择Ⅱ：混沌的余响（4171）** | 根目录 `GameServer.DestinyTown.cs`、Destiny* 系列 | C681 事件 4171；115-03 C681 已装 `LocalFateModule.Handler` | `LocalFate*`、`LocalFateModule`、`Docs/Protocols/Fate-02.md` | **已实现（主体）** | 新增 C681 事件时需在同一 `RouteActivity03`/分流处接入，不能覆盖 4171 的 681 分支 |
| **阿拉德探险记（2520）** | 根目录 `GameServer.BattlePass.cs`、`CharStore.BattlePass.cs`、`BattlePassCatalog.cs` 等 | N108 模板含 2520；C1767（任务领取/商城访问）、C1768（单项/全部领奖）、N1850–1852；115-03 C1767/1768 已装 `LocalBattlePassModule` | `LocalBattlePass*`、`Docs/Modules/BattlePass.md` | **已实现（有边界）** | 本地每日/每周组合等概率选组、赛季固定；每周表含重复 ID28 保留不抽；资格/奖励同事务。台湾的 `GameServer.FestivalPass.cs` 与 2520 同源 |
| **每周任务（2615）** | 根目录 `GameServer.WeeklyWindow.cs`；`Activities03/RecommendedClear03.cs`、`RecommendedTasks03.cs`；`CharStore.RecommendedWins03.cs` | 本版 C1917（不是 C1919）、N2110；115-03 C1917 已装 `LocalWeeklyMissionModule`；台湾 38.9.12.0 才改用 C1919 | `LocalWeeklyMission*`、`Docs/Modules/WeeklyMission.md` | **已实现（有边界）** | 推荐图/挑战/未央/红玉/攻坚战等 8 类进度；每周 3 角色×5 档。邮件 15 天期限未实现 |
| **DNF 优享礼遇特权（2483/2484）+ 个人传送/领奖/装备租赁（C1632/C1633/C1769）** | 根目录 `GameServer.FestivalPrivilege.cs`、`GameServer.PrivilegeRentals.cs`、`PrivilegeRentals.Pvf.cs`；`ActivityControl.Calendar03.cs` 的 N108 额外参数 2520/2484/2370 | C1632 发送 `0141E94B`/`0141E9CD`、应答 `0141E437`；C1633 发送 `039805FE`、应答 `0141E453`；C1769 发送 `00F76E3A`、应答 `00F7453F`；115-03 当前 `LocalPrivilegeModule.Handler` 已装 C1632/C1633，C1769 由本轮另派实现 | `LocalPrivilege*`、`LocalPrivilegeModule.cs`、`LocalPrivilegeRentals.cs`、`LocalPrivilegeRentalCatalog.cs`、`SqliteStateStore.Privilege.cs` | **已实现** | `etc/chn_privilegeservice.etc`（33,725B）存在；30 天/每日礼盒/累计 5/15/25 天/副本增益/租赁包均按本版 PVF。C1769 租赁不重复推荐 |
| **周末累计在线站街/悠然的冒险签到（387）** | 本服/115 活动，不在台湾 ActivityControl 默认 24 项内；抓包与 `event/periodconnectionkeepingevent.evt` | C680 事件 387 查询/签到/累计领取；N1761；115-03 C680 已装 `LocalPeriodConnectionModule` | `LocalPeriodConnection*`、`Docs/Modules/PeriodConnection.md` | **已实现** | 5400 秒周签到、累计 1–4 档、推荐图 +60 秒、周四 06:00 切周；道具 490023630–634 走既有到期覆盖 |
| **每日签到·再次相逢（2586）** | 根目录 `GameServer.AttendanceStone.cs`、`AttendanceStoneCN.Pvf.cs`；本服对应 `LocalDailyAttendance` | C1877（24B，首日 13）、N2047；115-03 C1877 已装 `LocalDailyAttendanceModule` | `LocalDailyAttendance*`、`SqliteStateStore.Activities.cs` | **已实现** | 与 2208 的“周累计签”是两套，不能互替 |
| **裂缝注视者快车道（本版 143）** | 根目录 `GameServer.FissureWatcher` 相关（非 Activities03 的 BrokenJar） | C613（发送 `030BAC59`，应答 `030B6CAF`，115-03 未接）、C614（多发送点，应答 `030B6C93`，本服 `LocalFissureWatcherModule`） | `LocalFissureWatcher*`、`LocalFissureWatcherModule.cs` | **已实现** | **台湾 143 是“袖珍罐碎片不要扔”，与本版 143 不同**；见第 2.3 节，禁止按同号移植 |
| **云上长安战未央（2535）** | 根目录 `GameServer.Miang.cs`、`CharStore.Miang*.cs`、`GameServer.MedalDaphne.cs`；N108 模板含 2535 | 频道 69、司南/未央副本；115-03 无独立活动号；本服 `LocalWeiyang` 大量实现 | `LocalWeiyang*`、`LocalWeiyangModule`、`SqliteStateStore.Weiyang*`、`LocalDungeonCatalog` 的 Gate 69 逻辑 | **已实现（主体）** | 包含剧情 8720、司南大厅、未央幻境；本次未重跑测试 |
| **冥域时空（2552）** | 根目录 `GameServer.DarkDimension.cs`、`DarkWorld.cs`、`Santorini.cs`；`ActivityControl` 默认活动；N108 模板含 2552（在 `ActivityPulse03`） | 本服以 `LocalDarkDimension` 接入：御魔值、次元/庭院 20 层、周界与奖励；115-03 无独立请求号 | `LocalDarkDimension.cs`、`LocalDungeonCatalog.DarkDimension.cs`、`LocalEntryModule` 的 Gate 188 | **已实现（主体）** | 世界/副本/结算主体在；商店、任务、活动开关的完整对齐未在本次重核 |
| **圣者遗物箱（2554）** | 根目录随机箱/圣者遗物箱体系；N108 模板含 2554，附加项 2520 相关 | 本服 `LocalAncientHeroLuckyBox*`；115-03 中 2554 是独立活动号 | `LocalAncientHeroLuckyBoxModule.cs`、`LocalAncientHeroLuckyBoxCatalog.cs` 等 | **已实现（主体）** | 本次未重跑 |
| **地下城采矿大亨（4170）** | 根目录 `GameServer.Mining*`、`LocalMining.cs`；N108 模板含 4170，GM 管理表有 | C681 事件 4170；本服 `LocalMiningCarbonModule`；`115-03` C681 已装通用路由 | `LocalMining*`、`LocalMiningCarbonModule.cs` | **已实现** | 39 表记 4 件本地事件道具（490023726–29） |
| **机智的畅玩探索（2585）** | 根目录 `LocalWiseDnfLife*`；N108 模板含 2585，GM 管理表有 | C1873 等；本服 `LocalWiseDnfLifeModule` | `LocalWiseDnfLifeModule.cs`、`LocalWiseDnfLife*`、`Docs/Modules/WiseDnfLife.md` | **已实现** | 39 表记 9 件本服事件道具 |
| **积分商城任务与成就（2602）** | 本服 `LocalMileageModule`；N108 模板含 2602，GM 管理表 Names 有 | N2091/N2092/C1911；本服 `LocalMileageModule` | `LocalMileage*`、`LocalMileageModule.cs` | **已实现** | — |
| **迎冒险家回归 多重好礼大派送（2531）** | 本服 `NativeFinishedModule`；N108 模板含 2531（按资格删行） | N1811/N1935；C1759 发 `011620B6`，本服已装 `LocalNativeGapModule.AttendanceClaim`（签到领取，不是回归资格） | `NativeFinishedModule.cs`（`ActiveReturnEvent`）、`LocalSupport*` | **部分/已实现（资格受支持状态控制）** | 当前模板按资格条件删除 2531；不能视为所有账号都有回归活动 |
| **城镇氛围与定时调度（2583）** | GM 管理表有 `2583`；N108 模板含 2583；台湾 `ActivityPulse03` 用于常开事件 | 未找到独立业务处理器；N2035 相关通知在城镇/入口链路 | GM 管理表/城镇调度相关（无独立活动模块） | **部分** | 不是本次缺口重点；N108 仅作为氛围/调度开关 |
| **最强大作战（374，N108 模板有）** | N108 模板含 374，GM 管理表有 `N108/N1616/C680`；台湾 ActivityControl 默认清单不含 374 | C680 事件 374 未见本服分支；115-03 C680 已装通用 `LocalPeriodConnection`（只处理 387） | **未找到业务处理器** | **缺失/待核（不在本次 31 项重点）** | `event/properdungeonmissionevent.evt` 存在（280B）；建议单独立项，不混入本批 |

### 1.3 本版资源/请求不足，本服缺失（不适用/过期/需反推）

| 活动（活动号） | 台湾入口/方法 | 请求/通知与 115-03 证据 | 本服 | 状态 | 本版 PVF/道具证据 | 可落地性/优先级 | 备注 |
|---|---|---|---|---|---|---|---|
| **赛丽亚的花篮（2370）** | `Activities03/GameServer.FlowerAttendance.cs`；`FlowerJars.Pvf.cs`；`ActivityControl.Calendar03`（N108 参数 2370） | C680/C681 事件 2370；C1288（花篮领取）；N1198；115-03 C1288 发送 `01FF5CFB`、应答 `0001159F`，未接 | 无 | **缺失/不适用** | 官方 2370 UI `ui/event/chn_event_2016/160825_daily_attendance/flowerbasketofseriacalendar.xui` **不存在**；花篮三件 490025782–84 均不在 stackable；39 表记 0 件本服事件道具 | **低（不建议）** | 即使复制服务端，本版缺 UI 和花篮/奖励；不能靠新建 2370 道具解决 |
| **黄金之沙 神秘之瞳（2403/295）** | `Activities03/GameServer.GoldenDust.cs`、`GoldenDust.Pvf.cs` | 活动 2403、计数 295；C681/C507/C21 为共享入口；115-03 无独立活动号 | 无 | **过期/缺资源** | `event/chn_event/chn_harvest2017.evt` 与 `ui/event/chn_event_2018/180918_goldendust/*` 存在；但 78/78 个 490009xxx 道具全缺；39 表记 0 件 | **低（不建议）** | 2018 老活动；缺全部核心道具（沙、瞳、奖励、商店商品） |
| **骑士大竞猜（2365）** | `JoustHunt03.cs`、`JoustRounds03.cs`、`JoustSupplies03.cs`、`JoustWindow03.cs`、`SideShops03.cs` | C1285 发 `01F0F145`/应 `01F0F038`；C1286 发 `02007EF4`/应 `01F0F054`；C1287 发 `02007E5F`/应 `01F0F070`；C1288 发 `01FF5CFB`/应 `0001159F`（115-03 均标未接）；C507/C160/C510 补给；N1232 | 无 | **过期/缺资源** | `event/chn_event/chn_joust.evt`（4,150B）和 6 个 `ui/event/chn_event_2016/joustmatchesevent/*.xui` 存在；但 7/7 个抽样道具（490005594、490009180–183、490009189/190）全缺；39 表记 0 | **低（不建议先做）** | 有本版固定发送和 UI/evt，但奖励/竞猜材料缺失；需先恢复道具版本，且可能属于旧赛季 |
| **萌萌熊猫对对胖（2637）** | `PandaMatch.cs`；`MayProgress.cs`；`MayShops.cs` | C681 事件 2637、C21 熊猫商店、N2166；115-03 C681/C21 已装通用入口，但本服无 2637 | 无 | **不适用** | 19/19 个 490026xxx 道具全缺；只找到 2019 年换脸活动的 `ui/event/chn_event_2019/190618_facechanging/calendar/190618_panda_calendar.xui` 和通用 `ui/event/chn_pairpuzzle/pairpuzzle.xui`，未见 2637 活动日历/窗口；39 表记 0 | **低（不建议）** | 不在 N108 模板；缺全部入场/积分/兑换道具 |
| **消暑果汁机（2347→322）/旧果汁机（322）** | `OnlineWelfare03.cs`（2347 为存储键、展示 322）、`SummerJuice03.cs`（322 配方） | C680 事件 322/313 相关；115-03 C680 已装通用入口，本服无 2347/322 | 无 | **过期/缺资源** | `ui/event/20170615_juice/20200528/{machine,calendar,result}.xui` 存在；但 17/17 个 490008888–900、490008930–33 道具全缺；39 表记 0 | **低（不建议）** | 旧在线礼与果汁机共用 2347/322；与 313 混用会错发；不得按 313 复用 |
| **精灵战歌（4180）** | `ElfDefense03.cs`、`ElfDefenseRoutes03.cs`、`ElfDefenseTable.Pvf.cs`；根 `ElfActivities.Pvf.cs`、`ElfRewards.Pvf.cs` 等 | C1953/C1954/C1955；N2149；115-03 只有 `[参考1953/1954/1955]`，标“仅参考或旧表/未见固定发送”，**本版无同号发送证据**；无 C680/C681 分支 | 无 | **异版专属/不适用** | `elventowerdefense.evt` 在 PVF 全路径搜索为 0；2022-04-21 精灵 UI `live/event/chn/2022/0421_elfevent/calendar.xui` 不存在；68/68 个 490025xxx 道具全缺；39 表记 0 | **不适用** | 台湾 38.9.12.0 的 2022-04-21 活动；本版客户端 37.9.13.0 无请求证据、无 UI、无道具。不能只照搬服务端 |
| **精灵宝戒（4181，窗口别名 4179）** | `JewelWorkshop03.cs`、`JewelEnchant03.cs`、`JewelForge03.cs`、`JewelNative03.cs`、`JewelWear03.cs`、`JewelEnchantTable03.Pvf.cs`；根 `GameServer.ElfBonuses.cs` 等 | C681 事件 4179（`PandaMatch.cs:122`）；N1198、N2/N14 战斗/穿戴投影；C4181 为窗口 alias，不是第二套开关 | 无 | **异版专属/不适用** | `jewelcraft.evt` 搜索为 0；2022 elfevent UI 不存在；抽样 490840000、490851475 均缺；39 表记 0 | **不适用** | 台湾的宝戒与 4180/4182/4188 同属 2022 elf 系统；本版无道具/UI |
| **精灵传说·世界树（4182）** | `WorldTreeDisplay.cs`；根 `GameServer.ElfForest.cs`、`WorldTree.Pvf.cs`、`WorldTreeStory.cs`；`ElfActivities.Pvf.cs` | C681 事件 4182（`PandaMatch.cs:119`）；N2163；`RecommendedClear03` 的 tree 计数 | 无 | **异版专属/不适用** | 2022 elfevent UI 不存在；66 个抽样道具中 65 个缺失；`event/7th_aniv_spec.evt`、`event/30secdungeon.evt` 搜索为 0；39 表记 0 | **不适用** | 周年庆世界树/精灵传说整套；本版缺核心道具 |
| **精灵之森大冒险（4188）/周年庆世界树城镇（10003）** | 根 `GameServer.ElfForest.cs`、`WorldTreeStory.cs`、`ElfForest.Pvf.cs`、`WorldTree.Pvf.cs`；`WorldTreeStory.PortalEvent=10003` | 事件 4188/10003；C681/C680 共享；N108 模板无 4188/10003 | 无 | **异版专属/不适用** | 2022 elfevent UI 不存在；10003 道具多缺（490025xxx）；39 表记 0 | **不适用** | 与 4182 同批；周年庆城镇任务 10003 也没有本版资源 |
| **圣域降临（2646）** | 根 `GameServer.Sanctuary.cs`、`Sanctuary.Pvf.cs`；任务 17000–17004；`MayPeriod` 对 2646 特判 | N108 模板未含 2646；C680/C681 共享；115-03 无独立活动号 | 无 | **缺资源/未核** | 39 表记 0 件本版事件道具；`sanctuary` 关键字 PVF 搜索无活动脚本命中（1,124 条均为其它路径）；未找到本版 UI/道具证据 | **低（不建议）** | 台湾 38.9.12.0 的 2022 活动；需客户端反推/补资源 |
| **奇迹缝纫机（427）** | 根 `GameServer.Sewing.cs`、`CharStore.Sewing.cs`、`GameServer.StoryDrops.cs` 等 | 115-03 无独立同号发送；N108 模板无 427 | 无 | **缺资源/未核** | 只有 `ui/avatardismantle/sewingmachine.xui`（装扮分解，不是缝纫机活动）；39 表记 0 件本版事件道具 | **低（不建议）** | 不要和装扮合成/分解混为一谈 |
| **与土罐携手·阿拉德流浪之旅（389，普通 312）** | 根 `GameServer.DanjinJourney.cs`、`JourneyWindow.cs`、`DanjinJourney.Pvf.cs` | N108 模板无 389/312；C680/C681 共享；115-03 C680 已装通用入口 | 无 | **缺资源/需反推** | PVF `journey` 活动文件搜索为 0（6 条其它路径）；39 表仅记 1 件 10314835；未找到 journey 窗口 UI/数据 | **低（不建议先做）** | 312 是 389 的普通任务别名；没有完整资源/入口证据 |
| **土罐的特别袖珍罐商店（615）** | 根 `GameServer.Danjin.cs`、`JarWindow.cs`、`CharStore.JarGuidance.cs` | N108 模板无 615；C680 事件 615 的 `HandleJarShopAsync`；C21 商店 | 无 | **缺资源/需反推** | 39 表记 0 件本版事件道具；PVF `jarshop` 搜索为 0；`danjin` 命中主要是像素勇士的土罐建筑，不是本活动 | **低（不建议）** | 与像素的 `danjin` 命名易混；需要先确认本版 615 道具/窗口是否存在 |
| **土罐的笔记本（2636）** | 根 `DanjinClassic.cs`、`GameServer.DanjinExchange.cs` 等 | N108 模板无 2636；无独立固定发送 | 无 | **缺资源/未核** | 39 表记 0 件本版事件道具；未找到本版笔记本 UI/数据 | **低（不建议）** | 与 615、389 分开核；不要用同号套用 |
| **魂·异界 - 彼方次元（2631）** | 根 `GameServer.NeoGate.cs`、`NeoCareer.cs` 等（台湾 `NeoDimensionCN`） | N108 模板无 2631；本服无 `Neo` 代码 | 无 | **缺资源/未核** | 39 表记 0 件本版事件道具；本次未找到本版入口/道具证据 | **低（不建议）** | Lead 列为开发中/补入，但目前本服无实现、无资源证据 |
| **合金战士初上阵（320）** | 根 `GameServer.AssaultGift.cs` 等 | N108 模板无 320；C680 共享；本服无 320 活动分支 | 无 | **缺资源/未核** | 39 表记 0 件本版事件道具 | **低（不建议）** | 角色资格/礼包/药剂清图；需先找本版资源 |
| **袖珍罐碎片不要扔（台湾 143）** | `BrokenJar.cs`、`BrokenJarDrops03.cs`、`MayProgress.cs`、`MayShops.cs` | C613/C614；C680 事件 615 商店；N538；115-03 C613/C614 已有发送证据，但本服 C614 由 `LocalFissureWatcherModule` 占用 | `LocalFissureWatcherModule`（仅本版 143 裂缝） | **不适用（同号冲突）** | `event/specevent.evt` 存在（1,190B），但本版 143 的活动日历/道具体系是裂缝注视者；39 表记本版 143 有 16 件裂缝事件道具；台湾罐子所需 4900xxxx 道具未见本版证据 | **不适用** | 旧 `39-活动控制与本地证据.tsv` 已明确“和本地裂缝共用 614，禁止按同号移植”。C613 未接可能值得单独核，但不能接成罐子 |

### 1.4 共用组件与 62 个 Activities03 文件归属

| 组件/文件 | 作用 | 本服对应/状态 |
|---|---|---|
| `ActivityControl.cs`、`Activities03/ActivityControl.Calendar03.cs` | 活动总开关/时段、N108 可见活动全集、`ImplementedEventIds`、官方完整记录、N108 附加参数（2520/2484/2370）；别名 2107→368+851、389→312、2347→322、4181→4179 | 本服没有同套 `ActivityControl`；N108 模板 + `LocalServerActivities.Current` + GM 管理表替代；**部分** |
| `Activities03/GameServer.ActivityPulse03.cs` | 上线/进城/切换活动时下发 N108、刷新各活动（PublishFlower/Week/Honey/Song/Forest/Sanctuary/Neo/Pixel/Sky/Knight/Jewel/WorldTree） | 本服只有 C120 三项 N108 + 各模块独立推送；**部分** |
| `Activities03/GameServer.RecommendedClear03.cs`、`RecommendedTasks03.cs`、`CharStore.RecommendedWins03.cs`、`EventCampaign.cs` | 推荐图通关/死亡统一计数，驱动 387/601/2557/2370/2208/4182/389/2615/2520；`EventCampaign` 把主线战斗图、等级段普通图、加速图也纳入推荐 | 本服 `LocalActivityCatalog.Recommended` 只读 PVF `[recommended level]`；`LocalActivityFacts` 只产战令/畅玩探索等事实；**部分，缺通用活动计数和 EventCampaign 扩展** |
| `Activities03/GameServer.RewardMail03.cs` | 活动邮件期限独立判断（`LimitActivityMail03`） | 本服邮箱没有到期机制（见 WeeklyMission/PeriodConnection 文档）；**缺失/部分** |
| `FestivalPlay.Pvf.cs`、`PixelGoods03/…`、`PixelGradesCN.Pvf.cs`、`PixelMonsters.Pvf.cs`、`AirMap.Pvf.cs`、`SideMissions.Pvf.cs`、`ElfDefenseTable.Pvf.cs`、`JewelEnchantTable03.Pvf.cs`、`GoldenDust.Pvf.cs`、`RubyFloor03.Pvf.cs`、`RubyTombs.Pvf.cs` | 台湾把 PVF 数据整表抄入 C#，无运行时 PVF 读取；本服应按本版 PVF 复核，不直接复制数值 | 见各活动行 |
| `Activities03/GameServer.MayProgress.cs`、`MayShops.cs` | 143/2637/2646 的每日/商店共用；601/2557 的商店另有 `SideShops03` | 本服无；因依赖 143/2637/2646 道具缺失，**不适用** |
| `Activities03/GameServer.BrokenJar.cs`、`BrokenJarDrops03.cs` | 143 袖珍罐碎片；C613/C614、N538、掉落 | 本服 C614 用于裂缝；**不适用** |
| `GameServer.Festival*.cs`（根目录） | `FestivalRoutes` 统一分发 C681/C680/C613/C614/C507/C21；`FestivalTime/Week/Items/Receipts/RaidReceipts` 是底账；`FestivalPass`=2520、`FestivalPrivilege`/`PrivilegeRentals`=2483/2484/1632/1633/1769 | 本服对应模块分散在 `LocalFateModule`/`LocalPeriodConnectionModule`/`LocalBattlePassModule`/`LocalPrivilegeModule`/`LocalWeeklyMissionModule`；**部分已实现** |
| 62 个 Activities03 文件归属速查 | `ActivityControl.Calendar03`(共用)；`AirMap`(2557)；`CharStore.RecommendedWins03`(共用)；`CharStore.Ruby03`/`RubyTombs`(红玉)；`ElfDefenseTable`(4180)；`FestivalPlay`(601/2557)；`ActivityPulse03`(共用)；`BrokenJar`/`BrokenJarDrops03`(143)；`EventCampaign`(共用)；`FestivalAirship`(2557)；`FlowerAttendance`(2370)；`GoldenDust`/`GoldenDust.Pvf`(2403)；`HoneyTime`(313)；`Jewel*`×5+`JewelEnchantTable03`(4181)；`Joust*`×4(2365)；`MayProgress`/`MayShops`(143/2637/2646)；`OnlineWelfare03`(2347/322)；`PandaMatch`(2637/4182入口)；`Pixel*`×6+`PixelGoods03/GradesCN/Monsters`(601)；`RecommendedClear/Tasks`(共用)；`RewardMail03`(共用)；`Ruby03`/`RubyChest03`/`RubyMix`/`RubyWindow`(红玉匣)；`SideMissions`/`SideShops03`/`SideMissions.Pvf`(601/2557)；`Sky*`×4(2557)；`SummerJuice03`(322)；`WeekAttendance`(2208)；`WorldTreeDisplay`(4182) | 62 个文件已全部归类，无遗漏 |

## 2. 缺失活动分组

### 2.1 可高优先级实现（本版有客户端请求证据 + PVF 数据/UI/道具，本服完全没接）

1. **2208 累计签到（WeekAttendance）**
   - 客户端：C1107 固定发送 `02A12CDB`、应答 `0001CEAB`；C681 事件 2208；N1084。
   - 本版资源：`chn_totalattendance.evt`、周签到 UI、9 个礼盒全在。
   - 本服：无 2208；现有 387/2586 不可替代。
   - 理由：代码量小、事务模式与 387 类似、推荐图计数已有 `LocalActivityFacts` 基础；**最建议先做**。
2. **313 累积在线得好礼（HoneyTime）**
   - 客户端：C680 事件 313、N1294。
   - 本版资源：`event/honeytime.evt`、honeytime UI、4 个代表道具全在。
   - 本服：无 313；与 387 的 5400 秒周签到不同。
   - 理由：可复用在线计时/上下线结清事务；需注意 `[期限]` 礼盒到期覆盖与 2347/322 旧果汁机隔离。
3. **601 像素勇士大创造（Pixel*）**
   - 客户端：C680/C681 事件 601、C507/C21；共享号已在本版固定发送。
   - 本版资源：3,238 条 PVF 路径、69 XUI、46 件事件道具、完整数据表。
   - 本服：无 Pixel*/SideMissions/SideShops。
   - 理由：资源最完整、内容量最大；实现量也最大，建议在底座与 2208/313 后作为大机制批次。
4. **2557 飞空艇传说（FestivalAirship+Sky*）**
   - 客户端：C680/C681 事件 2557、C507/C21。
   - 本版资源：1,040 条路径、39 XUI、`mission.evt`、25/25 抽样道具全在。
   - 本服：无 2557/Sky*。
   - 理由：与 601 共用 `SideMissions/SideShops/FestivalPlay`，同一批实现可摊薄底座成本；同样是大机制。
5. **368/851/2107 升级加速作战**
   - 客户端：C680 事件 320/368/851/2107；本服无活动层分支。
   - 本版资源：`levelacceleration.etc`、`contents/2021/charactergrowth/*`、`ui/levelacceleration/*`、`event/songofbladespeceventscript.evt`、11 件道具在。
   - 本服：无活动层实现；工作量最大（57 图、角色绑定、任务链、疲劳/药剂/首登礼包）。
   - 理由：用户明确点名的重点；建议放在 2208/313/601/2557 之后，或作为 601/2557 的替代批次。

**共同前置（建议作为第 0 批，不计入上述 5 个活动）**：
- 通用活动可见性：把 601/2557/2208/313/368/851/2107 加入 N108 模板/ActivityPulse，更新 `LocalServerActivities.Current`、`LocalFatePackets.EventVisibility108` 白名单和 `GmNativeGlobal.Activities`；核 C120 三项重发是否会覆盖完整 N108。
- 通用推荐图计数：接入 `RecommendedWins03/RecommendedClear03/RecommendedTasks03` 和 `EventCampaign` 的主线/等级段/加速图扩展，避免 601/2557/2208 各自重复写计数。
- 活动邮件到期与旧道具固定期限策略（`RewardMail03`、`LocalGiftBoxes`/`ResourceExpiration`、2021 旧期限道具）。

### 2.2 需要客户端反推、活动已过期或资源不完整（不建议本轮先做）

| 活动 | 已有证据 | 缺什么 | 结论 |
|---|---|---|---|
| 2370 赛丽亚的花篮 | C1288/C681/C680、N1198、`FlowerJars.Pvf.cs` | 官方 UI、三件花篮道具 490025782–84、奖励道具、39 表 0 | 资源层不支持，先不碰 |
| 2403 黄金之沙 | `chn_harvest2017.evt`、goldendust UI、活动号/计数 | 78/78 核心道具缺失 | 过期旧活动，不碰 |
| 2365 骑士大竞猜 | C1285–1288 本版固定发送、`chn_joust.evt`、6 个 UI、N1232 | 7/7 抽样道具缺失；竞猜/结算道具需恢复 | 有协议但资源不支持；先核是否旧赛季可弃 |
| 2637 熊猫对对胖 | C681 事件 2637、C21 商店、N2166 | 19/19 道具缺失；无熊猫 UI/日历 | 不适用 |
| 2347/322 果汁机 | C680、juice UI、OnlineWelfare/SummerJuice 代码 | 17/17 道具缺失；旧 2018 礼盒 | 过期；不要与 313 混用 |
| 427 奇迹缝纫机 | 只有装扮分解 UI | 39 表 0 件事件道具；无请求/入口证据 | 需客户端反推，不建议 |
| 389/615/2636 土罐系 | 根 Danjin/Journey/JarWindow 代码；`danjin` 多为像素建筑 | 无完整 journey/jar 活动 UI、0–1 件道具、N108 未含 | 需按独立机制反推，不能同号套用 |
| 2646 圣域降临 / 320 合金战士 / 2631 魂·异界 | 根模块存在/台湾代码存在 | 39 表 0 件本版活动道具；无 N108；部分无 UI | 缺资源，不建议 |
| 374 最强大作战（N108 模板有） | `event/properdungeonmissionevent.evt` 存在；GM 管理表有 | 本服未找到业务处理器；无 115-03 独立同号发送 | 单独立项，不混入本批 |

### 2.3 异版专属/不适用

- **4180 精灵战歌、4181 精灵宝戒（4179 别名）、4182 精灵传说·世界树、4188 精灵之森大冒险、10003 周年庆世界树**：来自台湾 38.9.12.0 的 2022-04-21 精灵系统；本版 37.9.13.0 无 `live/event/chn/2022/0421_elfevent/` UI、无 `elventowerdefense.evt`/`jewelcraft.evt`、`490025xxx` 系列道具几乎全缺；C1953–1955 在 115-03 仅为“参考/旧表、未见固定发送”。**仅适合在拥有 2022 客户端资源的新分支做，不适合本版 S9A1。**
- **台湾 143 袖珍罐碎片不要扔**：本版 143 已被“裂缝注视者快车道”占用；C614 由 `LocalFissureWatcherModule` 处理，旧文档明确“禁止按同号移植”。BrokenJar 不适用于本版。
- **C1285–C1288 与 2365**：虽为本版固定发送，但资源缺；在恢复竞猜道具之前不按“有请求号就做”处理。
- 台湾 `ActivityControl` 默认 24 项及补缺清单中的 `427/389/601/615/2107/2208/2347/2365/2370/2403/2483/2484/2535/2552/2557/2615/2636/4171/4180/4181/4182/4188/313` 等：本报告已逐项落表；其中 **601/2557/2208/313** 是本版可落地的缺口，**4180/4181/4182/4188** 是异版，**2483/2484/2535/2552/2615/4171** 本服已有。

## 3. 推荐下一批 3–5 个

按“先小闭环、再大机制、共同底座先行”排序：

1. **通用活动底座**（非独立活动，随第一批做）
   - 内容：N108/ActivityPulse 活动号下发（含 `ActivityControl` 的官方完整记录与 2484/2370/2520 附加参数）、`RecommendedClear03/RecommendedTasks03` 通用计数、`EventCampaign` 主线/等级段/加速图推荐判定、活动邮件期限。
   - 理由：2208/601/2557 都依赖“让客户端看到活动号”和“推荐图计数”，否则服务端写了也没有入口/进度。现有 `LocalFatePackets.EventVisibility108` 只允许 3 个号，`LocalServerActivities.Current` 只有 3 项，必须先扩。
2. **2208 累计签到**
   - 理由：客户端 C1107/C681 事件 2208/N1084 明确；9 个道具、`chn_totalattendance.evt`、两套签到 UI 全在本版；约 170 行服务端逻辑；可直接复用 387 的签到/周界/领奖事务和 `LocalActivityFacts` 的推荐通关计数。是 C1769 后最可能“顺手实现”的一个。
3. **313 累积在线得好礼**
   - 理由：C680 事件 313 与 N1294 明确；items/UI/evt 全在；仅需在线秒数、每日 120 分钟、5 日周期和邮件/领奖事务；可用 387 的上下线结清实现。注意与 2347/322 旧果汁机隔离，且 490021322 等是 `[期限]` 道具。
4. **601 像素勇士大创造**
   - 理由：本版资源最完整（3,238 路径、69 XUI、46 件道具），事件 601 当前完全没有；内容量最大、用户感知强。实现量大，建议在底座 + 2208/313 稳定后单独成批；与 2557 共用 SideMissions/SideShops/FestivalPlay。
5. **2557 飞空艇传说**
   - 理由：本版资源完整（1,040 路径、39 XUI、25/25 抽样道具），事件 2557 当前完全没有；与 601 共用数据/任务/商店底座，适合与 601 同一大批次或紧随其后。

**候补**：**368/851/2107 升级加速作战**。资源/道具存在且是重点，但涉及 57 个加速图、活动角色绑定、任务链、疲劳/药剂/首登礼包，工作量大于 2208/313；建议在 601/2557 之后或用户明确优先练级活动时再排。
**不做**：红玉/古墓（已有）、4171、2520、2615、2483/2484+C1632/33/1769、387、2586、143 裂缝、2535、2552、2554、4170、2585、2602、2531；4180/4181/4182/4188/10003、143 罐子、2365、2403、2370、2637、2347/322、427、389/615/2636、320/2646/2631、374。

## 4. 证据与未验证项

### 4.1 台湾源码与分发证据

- `DNF100CN-Perfect` `origin/main` = `008545f026744185e0f70a173646c5207199045d`；`git ls-tree` 确认 `Activities03` 恰 62 个文件，全部通过 `git show origin/main:` 读取。
- `ActivityControl.cs` 默认活动清单（构造器）与 `ImplementedEventIds`（39 个号）已逐项核对；与本报告表 1 对齐。`ImplementedEventIds` 含 `143,312,313,320,322,368,389,414,427,462,482,601,615,851,2107,2208,2347,2365,2370,2403,2449,2483,2484,2520,2535,2552,2557,2615,2631,2636,2637,2646,4171,4179,4180,4181,4182,4188,10003`。
- 典藏 1.3 ZIP 公共路径包含同套 62 个 `Activities03` 文件与根 `GameServer.Festival*.cs`；115/精灵不含该套。结论：`Activities03` 活动套件是台湾/典藏 1.3 体系，不是 115 自修或精灵通用件。
- 62 个文件归属见 1.4；`Pvf.cs` 都是硬编码数据表（未发现 `Activities03` 运行时读取 PVF 的代码），所以“资源是否存在”必须按本版客户端 PVF 单独查，不能因台湾源码能编译就判定本版可跑。

### 4.2 客户端请求/115-03 证据（节选）

| 请求/事件 | 本版发送 RVA（115-03） | 本版应答注册 RVA | 115-03 当前组装 | 本报告用途 |
|---|---|---|---|---|
| C681（活动事件通用） | 大量（表 1342 行），首项 `001DFD5C`、末项 `04CED50B` 等 | `033AF442` | 已接 / `LocalFateModule.Handler` | 601/2557/2208/4182 等事件主入口；本服目前只在其内部接 4171 |
| C680（活动窗口/领奖通用） | 大量，首项 `001C5F44`、末项 `05064A59` 等 | `037BDBD2` | 已接 / `LocalPeriodConnectionModule.Handler` | 313/2557/601 等窗口；本服目前只接 387 |
| C507（使用物品/动作） | 28 处，如 `03131005`、`03A13AD2` | `0003320F` | 已接 / `LocalCommunicatorModule.Handler` | 航空补给、像素/飞空艇道具、宝戒等 |
| C21（商店购买） | `04ABB326`、`04ABB469`、`04ABB5CC`、`04ABB69C` | `033E946A` | 已接 / `LocalCommerceModule.Handler` | 601/2557/2365/2637 商店 |
| C613 | `030BAC59` | `030B6CAF` | 未接 | 143 罐子（台湾）；本版 143 为裂缝 |
| C614 | `00597329`、`007D0B22`、`0095E3AB`、`00B5E386`、`0128CF13`、`02144003`、`02144025`、`02144040`、`030BCDC3` | `030B6C93` | 已接 / `LocalFissureWatcherModule.ClaimHandler` | 本版裂缝，非罐子 |
| C1107 | `02A12CDB` | `0001CEAB` | 未接 | 2208 累计签到 |
| C1285/C1286/C1287/C1288 | `01F0F145`/`02007EF4`/`02007E5F`/`01FF5CFB` | `01F0F038`/`01F0F054`/`01F0F070`/`0001159F` | 未接 | 2365 骑士窗口；资源缺 |
| C1632/C1633/C1769 | `0141E94B`/`0141E9CD`、`039805FE`、`00F76E3A` | `0141E437`、`0141E453`、`00F7453F` | 已接 C1632/1633；C1769 本轮已另派实现 | 2483/2484 礼遇/租赁 |
| C1953/C1954/C1955 | 无本版固定发送；115-03 仅 `[参考1953/1954/1955]`，标“仅参考或旧表/未见固定发送” | — | 未见固定发送 | 4180 精灵战歌无本版请求证据 |

注：115-03 的 C1285–C1288 台湾列指向 `GameServer.cs:2965–2968` 的通用 `HandleJourney/HandleJarShop/HandleAssaultGift` 分支，不等于业务归属；台湾实际在 `FlowerAttendance.cs:171-184` 的 `HandleEvent03` 中把它们交给 `HandleKnight03Async`（`JoustWindow03.cs:252`），C1288 才另分给花篮。读表时不能按“参考方法定位”的通用行误判。

### 4.3 PVF 资源与道具实测

方法：`PvfResourceProvider`（`Serve100.Infrastructure.Resources`）加载 `Server/Data/Pvf/Script.pvf`；`ReadCommerceIndex("stackable"/"equipment")` 查道具；`Probe` 查确切路径；`NativePvf100.PvfArchive.Open(...).FindFuzzy` 全路径搜索（2,524,461 条）。未修改 PVF。

**资源存在（可落地）**

- 2557：`live/event/chn/2021/0617_flyingshipstory/{mission.evt,item.evt,map/map_01..30.evt,objectmaps.lst}` 存在；39 个 UI；25/25 抽样道具在 `stackable`（490022037、490022061、490022553、490022554 等）。采样道具 `[expiration date]` 为 `2021-08-05 06:00:00` 左右。
- 601：`event/chn_event/210311_bitandfigther/{bitandfightereventinfo.evt,itemscript.lst,expedition/*,item/equipment/*,item/material/*}`、`event/bitandfigther/*` 存在；69 个 2020/2021 版 `bitandfighter` UI；`490020712/713/714/721` 在 `stackable`；39 表记 46 件本服事件道具。采样 `490020712` 固定期限 `2021-04-22 06:00:00`。
- 2208：`event/chn_event/chn_totalattendance.evt` 存在；`ui/event/20200723_weeklyattendance/main.xui`、`ui/event/weeklyattendanceevent/weeklyattendanceevent.xui`、`eventtotalattendancecheckwindow.xui` 存在；9/9 道具在 `stackable`（490022652–58、490022661/662）；采样 490022652/662 固定期限 `2021-08-05 06:00:00`。
- 313：`event/honeytime.evt` 存在（390B）；`ui/event/dfo/2021/0223/honeytime/honeytime.xui` 存在；490021322/324/625/775 在索引；采样 490021322 为 `[期限]`，固定期限 `2021-05-20 06:00:00`。
- 368/851/2107：`etc/levelacceleration/levelacceleration.etc`、`ui/levelacceleration/*`、`contents/2021/charactergrowth/etc/characgrowtheventdungeon.etc`、`event/songofbladespeceventscript.evt` 存在；39 表记 11 件事件道具。
- 已实现：`etc/curseofbloodyfruit/curseofbloodyfruitparameter.etc`、`dungeon/kcontents3/curseofbloodyfruit/curseofbloodyfruit_01f..60f.dgn`（60 个）；红玉六箱 10312271–74、10319994、10319996 在索引；`etc/chn_privilegeservice.etc` 存在。

**资源/道具不足（不适用/过期）**

- 4180：`elventowerdefense.evt` 全路径搜索 0；`live/event/chn/2022/0421_elfevent/calendar.xui` 不存在；68/68 个 490025/490026 系列抽样道具全缺。
- 4181：`jewelcraft.evt` 搜索 0；2022 elfevent UI 不存在；490840000、490851475 缺。
- 4182：抽样 66 个道具中 65 个缺；4188/10003 相关的 490025xxx 训练/奖励道具同样缺；`7th_aniv_spec.evt`、`30secdungeon.evt` 搜索 0；2022 elfevent UI 不存在。
- 2403：`event/chn_event/chn_harvest2017.evt` 与 2018 goldendust UI 在，但 78/78 个 490009xxx 道具缺。
- 2365：`event/chn_event/chn_joust.evt`（4,150B）+ 6 个 2016 joust UI 在，但 7/7 抽样道具缺。
- 2637：19/19 个 490026xxx 道具缺；只找到 2019 换脸日历和通用 `ui/event/chn_pairpuzzle/pairpuzzle.xui`，未见 2637 活动窗口。
- 2370：官方 UI `flowerbasketofseriacalendar.xui` 不存在；490025782–84 花篮道具全缺。
- 2347/322：juice 2020 UI 在，但 17/17 个 490008xxx 道具缺。
- 427：仅 `ui/avatardismantle/sewingmachine.xui`（装扮分解），39 表 0 件事件道具。
- 389/615/2636：`journey`/`jarshop` 活动文件搜索为 0；`danjin` 命中多为像素勇士的土罐建筑；39 表仅 389 记 1 件、其余 0。

### 4.4 未验证项/边界

1. **“客户端会发送”的边界**：C680/C681/C507/C21/C1107/C1285–1288/C1632/33/1769/C1877/C1917 等共享请求号是本版固定发送或 115-03 有据；但**事件号 601/2557/2208/313 未出现在本版登录 N108 模板**，本报告只证明了 PVF 资源/道具存在、共享请求号存在，未证明“仅新增 N108 行后客户端一定发出 601/2557/2208/313 的 C681/C680 动作”。必须实机验证。
2. 未逐个重构/反编译客户端 37.9.13.0 对 601/2557/2208/313 的事件处理器；PVF 的 UI/数据/道具存在不等于客户端二进制一定启用。台湾 38.9.12.0 源码里的 `C1953–1955` 在新版客户端才有发送，正是“源码有≠本版客户端支持”的反例。
3. **道具期限**：601/2557/2208/313 的采样道具 `[expiration date]` 都在 2021 年。本服已有 `ResourceExpiration`、`LocalGiftBoxes` 的旧期限清理/覆盖（如 `LocalGiftBoxes.cs:261`、`LocalGiftSpecialRewards.cs:19-21`、`PeriodConnection.md`、`Commerce-02.md`），但本次没有逐项验证这些 4900xxxx 道具应映射到 2038、无限期还是保留原期限；实现前必须定规则并验证。
4. **未跑客户端/服务端实测**：本报告全部为静态读取和 PVF 查询；没有启动游戏、没有发送/接收封包、没有改代码/测试/部署。红玉、2520 等既有实现的“客户端 UI 未验收”沿用原文档。
5. **未逐文件 diff 典藏 1.3**：只确认文件存在与路径对应；未对 62 个文件做逐行比对。典藏 1.3 中 `Activities03` 与台湾 origin/main 的差异未量化。
6. **115 自修版**：只按文件名/115-03/05/06/11 表使用；未把所有 115 源码包内活动事件与 `Activities03` 做逐类映射。115 与台湾的 `C1107/C1285–1288/C1632/33/1769` 交叉关系以 115-03 表为准。
7. **C120 三事件 N108 重发**：`LocalFateModule.cs:318-327` 的路径是否会覆盖首登完整 N108，本次未实测；新增活动前建议先用抓包/日志确认。`LocalServerActivities.Current` 与 `EventVisibility108` 的白名单都需同步扩展。
8. **事件过期判定**：台湾用 GM 开关/时段，本版 PVF 活动脚本含 2016–2022 日期；本报告没有把“文件存在”当作“当前自然开放”。所有旧活动（601/2557/2208/313 等）能否以当前日期开放，取决于本服活动开关策略和道具期限处理，需单独验证。
9. **商店/任务/排行榜等外围**：601/2557 的 C21 商店（SideShops03）、任务（SideMissions/2615 的每周任务）、排行/成就未逐项核；实现时需按本版 PVF 复核商品、限购和奖励。
10. **`C1953–C1955` 在 115-03 仅参考行**：这不等于 115 自修版完全不支持精灵战歌，只是本版客户端 37.9.13.0 没有该固定发送；因此本版不按 4180 可实现处理。

## 5. 附：N108 登录模板解码（本版客户端 37.9.13.0）

`Server/src/Serve100.Protocol/Native/NativeFinishedTemplates.cs:12` 的 `AfterSelect` 108 报文（1,688B）由 `NativeEventListTemplate` 解析：

- 活动行 20 个：`143, 266, 374, 414, 462, 482, 2395, 2449, 2514, 2520, 2531, 2535, 2554, 2563, 2583, 2585, 2602, 2615, 4170, 4171`。
- 附加项：`2363, 2520`。
- 本服在 `NativeFinishedModule.cs:221` 只条件删除 `2531`、追加 `2378`；其余保持模板。`LocalFateModule` 的 C120 重发只允许 `4171/2520/2554`（见 0.2）。

由此可解释：本版客户端**首登本来就可以看到** 143、2535、2585、2602、4170、2520、2615 等，且本服多数已接；而 601、2557、2208、313、368/851/2107 不在模板中，必须新增活动行/完整记录后再验证客户端入口。N108 模板的 374/2583/2395/2563/2363 等本报告未全部找到业务处理器，属模板残留/常驻标记，另行单列，不与本次活动清单混算。

---

**报告结论重述**：本版 S9A1 最值得先补的是 **2208 累计签到 → 313 累积在线得好礼 → 601 像素勇士大创造 → 2557 飞空艇传说**，前置是 **N108/ActivityPulse 活动下发 + 通用推荐图计数（RecommendedClear/Tasks/EventCampaign）**；**368/851/2107 升级加速作战** 资源在场但工作量大，作为后续候补。4180/4181/4182/4188/10003、2365、2403、2370、2637、2347/322 等不应按台湾同号直接移植；红玉/古墓、4171、2520、2615、2483/2484+C1632/33/1769、387、2586、2535、2552 等本服已有，不重复推荐。
