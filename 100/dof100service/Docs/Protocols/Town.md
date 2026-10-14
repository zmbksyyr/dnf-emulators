# 城镇位置与返回协议

入口：Protocol/LocalEntryPackets.cs、Host/LocalEntryModule.cs、Game/LocalTownRoutes.cs；语义见[Town](../Modules/Town.md)。以下均为Game C2S class1，小端，长度不含帧头。

| opcode | 长度 | 包体字段 |
| --- | --- | --- |
| 35 | 7 | U16 X@0、U16 Y@2、U8 grid@4、U16 speed@5 |
| 623 | 13 | 前7字节位置 + U8 visual@7、U16 parameter@8、U8 reserved@10、U16 reserved@11 |
| 36 | 21 | U32 town@0、U8 area@4、U16 X@5、U16 Y@7、U8 direction@9、U32 previousTown@10、U8 previousArea@14、6字节尾@15 |
| 1418 | 0 | 返回房间 |

grid接受1..9，保留字段需满足当前规则；town宽度在进入Game前检查不能超过int.MaxValue。切换以当前已选角色状态、支持区域对及资源生成规则为准；不相信客户端任意previousTown。未知/不支持路线拒绝且不改变内存或存档。尾字段尚无额外业务语义的部分保持原有校验，不猜测用途。

36业务拒绝使用S2C class1、原sequence和完整8字节包体：U8 result=0、U16 error=0、U32请求目标town、U8请求目标area。区域、任务、等级或当前阶段不符合时保留连接和owner，不发送23/24，也不提交角色revision。8字节已经是原生消费视图，LauncherCompatibility不再扩宽error。成功仍依次通知23→24，不额外发36成功ACK。畸形请求、owner失效、持久化失败及未知COMMIT保留原有断开/恢复边界。

原生依据为去保护客户端SHA256 `AF04467894364A0224C6CB9ADC4C1A89663E6DCC9191C813A067B46A6CB4507E`、映像基址 `0x140000000`：common class1 RVA `03A41FD2` 读取resultU8、失败时 `03A4201E` 读取errorU16；36注册 `033CD1DF` 指向消费者 `033C2BE0`，失败另读取townU32/areaU8，error0经 `033C38DC` 进入切换清理。目标字段语义还由 `033C3405` 查询目标区域need quest、`033C314F` 查询目标need level交叉核对。REA运行环境不可用时以匹配原始字节和Capstone反汇编核对；静态消费链不等于游戏内拒绝画面已验收。

S2C位置22、area23、town24、scene index376、scene complete124、actor9等布局由LocalEntryPackets定义；启动器分发可能转换scene opcode，必须查LauncherCompatibility。所有回复通知顺序由LocalEntryModule控制，不能把Frame Sending/Sent当客户端界面完成。

当前使用PVF全town目录的普通/动画道路资格、移动及返回点保存/重连恢复；字段和36/1418包序保持本页合同。城镇范围、任务/phase条件及特殊传送缺口见[城镇规则](../Modules/Town.md)。并未据此证明全部城镇、碰撞、传送或NPC。格兰入口的选图与首房间加载见[Dungeon](Dungeon.md)。运行TEST.bat --group town并选择受影响用例；改帧或消费者补对应协议边界，实际PVF边界从full选择覆盖，原始回放须显式外部证据，完整套件按需要选择。
