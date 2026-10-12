# 城镇切换与移动合同

入口：[LocalEntryModule](../../Server/src/Serve100.Host/LocalEntryModule.cs)、[LocalTownRoutes规则](../../Server/src/Serve100.Game/LocalTownRoutes.cs)、[资源解析](../../Server/src/Serve100.Infrastructure/Resources/LocalTownRoutes.cs)。

当前实现38/0↔38/1（赛丽亚房间与艾尔文防线）及38/0↔38/2（艾尔文防线与格兰之森入口）。路线、最低等级和入口gate来自服务端PVF，其他区域及任务条件路线仍不开放。格兰选图和首房间加载见[Dungeon](Dungeon.md)；碰撞、NPC、传送器或同屏尚未完整验收。

## 状态和保存

复用LocalAccountSnapshot及Selected角色，保存town、area、x、y、direction、state、wire_tail和完整RoomReturnPoint。return_town/area/x/y/direction必须一起为空或一起有效，不接受半个返回点。阶段、前一区域、路由和坐标边界由Game判断，所有角色变化经过既有串行owner及revision事务。

选角进入游戏时，已保存的室外区域作为完整房间返回点，在同一次选角事务中进入PVF给定的赛丽亚房间入口。已在房间内的存档保留位置；离开房间仍返回上次室外位置，不把副本中的移动写成城镇入口。没有资源确认的房间不推测入口。

原生移动grid轴值1..9；角色保存的朝向是另一字段。35和623的DTO分别消费7和13字节；不能将13字节请求截成7字节。36的六字节opaque尾保留，不推断为路由编号。1418无包体。

重复区域/返回请求按LocalSceneTransition的具体语义处理；不能把Counter的requestId去重推广到移动。拒绝和回放不额外提交角色revision。发送失败、替换owner和正常停服再启动后读取持久化事实，再应用上述选角入房规则。

## 扩展和验收

### 赛丽亚房间的剧情显示条件

匹配资源中的 `Etc/hiddenNpc.etc` 默认隐藏 NPC 2（赛丽亚）；房间地图仍包含她的生成记录，仓库、邮箱及其他 NPC 正常不代表赛丽亚已解锁。主线 3149「营救赛丽亚」的 `[npc visibility]` 明确指定 NPC 2、条件 `[clear]`、动作 `[show]`。任务最低等级 11，前置链为 3147「毒泉的主人」→3148「疯掉的魔法师克拉赫」→4875「备战格拉卡」→3149。应先核对角色真实任务进度，不能以进入房间、跳过教程或前序任务目标剩余为 0 代替 3149 的解除隐藏条件。

静态依据为配套 PVF SHA-256 `C54B5AE9845E068D6AB9F5EC03CF2B6D5984DABC3539ACF9231384CEF8DB8348` 与去保护客户端 SHA-256 `AF04467894364A0224C6CB9ADC4C1A89663E6DCC9191C813A067B46A6CB4507E`（映像基址 `0x140000000`）：RVA `0x4f5b5a0` 装载默认隐藏名单，`0x2ffd460` 消费任务可见性配置，`0x4f5e2a0` 解除隐藏并刷新城镇对象。原始分析与角色现场材料保留在仓库外；静态条件核对不代表完成 3149 后的游戏内显示已验收。若已满足条件仍不显示，应继续核对任务投影与客户端消费，不直接强制生成 NPC 或补写任务完成记录。

新增城镇先确认资源路径、区域与门/返回定义、请求和客户端消费者；明确碰撞是否已验证。不要仅增加允许ID就宣称城镇可用。协议见[Town](../Protocols/Town.md)。

TEST.bat --suite basic覆盖独立向量、真实TCP、重复语义、事务、替换、断线及重启。full（显式外部证据）验证实际资源，full回放原始帧；每条新路线单独观察客户端操作和画面，保存实际输入版本及对应事件。
