# 机智的畅玩探索（活动 2585）

数据来自超级屌I7 的成品服抓包 `20261219-020727_成品服_B28机智的畅玩探索_待确认`（conn3，decoded 474 帧）。活动目录登记见 `GmNativeGlobal.Events`（2585，路径 `live/event/chn/2021/0914_wisednflife/`）。

## 请求

C1/1873 的普通 32 字节包（首 DWORD `0xAC`、偏移 12 为 `0x401`）是进城加载完成；另有四个活动变体，按包体前 DWORD 与偏移 12 的 DWORD 区分（偏移 8..11 是抓包中变化的 opaque 值，不解释）：

| 动作 | 前 DWORD | 偏移12 DWORD | 结果 |
| --- | ---: | ---: | --- |
| 打开活动界面 | `0x00000007` | `0x0000032A` | 初始化今日进度 |
| 领取每日登录 | `0x0FF81F80` | `0x00000201` | 发 `490023476 × 5` 到 list45；进度 +10 |
| 领取 Lv1 等级礼 | `0x20D50000` | `0x00000101` | 标记等级礼已领 |
| 等级礼后的跟进 | `0x0493D8A0` | `0x00000301` | 标记本次页尾完成 |

每个 C1873 先回 `S1/1873` 8 字节 `01 00…`，再回 `S0/2035` 376 字节快照；每日登录还在 S1/1873 后、N2035 前发 `S0/13` 的 **list45** 全量（`U8 45 / U16 count / 153B rows`）。抓包中领取前 list45 已有 `490709560 × 245` 占 slot0；领取后新增 `490023476 × 5` 在下一个空位（抓包为 slot1）。

## 状态与持久化

S0/2035 的 105..108 为 Unix 秒，由 `NativeEventClock.Project` 原规则覆盖。以抓包 index 231 为基线（未打开），其余状态由下面四个位叠加，字节与抓包 293/305/310/313/458 逐字节一致（时间除外）：

| 位 | 收据 Key | 改动 |
| --- | --- | --- |
| 1 | `wise-dnf-life:open` | 129=169=100；225=144；357=8 |
| 2 | `wise-dnf-life:daily` | 1=10；109=10；117=1；129=169=117；225=161 |
| 4 | `wise-dnf-life:level` | 5=1；129=169=123；225=167；362=1 |
| 8 | `wise-dnf-life:finish` | 357=9 |

状态来自 `LocalAssetsSnapshot.Receipts`，不新增存档字段；重复动作只回当前快照，不再发奖。收据和奖励在同一个 `PrepareGameplayChangeAsync` 事务里，角色 revision +1。奖励模板由启动时 `LocalPvfItemTemplates.PrepareGm(490023476)` 读取（PVF 标记 `[stack in account common item inventory]`，`AccountCommonInventory=true`），目标 list45 由资产规则分配空位。

实现：`Serve100.Game/LocalWiseDnfLife.cs`、`Serve100.Host/LocalWiseDnfLifeModule.cs`、`NativeFinishedModule.LoginQuery`、`Program` 执行器链。自动验证 `WiseDnfLifeTests` 覆盖四类识别、快照字节、真实 SQLite 收据与奖励、重复不重发。

## 边界

- 仅这四个已抓到的 1873 变体；活动页面内其它任务/每周/在线时长等进度不由本实现推进，全部从基线快照开始。只实现“打开 + 每日登录领取 + Lv1 等级礼 + 跟进”的已抓包闭环。
- 每日重置、等级经验换算、等级礼的其它奖励内容、活动过期时间尚未实现，不宣称完整活动系统。
- 未修改客户端；游戏内按钮/画面待用户验收。
