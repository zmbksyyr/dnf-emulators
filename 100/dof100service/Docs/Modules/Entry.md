# 本地账号与角色合同

账号的游戏设置是持久化字节值；共享资产和玩法事务比较账号快照时按设置内容比较，不能按 `ImmutableArray` 底层对象身份判断会话失效。实际设置内容变化仍使旧快照校验失败。转职回归覆盖保存372字节设置后提交、回滚、重试和重连。

入口：[LocalEntryModule](../../Server/src/Serve100.Host/LocalEntryModule.cs) → [LocalEntryExecutor](../../Server/src/Serve100.Game/LocalEntry.cs) → [SqliteStateStore.LocalEntry](../../Server/src/Serve100.Infrastructure/Storage/SqliteStateStore.LocalEntry.cs)。字节在[LocalEntryPackets](../../Server/src/Serve100.Protocol/LocalEntryPackets.cs)。

## 行为与owner

当前只提供local账号；游戏连接入场取得新owner Guid和epoch，替换旧会话并等待旧owner结束。频道握手状态属于同一GameSession的ChannelHandshakeState。角色状态由LocalAccountSnapshot持有，不能在Handler另缓存一份在线角色。

阶段为Authenticated、CharacterList、Selected、TownLoading、TownReady、Exited。角色最多32个，显示索引与storage_slot分别处理；名称使用严格GB18030字节长度和Game名称规则，重复键只折叠ASCII。职业范围与实际资源模板共同决定可创建条件。未知创建选项拒绝，不假定所有职业初始化、背包、技能和任务已存在。

客户端游戏选项197由当前账号owner保存完整372字节快照，包含普通攻击连发开关。确定COMMIT后发布到账号快照；相同内容只核对持久owner，不重复写入，也不发送未经证实的成功ACK。新连接在登录成功包后通过173恢复已保存选项；没有保存记录时保留客户端原默认值。配置按本服local账号共享，换角色及重启不会丢失，不修改角色revision、资产或攻击规则。其他快捷键/快捷聊天保存包尚未接入，本项不代表它们已持久化。

创建从实际模板生成保存属性及资源hash。选角、位置和退出以存档为准；资源变化不默认重算玩家属性。账号lease和角色revision约束保存，旧owner不能覆盖新登录数据。

普通男神枪手（job2）创建已接入本版实测的12字节选项尾，与job0的已知尾一致；仍从job2实际资源模板初始化，不因创建画面的职业预览直接授予转职或觉醒。姓名检查692只检查名称资格，创建5还检查职业模板及选项；未知选项仍拒绝。重名保护在实际创建事务中再次校验，不能用先前名字可用的结果替代。

## 接口与事务

ILocalEntryStore定义初始化、查询、PrepareLogin、PrepareCreate、PrepareSave和ReleaseOwner。prepared write拥有连接/事务及Proposed快照；GameSession确定COMMIT后一次发布，Host随后组织回复。提交后发送失败，重连读取已提交结果；未知COMMIT退休该owner并保留原异常。

存储表为local_entry_accounts和local_entry_characters，结构维护见[Storage](Storage.md)。跨模块新增货币或物品时需复用同一次业务事务，不能在成功回复后再补写资产。

## 决斗场选择入口

城镇就绪、没有活动副本的当前角色可请求195读取决斗场选择前置数据。读取经过原会话队列及持久化owner核对，不保存角色、不改变场景；重复点击逐次回应。本地尚无决斗记录或按类型覆盖项，返回零值和空覆盖表，随后由原生客户端继续选择入口。未选角或城镇加载中返回客户端已确认会抑制打开的error21；旧owner或坏包沿现有错误边界退出。

目录发布普通19/type22、自由501/type13、排位252/type8，复用匹配脚本中的真实行并分别绑定独立游戏端点。默认端口为10019、10501、10252，追加端口可用Server:AdditionalGameChannels按频道ID配置；测试的GamePort=0时均动态绑定。所有监听复用TcpServer的连接配额、关闭等待及原账号owner，不另建在线状态。客户端按IP/port反查频道，因此不能把三行指向同一端点。

两种决斗频道要求角色达到50级。排位252发布脚本中的等级范围统一为本服50–100级；匹配源资源仍含旧上限90，只在发布副本替换等级字段，保留原文件及其他字段。客户端登录后自动选角也会检查此范围，旧上限会使100级角色连上排位端口后不再发送C4。更新后需重新启动客户端以重新获取频道脚本。

新连接登录携带对应原生type，并允许客户端直接发送C4恢复缓存的角色索引，无须先C8；仍校验当前owner、角色存在和revision。两种频道初始落点均使用本服资源允许的town10/area0、474/234；排位area4是风铃AI选择窗口，不能将它当作普通大厅初始位置。决斗场景只做会话投影，角色存档位置、返回点、资产与revision不改写；退出或断线沿原lease释放，返回普通频道恢复普通选角流程。

LocalChannelState由同一个GameSession持有，并记录大厅当前坐标。决斗同步后账号仍保持Selected，防止商店、普通城镇转移及副本命令借入场写入普通角色数据。就绪后的35位置和623移动沿原owner队列核对持久lease、方向字段及当前决斗区域的资源范围，只更新频道内存坐标，不写普通城镇位置、返回点、角色revision或资产，也不发送未经证实的ACK。未选角、未就绪、越界或旧owner仍拒绝；换角及返回列表清除大厅坐标。重复同步使用当前大厅坐标，不把角色拉回初始落点，不重复保存。

