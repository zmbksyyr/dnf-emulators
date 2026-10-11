# 五项目与真实边界

采用C#/.NET 10、Generic Host、原生TCP、有界Channels与Microsoft.Data.Sqlite，源码位于Server/Next。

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

数据库当前有局部schema升级检查，尚无完整通用版本迁移体系；下一次真实表变化需补有序升级和存档恢复验证。日志轮换尚未实现。两者不可从计划写成已完成能力。
