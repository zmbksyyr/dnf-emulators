# 四大攻坚战协议对照

对照《组队和团本联机源码》的 `work/multiplayer-runtime/` 与《100HY-S9A1 联机合并版》的 `Multiplayer/work/multiplayer-runtime/`。按相对路径逐文件比对 SHA-256，两边各有 162 个 C# 文件，内容全部相同。其中 `Raids/*.cs` 57 个、`Town*Raid*.cs` 7 个。两个包只算一份源码证据。

C 表示客户端请求，N 表示服务端通知。状态按 S9A1 实际处理范围判定。「已接」限表中指定模式，「部分」列出可用分支，「仍缺」表示尚未接通对应业务。

| 范围 | 状态 | 核心消息 | 本服行为与缺口 | 源码索引 |
|---|---|---|---|---|
| 单人建团与退团 | 已接 | C656、C1353、C650、C658、C657，N578、N585、N581、N574 | 超时空漩涡 45、普雷 50、希洛克 67/68、奥兹玛 76/78 支持建团、查队、入场资格、开战及离队。队号绑定当前选角。 | [LocalRaidModule](../../Server/src/Serve100.Host/LocalRaidModule.cs)、[LocalRaid](../../Server/src/Serve100.Game/LocalRaid.cs) |
| 招募与重连 | 部分 | C825 → N743，C814 → N745，C659/661/662，C660 与 N823/2034 | 普通 45/50/67/76 支持跨账号申请与撤回、邀请与审批、候补名单、分队和转让。按账号与角色保留 300 秒，重启后失效。 | [招募](../../Server/src/Serve100.Host/LocalRaidModule.Recruitment.cs)、[队籍](../../Server/src/Serve100.Host/LocalRaidModule.Directory.cs) |
| 多人开战与共享通关 | 部分 | C650/658、N585/581/574 | 先核实全员资格，再用一次 SQLite 事务扣票。按本次攻坚及通关记录分发各角色奖励。同一小队两人以上在线时一起进图（见[模块](../Modules/Entry-02.md#半团本与团本多人)），未双机实测。 | [开战与进度](../../Server/src/Serve100.Host/LocalRaidModule.Team.cs)、[扣票与竞拍结算](../../Server/src/Serve100.Infrastructure/Storage/SqliteStateStore.Raid.cs) |
| 希洛克普通、困难单人推进与引导 | 已接 | C15/16/37/45、C40/35，N570/571/572/574/584/1330 | 入口 190，普通逐门推进，引导走类型 0，首图 100000387。两阶段各 2400 秒，阵亡 20 秒后返回等待区。C656 的选项 1 为困难，地图 100000343–100000372 与 100000374，专用门票 490018323，每周通关 1 次并占用普通次数。小队与多人同步仍缺。 | [LocalSirocoRun](../../Server/src/Serve100.Game/LocalSirocoRun.cs)、[战况板](../../Server/src/Serve100.Protocol/LocalRaidPackets.Siroco.cs) |
| 希洛克真理之棺 | 部分 | C654 → N570，C39 | 普通 100000269–100000271、困难 100000367–100000369 对应符号 227–229，引导 100000411 对应 227。无贡献的控制怪移除需等累计伤害达 10000。未做跨队共享伤害和多轮形态轮换。 | [LocalSirocoDamage](../../Server/src/Serve100.Game/LocalSirocoDamage.cs)、`SiroccoFinalBattle100` |
| 奥兹玛普通与引导 | 部分 | C15/16/37/45、C39/40/42、C1898，N570/571/572/583/584/2066 | 入口 196。已有两阶段路线、普通王座切支图与阶段邮件。CH78 支持 C1898 上报剩余理智、N2066 更新、手动回营后 20 秒恢复期及超时邮件退票。理智耗尽、多人共享血量与小队模式仍待补齐。 | [LocalOzmaRun](../../Server/src/Serve100.Game/LocalOzmaRun.cs)、[战况板](../../Server/src/Serve100.Protocol/LocalRaidPackets.Progress.cs) |
| 战况指令与分队显示 | 部分 | C1634 → N1786，N571/621 | 团长标记、队员位置变更、小队复活币次数和归队重建。N573 单图增量待核。 | [战况广播](../../Server/src/Serve100.Host/LocalRaidModule.Board.cs) |
| 阶段演出与翻牌 | 部分 | C651、N586/587/588、N574 | C35 回营后按已经提交的邮件和通关回执展示，跳过和完成不会重复发奖。独立货币牌、超时演出仍待核。 | [翻牌](../../Server/src/Serve100.Host/LocalRaidCardsModule.cs) |
| 奥兹玛竞拍 | 部分 | C1901、N2067/2068/2069 | 普通混沌 1 至 3 级，按 PVF 抽拍品。采用 3060 示例的 10% 费率。当前收盘统一扣款、发货及分红，与出价时托管有差异。结算时有参拍成员离线则该拍品无法成交。 | [竞拍](../../Server/src/Serve100.Host/LocalRaidAuctionModule.cs)、[拍品](../../Server/src/Serve100.Infrastructure/Resources/LocalDungeonCatalog.RaidAuction.cs) |
| 普雷·伊希斯 | 部分 | C35/36、C15/16、N570/572/574/583/584 | 频道 50、团本类型 3。准备期登船、引导上翼到站进图、普通航线分配、圣地转二阶段、飞船血量和巢穴通关。普通模式按已开放地图选图。跨队巢穴贡献和原生翻牌待补。 | [引导入场](../../Server/src/Serve100.Host/LocalRaidModule.ClassicMotion.cs)、[战况](../../Server/src/Serve100.Protocol/LocalRaidPackets.Classic.cs) |
| 超时空漩涡 | 部分 | C35/36、C15/16、C1546、N1511–1518、N584 | 频道 45、团本类型 2。引导分两条路线，普通有三路推进、基地失守、兵营恢复及黑白双界。按单队先后攻下两界处理，跨队同步、原生随机翻牌待补。 | [战场](../../Server/src/Serve100.Game/LocalClassicRaidRun.cs)、[行星](../../Server/src/Serve100.Game/LocalFiendPlanet.cs) |
| 四团本专用药剂 | 部分 | C44、N14（重放 N13） | 已按道具和地下城编号限制使用、扣除库存。普雷和漩涡分别按各自的地图名单检查。 | [LocalRaidPotions](../../Server/src/Serve100.Game/LocalRaidPotions.cs)、[LocalPotionModule](../../Server/src/Serve100.Host/LocalPotionModule.cs) |

## 验证范围

12 月 21 日，成品服 CH78 在未开免费入场时实测到第三房，整场超时并收到退票邮件。扣票时点、回营包序、理智值和未验证的多人流程见[团本交接](团本分析/20261221-团本交接.md)。

12 月 21 日，在成品服 1.20 自带 GM 控制台的“攻坚与周常”页面核实了 N1434 与持久化计数共用数据。希洛克、奥兹玛分别按角色每日通关 1 次、每周 2 次，日界为北京时间 06:00，周界为周四 06:00。希洛克困难另列 1 次。该页面没有给出 N1434 非零计数的字节位置。100 版模板只确认了团本类型 2、3、6、7，不能用 115 版的字段偏移代替本版实测。

联机协议按 3060 源码对照。双账号流程见 [RaidDirectoryTests](../../Server/tests/Serve100.Tests/RaidDirectoryTests.cs)，翻牌与竞拍见 [RaidCardTests](../../Server/tests/Serve100.Tests/RaidCardTests.cs) 和 [RaidAuctionTests](../../Server/tests/Serve100.Tests/RaidAuctionTests.cs)。这些用例验证本端行为，不能证明成品服逐字节相同。

12 月 18 日的成品服交接记录覆盖奥兹玛和希洛克引导首图。普雷和漩涡停在前置任务提示，频道与消息编号取自联机源码。希洛克后续路线依据本版 `etc/raid/siroco/siroco.etc` 和符号表。

[希洛克两阶段测试](../../Server/tests/Serve100.Tests/LocalDungeonSettlementTests.SirocoRaid.cs) 用真实 PVF 与 SQLite 验证普通 18 次、引导 9 次地下城清除，包含回滚、重放和冷启动读取。[频道 68 回环 TCP 测试](../../Server/tests/Serve100.Tests/LocalEntryTests.Siroco.cs) 覆盖首图、转房、阵亡返回和退团。[协议用例](../../Server/tests/Serve100.Tests/SirocoPacketTests.cs) 覆盖包序和伤害字段。尚未验证客户端完整通关及演出。
