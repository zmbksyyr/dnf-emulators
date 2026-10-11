# 存储与事务

入口：[SqliteStateStore](../../Server/Next/src/Serve100.Infrastructure/Storage/SqliteStateStore.cs)、[LocalEntry部分](../../Server/Next/src/Serve100.Infrastructure/Storage/SqliteStateStore.LocalEntry.cs)及Counter/Adjustment部分；业务接口在Game/Contracts、LocalEntry与示例模块中。

角色表维护账号、职业、等级、资源hash、属性、位置、revision及返回点；账号owner/epoch约束写入。五个return字段要么全空，要么完整有效。账号接管时旧owner不能覆盖新会话数据。

已保存普通武器使用local_equipped_weapons表，按character_id关联独立实例及资源校验事实，随角色在同一事务读取；详见[装备](Equipment.md)。没有在线资产编辑接口，位置保存不会覆盖装备。

prepared write持有实际连接/事务，提供Proposed状态；GameSession在提交前核对有效性并构造发布状态，确定COMMIT后一次发布，再由Host发送。已提交而发送失败，重连读实际保存结果；未知COMMIT保留原异常、结束owner，不猜测结果后重放。

当前LocalEntry初始化带已知返回字段的局部结构升级；尚无通用迁移登记表或备份CLI。新增真实schema变化时必须补兼容、升级失败回滚、数据保留和恢复验证，不能删库绕过。业务用例的共同不变量复用同一事务，不在成功回复后再补写资产。

正式库默认Server/Next/runtime/data/next-local.db；测试使用独立临时库。处理数据前正常停止本实例，确认进程结束后备份数据目录及必要SQLite侧文件；不把在线主库单文件复制视为完整备份。运行数据、备份和个人配置不提交。

验证入口TEST.bat --suite basic，包含事务、旧owner、发送失败恢复和相关边界。实际资源与完整兼容使用full及显式原始证据，UI独立记录。
