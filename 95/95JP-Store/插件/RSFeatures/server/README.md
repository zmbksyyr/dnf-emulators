# 配套 C# 服务端接入

## 边界

本目录提供统计/每日活跃度的真实实现，不含运行配置或数据库。实现所属工程是仓库 `Server/DfoServer`，不是 Go 服务端。`new/` 有9个新增源码文件；`integration.patch` 只包含关联功能的12个已有文件接入，不含GM页面和其他本地汉化修改。补丁提取基线见 `base.json`（410b7ec 开头的完整 SHA）。不能假设最新主干仍与该上下文一致。

## 推荐集成顺序

先在独立候选分支备份/提交当前工作，再在仓库根执行以下只读检查（示意 `<插件目录>` 替换为本目录的父路径）：

```bat
git apply --ignore-space-change --check "<插件目录>/server/integration.patch"
```

检查当前主干是否已有等价功能和迁移：如果已有，比较协议、事件记账与客户端节流，不重复导入。若未实现，把 `new/Server/DfoServer/` 的文件按相同相对路径复制到主工程，再审读并应用 `integration.patch`。补丁为UTF-8文本，Windows工作树可能有CRLF差异，因此检查及实际应用均使用 `--ignore-space-change`；这只忽略上下文空白，不代表可以忽略业务冲突。上下文仍不匹配时以符号定位手工合并，严禁强行覆盖最新文件。

## 文件和事件地图

- `Network/Protocol/NativeChannel.AccountStats.cs`：AST1统计查询、原会话与角色归属校验、1秒限流、UTF-8 ASR1响应。
- `Network/Protocol/NativeChannel.Activity.cs`：APP1目录查询、每日进度与领奖协议、原会话校验及限流。
- `Persistence/CharacterRepository.AccountStats.cs`：日账本、回执去重、账号/角色/日期范围聚合。
- `Persistence/CharacterRepository.Activity.cs`：每日角色进度、领奖位、邮件与资产事务。
- `Game/Activity/Activeness.cs`、`ActivenessConfig.cs`、`ActivenessService.cs`：8任务/3档奖励、日界线、配置与目录指纹、服务编排。
- `SelfTests/AccountStatsTests.cs`、`ActivenessTests.cs`：领域回归入口，由 SelfTestRunner 加入 `RunCore()`。
- `NativeChannel` 构造注入 repository/activity；在 Bind 前分流查询路由，避免破坏原Native连接关联。`ServerRuntime`负责创建服务。
- `CharacterRepository.DungeonOwner/Fatigue`：真实疲劳差额进入统计和任务6。
- `Growth`：真实深渊结算；`Settlement`：正式通关任务；`Inventory`：金币差额、魔盒消耗、实际新装备记录。
- `AntonRaidLifecycle/LukeRaidLifecycle`：符合资格的团本有效阶段记账。不要从配置文案推断已覆盖所有团本。

这些记账调用必须保留在原资产/结算事务内，不能移到异步“补计数”来规避错误。原工程已有 BattlePassHellCosmoCompletion.Prepare、ItemCatalog.TryGetLoaded 等依赖，不需要夹带其不相关修改。

## 数据库与配置

迁移221创建 `account_stats_daily`、`account_stats_receipts`；迁移222创建 `character_daily_activity`，新建库DDL同步更新 `Sqlite/game_schema.sql`。如果目标工程已占用221/222，应按目标迁移序列重新编号并验证，不能更改已部署迁移的含义。升级前备份真实数据库。

活跃配置文件为服务端可执行文件同目录 `activeness.json`，缺失时按源码生成；包内不包含生产奖励配置。奖励物品必须在实际ItemCatalog存在，邮件系统必须可用，不允许捏造ID。当前目录存在静态缓存与指纹行为，改配置后应重启并重新拉取目录；不能承诺 Reload 可即时更新全部积分和奖励。

账号统计日界线为UTC+8六点，周界线为周一；历史事件不会凭空回填。金币口径为当前资产事务中的背包金币差额，不等于所有可能的服务器经济流水。史诗与魔盒来源由真实事件路径决定。

## 协议摘要

走已关联游戏会话的 NativeFrame，不自行增加公网接口、不跳过关联Token/账号归属验证。

| 功能 | 路由与负载 |
| --- | --- |
| 账号统计 | AST1 `0x31545341`；ASQ1共6字节：4字节magic + 周期0/1/2 + 角色范围0/1；ASR1为UTF-8正文 |
| 活跃目录 | APP1 `0x31505041`；ACQ1共8字节，响应ACP1 |
| 活跃查询/领取 | APQ2共48字节，校验角色、日期、目录指纹/代次、nonce；APS2响应184字节，小端，含8任务与3奖励状态 |

准确字段偏移、响应顺序、状态码以客户端 features.cpp 与对应 NativeChannel 源码双方为准。客户端统计1100ms冷却是对服务端1秒限流的配合，不是取消服务端限流或鉴权。

## 验证要求与当前状态

接入后使用仓库既有 .NET 构建/自测入口，至少实际执行 AccountStatsTests.RunCore 与 ActivenessTests.RunCore；检查迁移新建库/升级库、跨日跨周、账号隔离、实际事件计数、奖励邮件原子提交/重试防重放、客户端完整协议与频繁刷新。只运行客户端函数回归不能覆盖服务端。

本交付本轮仅检查补丁在记录基线的可应用性，没有重新声称服务端全量自测或部署通过。不要直接启动真实服务来做无授权验收，不对线上数据库试迁移。
