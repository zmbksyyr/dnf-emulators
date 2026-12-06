# C# 服务端接入源码

本目录保留统计/每日活跃度的实际 C# 实现与最小接入差异，不含完整服务端工程，不能独立构建或直接覆盖生产服务。

- [base.json](base.json)：基准提交 `410b7ecca1618eb65425bee5f7f53b8b0895ab7e`、9 个新增文件与 12 个既有接入文件列表。
- [new/Server/DfoServer/](new/Server/DfoServer/)：NativeChannel 路由处理、SQLite 仓储、Activeness 配置/服务与两组自测源码。
- [integration.patch](integration.patch)：NativeChannel/ServerRuntime 装配、权威事务事件记录、迁移 221/222、schema 及 SelfTestRunner 挂接。

先在目标完整 C# 仓库检查现有等价实现与迁移号，再按相对路径合并新增文件、逐 hunk 审查 patch。不要覆盖已有有效逻辑或重复登记迁移。需要接收工程已有的 DfoServer 类型、Microsoft.Data.Sqlite、邮件/物品目录、owner lease 和 native frame 基础设施；本交付没有 .csproj 和完整依赖图，不能宣称已完成 C# 构建。

链路：客户端 ASQ1 → AST1 route → RunAccountStatsAsync → ReadAccountStats → ASR1 回包；ACQ1/APQ2 → APP1 route → RunActivityAsync → ActivenessService / 仓储 → ACP1/APS2 → 领取成功 MAILBOX_ALARM。状态/领取受 association、CommandGate、owner、角色、目录指纹、日期和 nonce 等约束。领取事务将 claimed 与邮件落库，重放不重复发奖。统计由掉落/疲劳/结算/团本等权威事务调用点记录，不接受客户端自报。

迁移 221 创建 account_stats_daily / account_stats_receipts；222 创建 character_daily_activity 并补 progress_1—8。请用接收工程自己的构建/自测入口验证 AccountStatsTests.Run 和 ActivenessTests.Run，并覆盖事务失败、重复领取、跨日、角色切换、重连/限流。未获得该完整环境前不编造 dotnet 命令或“测试通过”结论。

完整调用链、源码符号和当前验收边界见 [DEVELOPMENT.md](../DEVELOPMENT.md)；客户端资源见 [PVF与NPK接入.md](../PVF与NPK接入.md)。本实现不是 Go 90CN 的直接插件。
