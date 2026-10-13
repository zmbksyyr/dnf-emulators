# 五项目与真实边界

采用C#/.NET 10、Generic Host、原生TCP、有界Channels与Microsoft.Data.Sqlite，源码位于Server。

| 项目 | 责任与实际入口 |
| --- | --- |
| Host | Program、EffectiveConfiguration、TcpServer、Routing、LocalEntryModule；配置、连接、DTO与命令适配 |
| Protocol | PacketCodec、FrameAccumulator、LocalEntryPackets、LauncherCompatibility；字节与字段规则 |
| Game | GameSession、Contracts、LocalEntry、LocalTownRoutes；状态、命令、规则和实际接口 |
| Infrastructure | SqliteStateStore及其业务部分、PvfResourceProvider、JsonLinesDiagnosticSink；存储、资源和诊断 |
| Tests | Cases登记、独立向量、真实TCP、事务/生命周期/入口和外部兼容验证 |

Host引用Protocol/Game/Infrastructure；Infrastructure实现Game接口。Game不引用Protocol或Infrastructure，不直接访问Socket或SQL。

请求拆帧和解析后进入同一会话串行队列。模块准备事务和完整成功/失败结果，owner在COMMIT前确认有效性并构造发布快照，确定提交后一次发布，再发送回复。

共享状态只有一个owner。跨模块修改在同一事务维护不变量；未知提交保留原异常并退休，重连读取实际保存结果。提交后发送失败不撤销数据。长任务取消与资源释放纳入关闭等待。

示例Counter/Adjustment只用于独立测试模式，默认关闭，不作为DNF正式协议。新功能按实际依赖接入，无须新建第二套Socket或状态副本。

新增查询、缓存、批量计算和后台工作按实际用例确定owner、容量、失效、取消与关闭等待。领域合同由Game定义，Infrastructure负责原始资源和存储实现，Host显式装配；不通过全局容器查找依赖，不为单次调用增加空接口、转发包装或另一个项目。资源借用、目录与算法的责任见[Resources](Modules/Resources.md)。

## 自动依赖检查

[ArchitectureTests](../Server/tests/Serve100.Tests/ArchitectureTests.cs)已登记到smoke及现有basic/portable/full，CHECK默认在必要构建后随smoke执行，不增加第六个项目。项目或依赖变化核对这些用例及实际受影响边界，不要求完整basic。检查solution中的五项目集合、各项目显式ProjectReference，以及本次实际DLL的程序集/类型引用；允许依赖如下：

| 调用方 | 可引用的本项目程序集 |
| --- | --- |
| Host | Protocol、Game、Infrastructure |
| Protocol / Game | 无 |
| Infrastructure | Game |
| Tests | Host、Protocol、Game、Infrastructure |

Game与Protocol的编译类型引用禁止Socket和SQL API，包括System.Net.Sockets、System.Data、Microsoft.Data.Sqlite及SQLitePCL。元数据检查覆盖被编译使用的限定名、别名和静态引用，不靠源码关键词；独立构造PE元数据和错误项目声明验证检查器会拒绝违规。

这是构建后的静态依赖门禁，不是95的Roslyn构建分析器。它不检查同程序集内所有业务调用职责，不能发现任意反射/动态装载、未启用条件分支或所有MSBuild导入声明，也不能证明事务、副作用、并发、发布或网络行为正确；这些仍由合同、代码审查及实际回归验证。不得删除登记、跳过失败、放宽依赖或添加违规白名单绕过门禁；新增合法公共边界需先说明职责并同步规范和正反例。

## 公共规则与当前能力

请求、关键提交段、SQLite writer等待、慢连接隔离和性能口径遵循[并发、事务与响应延迟](ConcurrencyAndLatency.md)；未来物品、钱包、容器及奖励遵循[资产接入约束](AssetRules.md)。两页维护开发与验收合同，不代表所有玩法、优化或预算统计已经接入。

数据库当前有局部schema升级检查，尚无完整通用版本迁移体系；下一次真实表变化需补有序升级和存档恢复验证。日志轮换尚未实现。两者不可从计划写成已完成能力。
