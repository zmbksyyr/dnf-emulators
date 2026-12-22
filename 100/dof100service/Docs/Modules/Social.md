# 好友与悄悄话

线格式见[社交协议](../Protocols/Social.md)。

## 持久化

`local_character_social`（local-entry 迁移 v37）：`owner_id`、`kind`（0 好友，1 黑名单）、`target_id`、`created`，主键 `(owner_id,kind,target_id)`，另有 `(target_id,kind)` 索引用于上下线通知。角色编号全局唯一，好友可跨账号；读名单时与 `local_entry_characters` 连接，取当前名字、等级、职业和 `gameplay_json.Progression.GrowType`，所以改名、升级后名单自动跟随。存储接口 `ILocalSocialStore`（Game），实现 `SqliteStateStore.Social.cs`。

关系是单向的：A 加 B 只进入 A 的名单，不需要 B 同意（与 A21 UnitedFriendSystem、act4 FriendService 相同，客户端添加成功分支直接入表，没有等待对方的窗口）。上限 50。

## 在线状态

在线 = `LocalPartyWorld` 中有当前角色、未关闭的 peer（城镇或副本都算），不入库。

- 角色进入在线世界（`EnterTownAsync` 角色变更）与离开（`RemoveFromSceneCoreAsync`：返回选角、断线、被同角色新连接顶替）在门内入队，单读者泵在门外按顺序交给 `LocalFriendService.OnPresenceAsync`。
- 上线：先给本人整表发 0/273；再给把他加为好友的在线角色发 0/274（频道）。下线：只发 0/274（频道 0）。处理时再核对一次当前在线状态，过期事件丢弃。
- 打开社交窗口（C1676）时整表刷新一次。

## 添加与删除

- 按名字（大小写不敏感的 `name_key`）全服查角色；找不到或加自己 → ACK290 失败 0x15；已满 → 4；已在名单 → 成功并整表刷新。
- 成功：ACK `01` + 0/273 子类型 1 单行（含当前在线频道）。
- 删除：ACK291 `01` + 0/273 子类型 2；不在名单 → 失败 0x15。

## 悄悄话

C17 模式 1 由 `LocalPartyWorldModule` 转给 `LocalPartyWorld.WhisperAsync`：按目标名在全服在线角色中查找（不要求同场景）。对方收到 0/65 模式 1；发送者收到模式 7 回显；对方不在线或不存在时发送者收到 0/65 状态 0x15（客户端显示带名字的不在线提示）。私聊内容不入库。

## 黑名单

`LocalBlacklistModule` 处理 C118 添加、C119 移除、C1530 改备注；整表在 C120 进城应答里带回，空名单时应答不变。

- 关系存在 `local_character_social` kind=1，双方都按账号生效：换角色仍有效，对方的其他角色也一起屏蔽。每个账号一行，上限 300。
- 备注存在账号文档 `native_account_doc` 的 `s9a1_blacklist_notes`。没有给 local-entry 加迁移，因为现有 `players.sqlite3` 不支持升级扩展表版本。
- 冒险团名是名单里的标识；没起名的账号显示“冒险团+角色编号”。
- 效果：被屏蔽的人发来的悄悄话（对方收到状态 0x4D）、普通/队伍聊天、喇叭、组队和交易邀请都不会送达。只挡这一个方向。

## 未完成

- 好友申请目录、冒险团页签。
- 游戏内两号实测：悄悄话回显、好友行在线显示、上下线提示文字。
