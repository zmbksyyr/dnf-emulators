# 本地账号与角色合同

账号的游戏设置是持久化字节值；共享资产和玩法事务比较账号快照时按设置内容比较，不能按 `ImmutableArray` 底层对象身份判断会话失效。实际设置内容变化仍使旧快照校验失败。转职回归覆盖保存372字节设置后提交、回滚、重试和重连。

入口：[LocalEntryModule](../../Server/src/Serve100.Host/LocalEntryModule.cs) → [LocalEntryExecutor](../../Server/src/Serve100.Game/LocalEntry.cs) → [SqliteStateStore.LocalEntry](../../Server/src/Serve100.Infrastructure/Storage/SqliteStateStore.LocalEntry.cs)。字节在[LocalEntryPackets](../../Server/src/Serve100.Protocol/LocalEntryPackets.cs)。

## 行为与owner

当前只提供local账号；游戏连接入场取得新owner Guid和epoch，替换旧会话并等待旧owner结束。频道握手状态属于同一GameSession的ChannelHandshakeState。角色状态由LocalAccountSnapshot持有，不能在Handler另缓存一份在线角色。

阶段为Authenticated、CharacterList、Selected、TownLoading、TownReady、Exited。角色最多32个，显示索引与storage_slot分别处理；名称使用严格GB18030字节长度和Game名称规则，重复键只折叠ASCII。职业范围与实际资源模板共同决定可创建条件。未知创建选项拒绝，不假定所有职业初始化、背包、技能和任务已存在。

客户端游戏选项197由当前账号owner保存完整372字节快照，包含普通攻击连发开关。确定COMMIT后发布到账号快照；相同内容只核对持久owner，不重复写入，也不发送未经证实的成功ACK。新连接在登录成功包后通过173恢复已保存选项；没有保存记录时保留客户端原默认值。配置按本服local账号共享，换角色及重启不会丢失，不修改角色revision、资产或攻击规则。其他快捷键/快捷聊天保存包尚未接入，本项不代表它们已持久化。

创建从实际模板生成保存属性及资源hash。选角、位置和退出以存档为准；资源变化不默认重算玩家属性。账号lease和角色revision约束保存，旧owner不能覆盖新登录数据。

## 接口与事务

ILocalEntryStore定义初始化、查询、PrepareLogin、PrepareCreate、PrepareSave和ReleaseOwner。prepared write拥有连接/事务及Proposed快照；GameSession确定COMMIT后一次发布，Host随后组织回复。提交后发送失败，重连读取已提交结果；未知COMMIT退休该owner并保留原异常。

存储表为local_entry_accounts和local_entry_characters，结构维护见[Storage](Storage.md)。跨模块新增货币或物品时需复用同一次业务事务，不能在成功回复后再补写资产。

## 决斗场选择入口

城镇就绪、没有活动副本的当前角色可请求195读取决斗场选择前置数据。读取经过原会话队列及持久化owner核对，不保存角色、不改变场景；重复点击逐次回应。本地尚无决斗记录或按类型覆盖项，返回零值和空覆盖表，随后由原生客户端继续选择入口。未选角或城镇加载中返回客户端已确认会抑制打开的error21；旧owner或坏包沿现有错误边界退出。

目录发布普通19/type22、自由501/type13、排位252/type8，复用匹配脚本中的真实行并分别绑定独立游戏端点。默认端口为10019、10501、10252，追加端口可用Server:AdditionalGameChannels按频道ID配置；测试的GamePort=0时均动态绑定。所有监听复用TcpServer的连接配额、关闭等待及原账号owner，不另建在线状态。客户端按IP/port反查频道，因此不能把三行指向同一端点。

两种决斗频道要求角色达到50级。排位252发布脚本中的等级范围统一为本服50–100级；匹配源资源仍含旧上限90，只在发布副本替换等级字段，保留原文件及其他字段。客户端登录后自动选角也会检查此范围，旧上限会使100级角色连上排位端口后不再发送C4。更新后需重新启动客户端以重新获取频道脚本。

新连接登录携带对应原生type，并允许客户端直接发送C4恢复缓存的角色索引，无须先C8；仍校验当前owner、角色存在和revision。自由频道使用本服资源落点town10/area0，排位使用原生大厅要求的town10/area4，均为474/234。决斗场景只做会话投影，角色存档位置、返回点、资产与revision不改写；退出或断线沿原lease释放，返回普通频道恢复普通选角流程。

LocalChannelState由同一个GameSession持有，并记录大厅当前坐标。决斗同步后账号仍保持Selected，防止商店、普通城镇转移及副本命令借入场写入普通角色数据。就绪后的35位置和623移动沿原owner队列核对持久lease、方向字段及当前决斗区域的资源范围，只更新频道内存坐标，不写普通城镇位置、返回点、角色revision或资产，也不发送未经证实的ACK。未选角、未就绪、越界或旧owner仍拒绝；换角及返回列表清除大厅坐标。重复同步使用当前大厅坐标，不把角色拉回初始落点，不重复保存。

当前范围到频道及大厅入场，空房间列表如实为零；未接入创建/加入对战房间、匹配、战斗、段位与结算，不能视为完整PvP玩法。195和切换字段及消费者见[Entry协议](../Protocols/Entry.md#决斗场选择前置195)；客户端UI由用户验收，自动验证不代表完整PvP可用。

## 依赖与验收

需要匹配频道脚本、PVF及该封装的外部profile；玩家模板字段由资源provider校验。协议与通知顺序见[Entry协议](../Protocols/Entry.md)。入口修复用TEST.bat --group entry及受影响用例；框架/存储变化扩展实际依赖边界，实际资源联调从full选择对应用例，原始兼容另需显式外部证据。完整套件按需要选择。客户端UI另行记录，缺失观察保持NOT_OBSERVED。

当前不提供公网认证、完整职业成长、角色删除或完整资产模块。对31接受任务请求只实现有依据的拒绝边界。

角色快照现可包含一把已保存普通武器，列表、城镇和副本投影复用它，见[装备](Equipment.md)；这不代表背包和穿脱已实现。
