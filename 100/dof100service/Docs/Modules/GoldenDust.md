# 黄金之沙 神秘之瞳（2403）

参考 `DNF100CN-Perfect` 的 `fe7b0a06`，源文件位于 `FreshRoot/Activities03/GameServer.GoldenDust.cs`、`GoldenDust.Pvf.cs`、`FreshRoot/GameServer.DestinyTown.cs`。本版活动表是 `event/chn_event/chn_harvest2017.evt`，探险迷妹 20472 对应 `npc/chn_event_golden_dust.npc` 和 `itemshop/chn_event_golden_dust.shp`。

## 角色操作与保存

1. 推荐地下城的合格怪物有十分之一概率掉落细沙 490009248。账号游戏日上限 50，C43 拾取成功才计入 `native_account_doc.golden_sand_pickups`，记录包含当日已领取的怪物来源。
2. 使用切换为 `[booster]` 的配套 PVF。C160 每次消耗同格 9 份细沙，按 2200、2200、2200、2200、1200 权重抽取 490009250 至 490009254 中的一个眼瞳。碎纸 490009772 至 490009786 每次消耗同格 4 份。批量打开按请求次数倍增扣料。
3. 到赛丽亚房间找探险迷妹祈愿。服务端只用 C1443 的两个格号查找背包实物，核对锁定、期限和数量。两个格号相同需要至少两颗。五色共有 25 种有序组合，对应 15 种真理之光礼盒。礼盒放进背包，账号累计次数存入 `native_account_doc` 的 `golden_dust_state` 域及 `Prayers` 字段，不随日切清零。
4. 达到 5、10、20、40、70、100 次时，探险迷妹依次寄出 490009802、490009803、490009804、490009805、490009770、490009771。眼瞳、祈愿盒、累计次数、邮件在同一 SQLite 事务中提交。
5. 商店 400000030 的 C21 使用本服 NPC 购买与限购记录，周限购按本服周一 06:00（UTC+8）结算。洞悉之眼 400390008 的本版价格包括 114000 金币和 40 个真理之光，台湾参考版本只扣真理之光。

| 商品 | 真理之光 | 账号限购 |
|---|---:|---|
| 400390008 | 40 | 累计 1 |
| 490009752 | 20 | 累计 3 |
| 490009753 | 20 | 累计 2 |
| 490009754 | 15 | 累计 2 |
| 490009755 | 10 | 每周 1 |
| 490009756 | 3 | 每周 2 |
| 490009759 | 1 | 无 |

## 本版证据与验证边界

37.9.13.0 静态映像 RVA `01998E29..01998E5D` 发送 21 字节 C1443，格号是偏移 13 和 17 的两个小端 int32。S1443 在 `01997BB0` 读取状态后的 8 字节，首字段用成功礼盒 ID 或失败值 -1，次字段按参考版填 0。N1565 在 `01997E00` 读取 8 字节，活动号为 0x963。进入城镇和祈愿成功后同步累计值。

2026-12-29 在 300821772 字节的候选 PVF 上核对了 78 个模板、41 份开箱定义及 7 件商店商品。使用本服配置 `StrictContentPins=false` 的 `LocalCommerceCatalog.Prepare` 解析交易价格与次数。服务端测试从 S9A1 目录运行。

```powershell
dotnet build Server/tests/Serve100.Tests/Serve100.Tests.csproj -c Release --no-restore
dotnet Server/artifacts/bin/Serve100.Tests/release/Serve100.Tests.dll --root Server --suite full --group LocalGoldenDustTests
```

测试使用独立玩家库和合成道具。客户端点击、邮件提取、升级券使用、故事纸页阅读尚未实测。
