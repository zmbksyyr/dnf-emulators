# 本地账号与角色合同

入口：[LocalEntryModule](../../Server/src/Serve100.Host/LocalEntryModule.cs) → [LocalEntryExecutor](../../Server/src/Serve100.Game/LocalEntry.cs) → [SqliteStateStore.LocalEntry](../../Server/src/Serve100.Infrastructure/Storage/SqliteStateStore.LocalEntry.cs)。字节在[LocalEntryPackets](../../Server/src/Serve100.Protocol/LocalEntryPackets.cs)。

## 行为与owner

当前只提供local账号；游戏连接入场取得新owner Guid和epoch，替换旧会话并等待旧owner结束。频道握手状态属于同一GameSession的ChannelHandshakeState。角色状态由LocalAccountSnapshot持有，不能在Handler另缓存一份在线角色。

阶段为Authenticated、CharacterList、Selected、TownLoading、TownReady、Exited。角色最多32个，显示索引与storage_slot分别处理；名称使用严格GB18030字节长度和Game名称规则，重复键只折叠ASCII。职业范围与实际资源模板共同决定可创建条件。未知创建选项拒绝，不假定所有职业初始化、背包、技能和任务已存在。

创建从实际模板生成保存属性及资源hash。选角、位置和退出以存档为准；资源变化不默认重算玩家属性。账号lease和角色revision约束保存，旧owner不能覆盖新登录数据。

## 接口与事务

ILocalEntryStore定义初始化、查询、PrepareLogin、PrepareCreate、PrepareSave和ReleaseOwner。prepared write拥有连接/事务及Proposed快照；GameSession确定COMMIT后一次发布，Host随后组织回复。提交后发送失败，重连读取已提交结果；未知COMMIT退休该owner并保留原异常。

存储表为local_entry_accounts和local_entry_characters，结构维护见[Storage](Storage.md)。跨模块新增货币或物品时需复用同一次业务事务，不能在成功回复后再补写资产。

## 依赖与验收

需要匹配频道脚本、PVF及该封装的外部profile；玩家模板字段由资源provider校验。协议与通知顺序见[Entry协议](../Protocols/Entry.md)。入口修复用TEST.bat --group entry及受影响用例；框架/存储变化扩展实际依赖边界，实际资源联调从full选择对应用例，原始兼容另需显式外部证据。完整套件按需要选择。客户端UI另行记录，缺失观察保持NOT_OBSERVED。

当前不提供公网认证、完整职业成长、角色删除或完整资产模块。对31接受任务请求只实现有依据的拒绝边界。

角色快照现可包含一把已保存普通武器，列表、城镇和副本投影复用它，见[装备](Equipment.md)；这不代表背包和穿脱已实现。
