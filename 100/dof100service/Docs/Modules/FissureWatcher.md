# 裂缝注视者快车道（活动 143）

活动目录已在 `GmNativeGlobal.Events` 登记 143（`event/specevent.evt`）。本模块只实现已抓到的“每天登录游戏”每日登录领取，其余任务和活动入口不扩展。

证据来自超级屌I7 成品服批次 `20261219-031152_成品服_活动补抓_143裂缝注视者快车道_待确认` 的 `conn6` `decoded.jsonl` 第 442–445 行（0 基），同批只有这一条 C1/614，无重复和失败样本。打开窗口没有专用 C2S，活动数据来自登录推送。

## 协议

| 方向 | 帧 | 字节 |
| --- | --- | --- |
| C→S | C1/614 | 16B：`01` + 15 个 `00`；`01` 是已抓到的每日登录领取动作，非零尾或其它长度不接受 |
| S→C | S1/614 | 16B：`01`（成功） + 模板 U32LE + 数量 U32LE + 7 个 `00`；抓包为 `01 2F2A351D 05000000 00000000000000` |

S1/614 的模板为 **490023471**、数量为 **5**。PVF 定义 `stackable/490023001/chn_490023471.stk`：`[name] 裂缝注视者通行证`，`[stackable type] [material] 0`，`[attach type] [account]`，普通背包槽 121–176，可叠加，原始 `[expiration date]` 为 `2021-11-11 06:00:00`。启动时用 `LocalPvfItemTemplates.PrepareGm(490023471)` 读取（`PvfGiftItem=true`，`ResourceExpiration` 由既有本地规则截到 `int.MaxValue`，`AccountCommonInventory=false`）。发奖沿用资产规则分配的普通背包位置，把同一期限写入新行 Raw119 的 U56。

成功后的 S→C 顺序（抓包 443→444→445）是：

1. `S1/614` 成功应答（上表）。
2. `S0/14`：N14 普通背包增量，正文只含新增或合并后的通行证行，绝对数量 5（抓包为 list0、count1、slot124 `7C00`、模板 `2F2A351D`、数量 `05000000`）。由现有 `LocalAssetsPackets.OrdinaryBagUpdate` + `LocalAssetsModule.ItemView` 生成；没有额外钱包行。原生 153 字节行距下本地生成 156B（3 字节头 + 153 字节行）；成品服抓包帧为 160B（同一头/行后再多 4 个零字节），差异只在尾部零填充，沿用既有 N14 生成器而不另造行格式。
3. `S0/538`：72 字节状态快照。抓包登录时（第 98 行）每日登录行处于“可领”状态，领取后（第 445 行）只把该行从 `…01 00…` 变为 `…00 01…`，其余字节完全一致：

   - 未领：`070101000000010000000002…`（完整模板见 `LocalFissureWatcherModule`）
   - 已领：`070101000000000100000002…`

   本模块只在这两个已证实快照之间按收据选择，不解释其它 6 行或字段的业务含义。登录进城 `AfterBootstrap` 的 0/538 推送由 `NativeFinishedModule.PushBody` 根据当前角色收据投影为未领/已领；无账号回退时保留原模板。

## 状态与持久化

- 每天登录领取状态唯一保存在 `LocalAssetsSnapshot.Receipts`，Key `fissure-watcher:daily-login`，Input `event:143:daily-login`，Result `claimed:490023471x5`；不新增存档字段或第二个 owner。
- `LocalFissureWatcherExecutor` 在 `GameSession` 串行队列中经 `LocalAssetMutations.PlanChange` 把 `490023471 × 5` 与收据放进同一份 `LocalAssetsSnapshot`，角色 revision +1，再用 `PrepareGameplayChangeAsync` 准备事务；提交成功后才发布。回滚时恢复原快照并返回 `Invalid`。
- 无收据且请求是完整 16B 的每日登录领取时发放；收据已存在时返回 `Replay`，不写回、不改 revision、不重发奖。
- 无效长度、错误动作字节、非零尾：Game 返回 `Invalid` 且不触碰存储；Protocol 的 `ReadDailyLoginClaim` 直接抛 `ProtocolException`，Host 在提交前拒绝。Host 只对 `Changed` 发成功 ACK/N14/已领 538；对 `Replay` 和仍持有当前有效快照的 `Invalid` 只重发当前 538 状态，不伪造未抓到的失败 ACK、不发奖。模板缺失、背包满、模板不是普通可叠物时安全返回 `Invalid`。

实现：`Serve100.Protocol/LocalFissureWatcherPackets.cs`、`Serve100.Game/LocalFissureWatcher.cs`、`Serve100.Host/LocalFissureWatcherModule.cs`、`NativeFinishedModule.PushBody`、`Program` 路由/执行器/启动模板准备。测试 `FissureWatcherTests` 覆盖捕获请求与应答字节、两个 538 状态、真实 SQLite 收据与奖励、N14 投影、登录投影、重复只回状态不重发、非法长度不误领。

## 边界

- 只实现已抓到的每日登录领取；不实现“通关裂缝注视者”、每周/累计任务、进度推进、其它活动入口（C613/C694 等未验证）。
- 没有每日重置/跨天资格；收据只表示该角色已领取当前这一份，不能当作完整周期规则。活动开启/过期时间不据此猜测；抓包证据中的成品服在可见的 2021 年活动时间之外仍显示可领。
- 未抓到失败应答、重复点击的服务端回包、旧版非原生通知或客户端 UI。重复与失败路径的“只回当前 538”是本模块的保守设计，不冒充原生行为；游戏内按钮/奖励弹窗/完成状态由用户验收（`NOT_OBSERVED`）。