普通玩家对战范围到频道及大厅入场，初始空房间列表如实为零；未接入玩家房间、匹配、段位与奖励结算。单人AI决斗的独立范围见下节，不代表完整多人PvP。195和切换字段及消费者见[Entry协议](../Protocols/Entry.md#决斗场选择前置195)；客户端UI由用户验收，自动验证不代表完整PvP可用。

## 单人AI决斗

排位决斗频道的普通C36换区使用town10内部PVF有向道路：风铃房间area4下方出口通往酒馆area1，酒馆可返回area4或经出口到area0。AI按钮的固定落点10/4、550/300仍作为独立快捷入口，从合法的town10区域使用。普通出口检查源区域、目标区域、等级及资源条件，不允许跨town或未声明的捷径；战斗房间尚未退出时拒绝换区。成功和紧邻重复请求均发送N23→N24，仅更新当前LocalChannelState，不写普通城镇位置、角色revision或资产。重复请求须仍停在上次落点并匹配原来源，且重新核对路线资格。出口碰撞矩形沿用城镇模块现有边界，未由服务端核验；客户端实际画面由用户验收。

入口为排位252大厅底部AI决斗按钮：C36移到town10/area4、550/300，由原生风铃窗口选择难度，再通过C50创建mode10房间。仅接受资源允许的该目标、当前大厅来源和已接受请求的原地重放；自由频道、错误来源及战斗中转移拒绝。普通城镇转移规则保持独立。账号仍为Selected，频道投影独立保存当前位置及最后一次入口转移，不改存档位置。

[LocalArcadeModule](../../Server/src/Serve100.Host/LocalArcadeModule.cs)将C50/52/1279交给[LocalArcadeExecutor](../../Server/src/Serve100.Game/LocalArcade.cs)。同一GameSession持有至多一个LocalArcadeState，记录owner/epoch/角色、房间、难度资源快照、当前回合及最后一次完成上报。无后台任务或第二套在线状态；退出关闭房间，选角、返回列表和退出账号清空状态，断线随原owner回收。每次请求经过原队列并读取持久lease；旧owner、非排位入口、等级不足或禁用ClientDelegatedCombatEnabled拒绝。

开局发建房成功和房间通知，复用客户端原生Arcade引擎选择APC、执行AI、命中、死亡、复活、下一轮及结果界面。服务端校验资源允许的对手、总轮数、开始/完成顺序和胜负，完整重复上报不再改变状态；未开始、对手不符和乱序拒绝。C50活动中相同请求只确认、不重启；本局结束后再次开始分配新房间并删除旧房间。C52退出清座位后删房。战斗期间普通同步不重置场景，位置上报不覆盖记住的大厅位置。

[LocalArcadeCatalog](../../Server/src/Serve100.Infrastructure/Resources/LocalArcadeCatalog.cs)在启动时冻结PVF的arcadeinfo、职业列表和APC定义，处理原生固定回合、职业随机池及默认随机池，查询阶段不再解析资源。三个难度分别5/6/7轮，原生可复活次数99/6/3；空职业定义使用默认池，重复固定回合保留首项。当前资源共288种职业/转职/难度组合、149种有效对手；复活次数由原生本地战斗执行。房间使用实际存在的pub地图50036。

本服采用无永久消耗、无资产奖励的本地AI练习规则，不扣金币或存档复活币，不增加经验、金币、决斗积分或段位。上报来自受信本地客户端，不构成服务端权威战斗验证；隐藏新手匹配mode9、训练任务2674/2678的复制角色流程不属于普通AI入口。普通AI及风云崛起训练房间共用此会话owner；任务训练80/81/82和组合练习的资格、永久阶段与奖励见[任务](Quests.md#风云崛起第35步)。真实客户端UI仍为NOT_OBSERVED。

自动回归覆盖三档TCP建房/回合/退出、重复、失败后重试、非法参数、禁用委托、普通频道拒绝、换角清理和旧owner取消，以及角色数据零写入。实际资源用例从full选择ArcadeResourceTests。用户游戏验收：点击AI决斗出现难度窗口，各档出现可行动AI并完成胜负/下一轮，失败后重试及中途退出能返回；普通频道重进后角色位置和资产保持原值。字节与证据见[AI决斗协议](../Protocols/Entry.md#单人ai决斗)。

## 依赖与验收

需要匹配频道脚本、PVF及该封装的外部profile；玩家模板字段由资源provider校验。协议与通知顺序见[Entry协议](../Protocols/Entry.md)。入口修复用TEST.bat --group entry及受影响用例；框架/存储变化扩展实际依赖边界，实际资源联调从full选择对应用例，原始兼容另需显式外部证据。完整套件按需要选择。客户端UI另行记录，缺失观察保持NOT_OBSERVED。

当前不提供公网认证、完整职业成长、角色删除或完整资产模块。对31接受任务请求只实现有依据的拒绝边界。

角色快照现可包含一把已保存普通武器，列表、城镇和副本投影复用它，见[装备](Equipment.md)；这不代表背包和穿脱已实现。
