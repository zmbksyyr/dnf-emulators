# 功能与验收状态

按具体用例登记；一个子功能完成不代表整个模块完成。2026-10-11匹配客户端实测已确认艾尔文防线→格兰入口→幽暗密林普通难度首房间，以及两把已保存武器的显示和物攻面板。对应原始帧与诊断材料保留在私有验收目录，源码包只保留当前行为和验证边界。

| 功能ID | 用例 | 代码入口 | 公共自动验证范围 | 当前候选客户端UI |
| --- | --- | --- | --- | --- |
| ENTRY-ACCOUNT | 本地账号与频道流程 | ChannelEntry/LocalEntry/LocalEntryModule | 合成资源、真实TCP与SQLite；按交付收据记录实际执行 | NOT_OBSERVED |
| ENTRY-CHARACTER | 名称、创建、列表、选择和退出 | LocalEntry/LocalEntryPackets | 条件拒绝、提交、回滚、断线和恢复 | NOT_OBSERVED |
| TOWN-38 | 38/0↔38/1、38/0↔38/2、移动与返回点恢复 | LocalTownRoutes/LocalEntry/Town测试 | 动态回环TCP、轴1..9、共享状态和事务 | 38/0→38/2已实测；本轮其他路线与恢复UI未复测 |
| DUNGEON-GRAN-ENTRY | 格兰普通选图、入图和首房间加载 | LocalDungeon/LocalDungeonCatalog/LocalDungeonFlow | 独立字节、真实TCP、实际PVF、重复请求、旧owner、断线与正常重启 | 幽暗密林普通难度首房间ACCEPTED；其他副本UI未验收 |
| EQUIPMENT-WEAPON-PROJECTION | 已保存普通武器的读取、外观与穿戴投影 | LocalEquippedWeapon/LocalEntry存储/LocalEntryPackets | 独立字节、升级/回滚/约束、城镇与副本TCP、替换owner和重启 | 生锈的武士刀、屠戮之刃的穿戴及物攻面板已观察；背包、在线穿脱及全部特殊效果未验收 |
| FRAMEWORK-BOUNDARY | 队列、状态owner、取消、事务和日志 | GameSession/TcpServer/SqliteStateStore | 正常和故障边界、启停、端口与长路径 | 无客户端UI用例，NOT_APPLICABLE |

原来源7f33f79对两个区域特定操作的客户端观察属于历史来源，不能套成当前候选的UI通过。其他城镇、碰撞、背包、技能、任务、服务端副本战斗/跨房间/结算、交易及多人仍未完成；任务31目前是有依据的拒绝边界，不是任务系统实现。

客户端首房间普通攻击的实际公式、血量变化及伤害压缩已作局部核对，见[伤害诊断边界](Modules/Combat.md)。这是匹配客户端的运行观察，不能登记为服务端战斗模块完成。新建账号默认没有测试角色、55级存档或赠送武器。

新任务包括修复、小扩展、客户端已有功能补齐与新玩法，登记功能ID、依赖、状态owner、协议/规则依据、成功与拒绝条件、代码/测试入口及实际报告。状态使用PROPOSED、EVIDENCE_PENDING、READY、IMPLEMENTING、AUTO_VERIFIED、UI_PENDING、ACCEPTED或BLOCKED。实验性合入与正式启用分开。

公共测试与外部兼容的具体执行身份见上传交付收据；实际公开发布和远端CI未执行。
