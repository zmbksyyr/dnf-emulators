# 本地账号与角色协议

当前actor Mode1的累计经验位于body偏移23，Mode3位于偏移15，均为U64；技能树、属性块及条件尾按完整宽度顺延。原生消费者与NOTI37的U64读取由匹配客户端原始字节及独立向量核对。后端必须与包含经验兼容的资源工具成对使用，恢复启动器旧EXP32 shim覆盖的两处原生读取；安装证明和游戏内经验条验收分别记录。存储兼容旧U32 JSON数值，不改历史任务/死亡单笔U32奖励收据。

入口：Host/LocalEntryModule.cs、Protocol/LocalEntryPackets.cs、Protocol/ChannelProtection.cs（均在Server/src对应项目）。语义见[Entry](../Modules/Entry.md)。下表为Game C2S class1的包体，帧头不计入长度；名称GB18030块使用U32字节长度前缀，按PacketReader.Block读取。

| opcode | 包体与用途 | 边界 |
| --- | --- | --- |
| 8 | 3字节列表请求 | FF FF 02 |
| 679 | 2字节空角色探测 | 20 00 |
| 692 | 名称块 | 严格编码及2..30字节限制 |
| 5 | U8职业 + 名称块 + 可选尾 | 仅已确认选项；未知尾拒绝，不保存 |
| 4 | U16列表索引 | 正好2字节，选择当前账号角色 |
| 143 | 6字节bootstrap | 固定长度，不能把opaque字段任意解释 |
| 120 / 63 / 7 | 空体 | 同步 / 账号信息 / 返回角色列表 |
| 3 | U8退出原因 | 正好1字节 |
| 1715 | 13字节opaque + U32 tick | 正好17字节 |
| 31 | U16或U32任务ID | 当前仅验证及拒绝，不完成任务系统 |

Game打开时发送登录opcode1；class0列表2、class1创建5、选角4、返回7及退出3等回复由LocalEntryModule根据真实命令结果发送。成功/失败体及选角通知顺序以LocalEntryPackets构造和LocalEntryModule发送顺序为准；修改前同时追踪消费者，不能仅发空成功包使测试通过。任务拒绝使用opcode31的当前失败体，没有任务状态更新或奖励写入。

Channel C2S前缀class0的11/9/17分别要求32/0/24字节；使用ChannelEntry握手状态和ChannelProtection产生回复，不是Game账号登录请求。测试环境与正式本地流程的路由冲突由注册阶段拒绝。

重复请求、账号接管、创建上限、取消与保存见模块合同；它们不是所有未来功能的统一去重政策。测试命令：TEST.bat --group entry；修改Channel或帧保护时补对应协议与代表性TCP用例，不默认跑完整basic。真实资源兼容从full选择对应覆盖，原始兼容另需显式外部证据，客户端画面独立验收。
