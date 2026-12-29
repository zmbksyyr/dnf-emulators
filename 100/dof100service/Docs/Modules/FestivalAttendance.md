# 累积在线得好礼与累计签到

## 本版规则

GM 活动 313、2208 分别控制两种活动。选角起算，在进城、推荐图有效结算、心跳到期和窗口操作时投影。活动 387 仍使用原来的 C680 子命令与 N1761，2586 的 C1877 也保持独立。

| 活动 | 本版 PVF | 达成与领取 |
| --- | --- | --- |
| 313 累积在线得好礼 | `event/honeytime.evt` | 每日 30、60、90、120 分钟各一档，达 120 分钟计一天。累计 5、10、15、20 天各一档。每日北京时间 06:00 重置当日状态 |
| 2208 周周惊喜乐开怀 | `event/chn_event/chn_totalattendance.evt` | 17 级起，每周 4 次推荐图通关可签一次。补签每格 20 次，整个活动最多补 2 格。按累计次数顺序领 7 格，第 3 和第 6 格有独立累积奖励。北京时间周四 06:00 换周 |

2208 以账号首次符合资格并进入活动时所在周为第一周，之后开放格数封顶 7。通关事实只使用同一事务新增的推荐地下城结算收据。提前签、重复领取、低等级签、客户端自行指定奖品均不生效。313 按选角租约和单调时钟计秒，离线间隔不计。跨 06:00 的会话会拆开结算，部分天不能拼成达标天。

角色资产、系统邮件与账号文档 `festival_attendance` 的领取状态同事务保存。附件用 `LocalGiftBoxRules.Grant` 处理过期的原活动固定期限，保留相对时效。未到门槛、邮箱满或模板不可用时不写领取标志。推荐图和上下线入口在 `SqliteStateStore.Activities.cs`，规则、投递、存储与协议见 `LocalFestivalAttendance.cs`、`SqliteStateStore.FestivalAttendance.cs`、`LocalFestivalAttendanceModule.cs`。

## 协议依据

参考台湾 DNF100CN-Perfect 的 `fe7b0a0654335247c1dbf28d8723b706a12136d7`，`02-开发源码/精灵的诗歌/src/FreshRoot/Activities03` 下的 `GameServer.WeekAttendance.cs`、`GameServer.HoneyTime.cs`、`GameServer.RecommendedClear03.cs`。下列地址均为本版 37.9.13.0 静态映像的 RVA。

| 入口 | 位置与包体 |
| --- | --- |
| C1107 周签或补签 | `02A12C85` 限长 13，`02A12CDB` 发起。S1107 成功读 4 字节结果，见 `02A11270` |
| C681 累积签到领奖 | `02A12D21` 写入 4 个小端整数 `2208,0,0,0`，一次处理已达标且未领奖的档位 |
| N1084 签到状态 | `02A113D0` 读取 459 字节。签到格数和累计领取位在 4、8，通关数在 0x1B4，末 3 字节表示可签到、存在补签和可领累积奖励 |
| C680 在线查询 | `01CDDE49` 发送 `313,0`，共 8 字节 |
| C680 在线领奖 | `021A72A8` 发送 `313,组,序号`，共 12 字节。日常组 1，累计组 2，序号 0 至 3 |
| N1294 在线状态 | `01CDB5F0` 固定分组，合计 52 字节。偏移 0、5、9、14 分别为在线秒数、当日已领奖位、累计天数、累计已领奖位 |

## 验证与边界

两份活动表的目标、奖励模板和数量已同本版 PVF 逐项比对。16 种奖励都已用实际 `LocalPvfItemTemplates.PrepareGm`、`Get` 和 `LocalGiftBoxRules.Grant` 生成附件，模板截止字段为 2147483647。定向用例位于 `FestivalAttendanceTests`，与[刃影之歌](BladeFestival.md)共用一组。以下命令从项目根目录执行。

```powershell
dotnet build Server/tests/Serve100.Tests/Serve100.Tests.csproj -c Release --no-restore
dotnet Server/artifacts/bin/Serve100.Tests/release/Serve100.Tests.dll --root Server --suite full --evidence-root Server/Data/Pvf --group FestivalAttendanceTests
```

2026-12-29 联合测试中的本组 5 项全部通过，包含时钟边界、补签和累计档、推荐图结算与 SQLite 邮件投递、刃影规则及实际 PVF 模板。本版未采集玩家实际点击上述按钮的封包。系统邮件收取、开箱结果、跨日常驻 UI 和 GM 切换档期时的显示仍须在客户端验收。
