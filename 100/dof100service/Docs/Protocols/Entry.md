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
| 31 | U16 ID或echo31+U16 ID | 由任务模块处理，见[任务合同](../Modules/Quests.md) |
| 1880 | 13字节opaque + U8目标分支 | 首次转职，正文严格14字节，opaque不授予身份或资格 |

Game打开时发送登录opcode1；class0列表2、class1创建5、选角4、返回7及退出3等回复由LocalEntryModule根据真实命令结果发送。成功/失败体及选角通知顺序以LocalEntryPackets构造和LocalEntryModule发送顺序为准；修改前同时追踪消费者，不能仅发空成功包使测试通过。任务由LocalQuestsModule包装现有入口，拒绝时不更新任务或奖励。

## 转职与累计经验

C1880发送器RVA01F5A350在独立外帧头之后原样追加14字节，最后一字节为目标分支；前13字节保留为opaque。成功ACK仅`01`，失败`00 error:U16`。消费者03384450成功后读取当前player grow，故提交后先NOTI2 Mode0、NOTI19和任务资格投影，再ACK1880。C777的15字节变更入口及道具494不由1880代办。

Actor Mode1累计经验从正文偏移23读取U64，后续stats长度在31、stats起于35；Mode3对应偏移15、23、27。原生读取器RVA04FB40F0为U64。固定启动器曾将共享调用点0374A40E改为U32 shim；当前资源兼容工具验证完整签名、目标映像、启动器stub及归属后恢复U64读取。经验超过U32仍需完整8字节，不可仅扩大存储类型而保留旧线上宽度。兼容工具自检是纯逻辑验证，客户端显示另行验收。

Channel C2S前缀class0的11/9/17分别要求32/0/24字节；使用ChannelEntry握手状态和ChannelProtection产生回复，不是Game账号登录请求。测试环境与正式本地流程的路由冲突由注册阶段拒绝。

重复请求、账号接管、创建上限、取消与保存见模块合同；它们不是所有未来功能的统一去重政策。测试命令：TEST.bat --group entry；修改Channel或帧保护时补对应协议与代表性TCP用例，不默认跑完整basic。真实资源兼容从full选择对应覆盖，原始兼容另需显式外部证据，客户端画面独立验收。
