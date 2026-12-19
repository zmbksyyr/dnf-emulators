# 燃烧疲劳（活动 115）

城镇底部 HUD“疲劳值燃烧”勾选框的开启请求、成功 ACK 与状态投影。实现只覆盖证据能证明的**打开**方向，不包含副本双倍疲劳/经验等消耗或加成逻辑。

## 抓包依据

成品服批次 `20261219-035038_成品服_活动补抓_115燃烧疲劳_勾选开启_待确认`，主连接 `conn6`（CH1033），0 基帧号：

| 方向/位置 | 帧 | 字节 |
| --- | --- | --- |
| 开启前状态 | `S0/476@123` 16B | `00000000000000000000000000000000` |
| 点击勾选框 | `C1/554@164` 8B | `0100000000000000` |
| 成功 ACK | `S1/554@165` 8B | `0100000000000000` |
| 开启后状态 | `S0/476@166` 16B | `00000100000000000000000000000000` |

即 554 请求/ACK 是同一个 8 字节值；476 为 16 字节状态，仅第 2 字节（0 基）由 `00` 变 `01`，其余保留 `00`，不解释为其它字段。原始 `decoded.jsonl` 中这三帧的长度、class、opcode 与 `manifest.json` 的 `keyFrames` 一致。

批次 `20261219-033410_成品服_活动补抓_2586每日签到_GM实际生效后重登_待确认` 重登后的 `S0/476@167` 也是全 0，但当时该角色尚未点开启，只能证明**关闭/未开启时全 0**，不能证明重登保持。关闭请求、重登后的开启状态、副本内消耗/双倍效果都还没有成功样本。

## 实现

- 规则与事务：`Serve100.Game/LocalBurningFatigue.cs`（`LocalBurningFatigueRules`、`LocalBurningFatigueExecutor`）。
- 路由与字节：`Serve100.Host/LocalBurningFatigueModule.cs`。原生 codec 下 `NativeFinishedModule.Routes` 注册 `C1/554`；只在 body 恰为 8 字节 `0100000000000000` 时提交命令。成功后先回 `S1/554` 同 8 字节，再回 `S0/476` 状态；回复沿用请求的 sequence 与项目既有约定。
- 状态投影：`NativeFinishedModule.SendPushes` 在 AfterBootstrap 的 `N1863` 之后追加 `S0/476`。抓包确认官方序列中 476 紧随 1863（`@167` 紧随 `@166`）；基线 b16b37b3 的 `NativeFinishedTemplates` 没有固定 N476 模板，因此这里是新增状态投影，不是替换已有固定包。投影时若会话资产快照缺失/过期，通过既有 `LocalAssetsReadCommand` 从存储读取；无选角时回全 0。
- 持久化：开启事实写为角色 `LocalAssetsSnapshot.Receipts` 的 `burning-fatigue:enabled` 收据（Input `event:115:open`，Result `enabled`），与角色 revision +1 走现有 `PrepareGameplayChangeAsync` prepared 事务；不改 schema、不新增存档字段、不发物品、不改疲劳或经验。提交后才发布快照，提交后发送失败不回滚。
- 重复策略：同一请求在已开启时返回 `Replay`，不新增收据、不增加 revision，但仍回相同的 ACK 与当前 N476 开启状态（幂等重放）。
- 非法/不支持 body：长度非 8、或 8 字节但值不是 `0100000000000000`（包括全 0 的 8 字节）一律 `Invalid`：不修改收据/revision、不回成功 ACK/N476。由于没有关闭成功样本，全 0 不解释为关闭，未实现关闭路径。无当前选角或租约不属本角色时同样不改状态。

## 验证与边界

`Server/tests/Serve100.Tests/BurningFatigueTests.cs` 使用临时 SQLite 和真实 `GameSession` 覆盖：抓包请求字节识别、成功 ACK `S1/554` 与 `S0/476` 精确字节、AfterBootstrap 中 476 紧跟 1863、未开启投影全 0、重复开启幂等、非法长度/全 0 不误开也不误关、重开 SQLite 新 store/新 session 后收据仍在且重登 bootstrap 投影 `00000100…`。

持久化/新会话重载是本实现按现有角色收据模式的合理设计；它尚未被重登抓包证实。游戏内开启后的复选框、关闭、重登保持、副本双倍消耗与经验均未由自动测试或本轮抓包验收，客户端画面为 **NOT_OBSERVED**；不在本实现中编造这些效果。
