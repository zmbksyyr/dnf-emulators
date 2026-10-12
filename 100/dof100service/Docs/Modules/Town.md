# 城镇切换与移动合同

入口：[LocalEntryModule](../../Server/src/Serve100.Host/LocalEntryModule.cs)、[LocalTownRoutes规则](../../Server/src/Serve100.Game/LocalTownRoutes.cs)、[资源解析](../../Server/src/Serve100.Infrastructure/Resources/LocalTownRoutes.cs)。

当前实现38/0↔38/1（赛丽亚房间与艾尔文防线）及38/0↔38/2（艾尔文防线与格兰之森入口）。路线、最低等级和入口gate来自服务端PVF，其他区域及任务条件路线仍不开放。格兰选图和首房间加载见[Dungeon](Dungeon.md)；碰撞、NPC、传送器或同屏尚未完整验收。

## 状态和保存

复用LocalAccountSnapshot及Selected角色，保存town、area、x、y、direction、state、wire_tail和完整RoomReturnPoint。return_town/area/x/y/direction必须一起为空或一起有效，不接受半个返回点。阶段、前一区域、路由和坐标边界由Game判断，所有角色变化经过既有串行owner及revision事务。

选角进入游戏时，已保存的室外区域作为完整房间返回点，在同一次选角事务中进入PVF给定的赛丽亚房间入口。已在房间内的存档保留位置；离开房间仍返回上次室外位置，不把副本中的移动写成城镇入口。没有资源确认的房间不推测入口。

原生移动grid轴值1..9；角色保存的朝向是另一字段。35和623的DTO分别消费7和13字节；不能将13字节请求截成7字节。36的六字节opaque尾保留，不推断为路由编号。1418无包体。

重复区域/返回请求按LocalSceneTransition的具体语义处理；不能把Counter的requestId去重推广到移动。拒绝和回放不额外提交角色revision。发送失败、替换owner和正常停服再启动后读取持久化事实，再应用上述选角入房规则。

## 扩展和验收

新增城镇先确认资源路径、区域与门/返回定义、请求和客户端消费者；明确碰撞是否已验证。不要仅增加允许ID就宣称城镇可用。协议见[Town](../Protocols/Town.md)。

TEST.bat --suite basic覆盖独立向量、真实TCP、重复语义、事务、替换、断线及重启。full（显式外部证据）验证实际资源，full回放原始帧；每条新路线单独观察客户端操作和画面，保存实际输入版本及对应事件。
