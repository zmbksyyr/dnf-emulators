# 悲叹之塔

接入亡者峡谷 `worldmap100` 的悲叹之塔入口 `5115`：服务端从只读 `etc/towerofgrief.etc` 准备全部 100 层（`5115`～`5214`）。每层是 `Dungeon/Towers/Grief/` 下的单房 DGN，地图由 `TowerOfGrief_*` 地图资源的 `[dungeon]` 字段反向绑定为 `100247`～`100346`；DGN 自身不写 `[map specification]`。房间唯一 Boss 来自地图的 `[ai character]` 行（首层模板 470，类别 3，等级 90），普通 `[monster]` 行为空。实测只读资源中 100 层均为最低 90 级、90 基准等级、单人、无疲劳、金币上限 0，每层 `[required item]` 均为 `10161065 1 1` 与 `4473 1 1`，清层奖励表覆盖 1～49 普通、50 特殊、51～99 普通、100 特殊。

## 入场与层数

- 只有 `worldmap100` 的 `5115` 是城镇选择器权限；角色需已完成初始化且等级不低于 90，`C16` 仅接受难度 0、无挑战阶段。塔类加入 `PartyUnsupported`，组队不能绕过单人限制。
- 请求中的 `5115` 只代表塔入口，不是本次实际层。服务端以当前角色的永久收据计算已通关层数：没有通关时进入 `5115`（第 1 层）；通关第 1 层后再次从塔图用同一 `C16` 请求进入，会解析到 `5116`（第 2 层），依此类推；第 100 层已通关后拒绝新入场。每层实际层号与映射后的 dungeon 都写入 `grief-entry` 收据，`RequestedDungeon` 与 `Dungeon` 分开保留。
- 入场、邀请函扣除、`grief-entry` 收据、角色 revision 和新 run 同次 prepared 资产事务提交；Loading 重放核对同一入场收据，不重复扣券或重复写收据。不同于普通副本，塔的入场零疲劳，不读也不扣疲劳。

## 每日次数与邀请函

- 每日次数按 `LocalOculusEntryRules.Periods(now).Day`（本服 UTC+8 六点换日）统计；历史永久收据在时钟回退时取已记录的最大日期，不退日。
- 每角色当天前两次入场免费；从第三次起，每层按原生 `[required item]` 顺序寻找 mode 1 邀请函：`10161065` 或 `4473`，每次消耗 1 个。只从背包位置 0 选未锁定、未过期且数量足够的堆叠，扣除实例与数量随入场同次提交。缺少任一可用邀请函时入场拒绝，不写收据、不改变角色或资产 revision。
- `[account enterable max count]`（1）和 `[adventure group add enterable count]` 目前只校验资源字段存在，不参与计数；这与参考实现的入场判定一致，是否还有本版客户端侧的账号/冒险团次数限制尚未确认。

## 清层、死亡与回城

- C16 成功后沿用现有 `S1/16`、`S0/5`、C37/C39/C123/C42 等通用副本链。地图生成的 AIC Boss 参与通用房间清场和 `DungeonCleared` 判定；塔的怪物经验、普通掉落、清物掉落与清场奖励均被禁用。
- 房间的最后一个阻塞怪死亡使 `DungeonCleared` 为真时，除该次 `dungeon-death` 收据外，同次事务写入 `grief-clear:{run}` 收据，引用入场收据、实际层/ dungeon 和终端 Boss 死亡收据。重放不重复写；收据内容或关联被改动时，已通关层数读取直接失败，不推进到下一层。
- 玩家死亡继续走通用自身死亡合同与死亡收据。参考规则禁止塔内使用复活币，本服对 `LocalCoinRevivalCommand` 返回 `Rejected` 且不扣币；超时回城与 `C42` 回城仍走通用 `LocalDungeonReturnCommand` 事务。复活币禁止是 115 参考规则，100cn 抓包未覆盖复活币按键，客户端提示文案未验证。
- 层内倒计时由客户端本地推进（成品服抓包只观察到 `S0/103` 值递减），服务端没有另发计时包或从地图编号猜时限；失败/超时结算没有接入。

## 未实现与待证

- **清层后的结算、结果板与奖励尚未接入。** 100cn 没有成功清层抓包，无法确认本版 Grief 的结算通知、用时/层数/奖励字段或调用顺序。当前对悲叹之塔 run 的 `C117`/`C46`/`C69`/`C70`/`C71`/`C72` 等结算回调在进入结算前统一返回 `Rejected`，不创建 `dungeon-settlement:` 收据、不发给任何奖励、不打开翻牌。清层收据和层数进度仍保留；玩家可用通用回城返回城镇，再从塔图进入下一层。客户端清层后是否会自动发 `C42` 或重新进入请求、是否能显示下一层，**必须由游戏内验收**。
- `etc/itemdropinfo_togclearreward.etc` 的奖励表名与区间已冻结在校验后的目录字段，但奖励抽样/邮件/入包均未实现。115 中的 N1291/N1255 等字段未移植，也未猜测 100cn opcode。
- 亡者峡谷其余塔（冥灵之塔 `100002473`、眩惑之塔 `7601`、灵魂之冢 `337`、无尽的祭坛 `11006/11007`）本轮未接入：`worldmap100` 中存在对应行，但目录、层/波次、计时和奖励规则没有可确认的最小实现，不改动。

## 证据与验证

- 100cn 成品服抓包证实：`C1/16@285`（dungeon `5115`）→ `S1/16=01` → `S0/5` 包含 `5115`；随后 `C1/37`、`C1/39`、`C1/40`、`C1/123`、`C1/42` 与 `S0/103` 递减。没有清层或下一层的原始样本。
- 115 的 `GriefRun`、`GriefRunStore`、`PvfGriefCatalog`、`Cn115GriefAdmission`、`Cn115GriefPreparation` 仅用于入场、每日/邀请函与层数规则参考；100cn opcode、字节和结构仍以本仓库现有实现与成品服抓包为准。
- 专项测试 `GriefTests`：合成百层目录及非法参数拒绝、`LocalGriefRules` 入场/每日次数/邀请函扣除/清层收据/下一层映射/收据篡改拒绝，以及完整流程（进入→加载→Boss 死亡→清层收据→结算拒绝→回城→再次进入第 2 层→每日第三次需邀请函→死亡→禁复活币→再次拒绝缺券）。`full` 专项 `Actual Grief 100 floors maps AIC boss tickets and disabled drops prepare` 使用本机实际 PVF 验证 100 层、地图/敌人/票券/禁用掉落字段。实际结果见交付记录；客户端 UI 为 `NOT_OBSERVED`。

实现位于 `LocalGriefRules`、`LocalDungeonCatalog.Grief`、`LocalDungeonCatalog`、`LocalDungeon`、`LocalDungeonCombat`、`LocalDungeonSettlement`、`LocalRevival` 与读取历史收据的存储适配。
