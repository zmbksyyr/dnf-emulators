# 城镇位置与返回协议

入口：Protocol/LocalEntryPackets.cs、Host/LocalEntryModule.cs、Game/LocalTownRoutes.cs；语义见[Town](../Modules/Town.md)。以下均为Game C2S class1，小端，长度不含帧头。

| opcode | 长度 | 包体字段 |
| --- | --- | --- |
| 35 | 7 | U16 X@0、U16 Y@2、U8 grid@4、U16 speed@5 |
| 623 | 13 | 前7字节位置 + U8 visual@7、U16 parameter@8、U8 reserved@10、U16 reserved@11 |
| 36 | 21 | U32 town@0、U8 area@4、U16 X@5、U16 Y@7、U8 direction@9、U32 previousTown@10、U8 previousArea@14、6字节尾@15 |
| 1418 | 0 | 返回房间 |

grid接受1..9，保留字段需满足当前规则；town宽度在进入Game前检查不能超过int.MaxValue。切换以当前已选角色状态、支持区域对及资源生成规则为准；不相信客户端任意previousTown。未知/不支持路线拒绝且不改变内存或存档。尾字段尚无额外业务语义的部分保持原有校验，不猜测用途。

S2C位置22、area23、town24、scene index376、scene complete124、actor9等布局由LocalEntryPackets定义；启动器分发可能转换scene opcode，必须查LauncherCompatibility。所有回复通知顺序由LocalEntryModule控制，不能把Frame Sending/Sent当客户端界面完成。

当前覆盖38/0↔38/1、38/0↔38/2、移动和返回点保存/重连恢复；并未据此证明全部城镇、碰撞、传送或NPC。格兰入口的选图与首房间加载见[Dungeon](Dungeon.md)。运行TEST.bat --suite basic；改帧或消费者同时验证协议用例，实际PVF边界用full（显式外部证据）。
