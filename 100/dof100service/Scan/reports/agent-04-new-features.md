# agent-04 新功能发现（shard-07 / shard-08）

- 任务：`task-4`；日期：2026-12-15；来源：仅静态阅读源码，未实抓/未运行服务。
- 说明：本文件记录**总账中缺少主键或缺少明确归属**的功能，供集成者汇总到 `Scan/new-features-inbox.csv`。shard CSV 中标记为 `新增-待归类` 的 10 个键（`cinematic`、`awakeningcn115`、`combat`、`auctionhouse`、`awakeningdialogue`、`bladesong`、`cosmofiendwar`、`miang`、`raidinvite`、`worldtreestory`）**已在总账中**，属于跨版本新增候选，不重复写入本节；它们已在 `agent-04.md` §4.4 列出。

## 1. 总账缺失主键 / 归属不完整

| # | 建议功能键 | 来源/依据 | 代表文件/类 | 可能 opcode | 生产验证 | 建议归并到 | 备注 |
|---|---|---|---|---|---|---|---|
| 1 | `characterclone`（角色克隆/GM clone） | refServer100 存在完整角色克隆事务：`GameHandler.Admin.cs:101,203-219` 的 `/local/gm/clone` 端点与 `CharacterService.RekeyClonePets`；总账目前只有 `admin`（Handler）与 `clonepetidentity`（Other，shard-08），没有“角色克隆”主键 | `devtools-x/ref/Server100/Server/Serve100/Network/Handlers/GameHandler.Admin.cs`；`devtools-x/ref/Server100/Server/Serve100/Game/Characters/CharacterService.ClonePetIdentity.cs` | 非客户端 opcode：管理端 HTTP `/local/gm/clone`（GM/管理通道），不是游戏 C2S 包 | 未观察（静态） | 新增 `characterclone`（Handler/Service）；或作为 `admin` 的正式子功能登记 | 克隆事务会重建宠物 `CreatureKey` 并重写宠物背包/装备/状态；`clonepetidentity` 已按 `admin` 归并。S9A1 未发现 clone 端点/命令（检索 `Serve100.Host`/`Serve100.Game` 无 `CloneCharacter`/`RekeyClone`）。 |
| 2 | `clientbackgroundreport`（后台无回包上报/心跳族） | refServer100 `GameHandler.cs:779-783` 将 `1928/1270/1930/217` 列为后台无本地回复上报（注释：1270 CHECK_USER_CONNECTION、1928 ANTIBOT、1930 DPROTO_CALLBACK）；S9A1 由 `GoldenReplay.cs:9,18` 以心跳集合处理 `1270/1928/1930/1715`，`LocalFateRules.AuxiliaryReportOpcodes` 含 `1930/1929`；总账无该组主键（`background*` 键指启动器后台兼容，不是该上报族） | `devtools-x/ref/Server100/Server/Serve100/Network/Handlers/GameHandler.cs`；`S9A1/Server/src/Serve100.Host/GoldenReplay.cs`；`S9A1/Server/src/Serve100.Game/LocalFateRules.cs` | 客户端上报 opcode：`1270`、`1928`、`1930`（S9A1 心跳/辅助报告）；`217` 跨版本冲突（S9A1=`全修`，refServer100=后台上报无响应） | 未观察（静态）；S9A1 心跳由连接层处理，非业务功能 | 新增 `clientbackgroundreport`（或 `heartbeat`）；`217` 单独按 `equipmentrepair` 全修处理并在总账备注冲突 | 该族多数无回包，不能以“收到同 opcode 回包”判成功；建议只做接收/不断线/日志观测。`217` 的语义冲突需实抓确认（见 `agent-04.md` §4.2）。 |

## 2. 总账已有键但建议补充/拆分（不新增主键）

| 现有键 | 建议 | 依据 |
|---|---|---|
| `admin` | 补充“角色克隆 `/local/gm/clone`”子功能说明 | refServer100 `GameHandler.Admin.cs:101,203-219`；`clonepetidentity` 已指向 `admin` |
| `dungeonsettlement` | 补充 refServer100 `1/1426` 卡牌动画跳过上报（无 ACK，仅记录）的跨版本差异 | `GameHandler.ClientEvents.cs:8-23`；`GameHandler.cs:777`；S9A1 无 1426 路由，71/72/117 已覆盖卡牌流程；见 shard-08 `clientevent` |
| `equipmentrepair` / `commerce` | 记录 `217` 的跨版本差异：S9A1 `217`=全修（`LocalEquipmentRepairPackets.ReadAll`），refServer100 `217`=后台上报无响应 | `S9A1/.../LocalCommerceModule.cs:73,90`；`ref/.../GameHandler.cs:779-783` |
| `commerce` | 补充 `1/707` 购买次数在 S9A1 未定位到独立路由的事实；`shop` 归并到 commerce 时区分 115CN CMD21 24B 买入布局 | `LocalCommerceModule.cs:73`；`115CN/.../ShopPacketsCn115.cs:5-14`；`ref/.../GameHandler.cs:764-773` |
| `communicator` / `avatarconversion` / `questticket` / `level100capsule` / `fatigueitem` / `auraskin` | 在总账备注“共用 `1/507`，按 Action 分发（239/65/任务券动作/193/58/230）”，避免把 507 当单一功能 | `Program.cs:351-364`；`LocalQuestTicketModule.cs:30`；`LocalLevel100CapsuleModule.cs:20`；`LocalFatigueItemModule.cs:22`；`LocalAuraSkinModule.cs:27`；`LocalAvatarConversionModule.cs:27`；`LocalCommunicatorPackets.cs:10-11` |
| `revival` / `death` / `playerdeath` | 合并 `playerdeath` 到 `death`，并在 `death` 备注“死亡 10 秒回城时钟；`revival` 承载 40/41/42/132” | `ref/.../GameHandler.PlayerDeath.cs`；`S9A1/.../LocalDeathLifecycle.cs`；`S9A1/.../LocalRevivalModule.cs`；`Docs/Modules/Revival.md` |

## 3. 本轮未发现的其他新增主键

除上表第 1、2 项外，shard-07/08 其余键在总账中均有对应条目；`VerificationTail`（`verificationtail`）、`LocalCommonInventoryPackets`（`commoninventory`）、`LocalGmWallet`（`gmwallet`）、`LocalRubyCurse`（`rubycurse`）等均已有键。若后续实抓发现 refServer100/精灵之诗 的 GM 管理端点（角色克隆、离线发放等）不止克隆一项，建议在 `admin` 下统一登记，不再逐个新建主键。
