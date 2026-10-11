# 公共框架合同

依赖图见[Architecture](../Architecture.md)。关键接口在[Contracts](../../Server/Next/src/Serve100.Game/Contracts.cs)，状态发布在[GameSession](../../Server/Next/src/Serve100.Game/GameSession.cs)，连接在[TcpServer](../../Server/Next/src/Serve100.Host/TcpServer.cs)。

## 请求到回复

Host收完整帧，Protocol验证长度/校验并解析DTO，适配为SessionCommand，进入GameSession有界串行队列。ICommandExecutor读取CommandContext的owner快照，产生CommandEffect及实际模块结果。

IPreparedCommandEffect.Success在持久化提交前完成材料化；Commit返回null代表确定已提交，返回失败Effect代表确定未提交且无发布状态，意外异常表示未知提交。成功状态通过IModuleOutcome.StateChanges在同一ImmutableDictionary中一次发布。发送使用已提交结果，不重新执行业务。

模块状态只有一个owner，同一费用/资产/进度写入属于一个prepared事务。角色或账号的epoch/revision继续在存储核对。长任务取消后不允许迟到effect发布；退出等待所有持有资源的工作与重复Dispose。

## 注册与扩展

IFrameHandler和RouteContext只适配，不直接操作SQL；RouteRegistry按transport、direction、class、opcode唯一注册，重复键启动即失败。Protocol与Game各自独立；Game不能引用Host/Protocol/Infrastructure、Socket或SQLite。CHECK.bat执行文件边界、构建和basic；依赖方向还需结合实际项目引用与代码审查确认。

Counter/Adjustment是默认关闭的测试模块，仅独立测试库、临时回环端口，class0xFE不属于正式DNF协议。未接入玩法的基础观察入口只记录PENDING；启用本地账号时16/37由[Dungeon](Dungeon.md)实际路由接管，19等其他缺失玩法仍不返回虚构成功。

新增功能用[模块合同](../Templates/ModuleContract.md)，声明状态、实际接口、事务、重复语义和调用方；不为小功能增加空接口平台或第六个项目。现有套件与组合验证范围见[Testing](../Testing.md)。
