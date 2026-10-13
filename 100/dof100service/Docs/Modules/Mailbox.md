# 邮箱与同账号寄信

邮件复用 `LocalCharacter.Gameplay.Mailbox`、现有普通资产模型和 `GameSession` 串行 owner。玩家寄信入口为 [LocalPlayerMailExecutor](../../Server/src/Serve100.Game/LocalPlayerMail.cs)，共同提交在 [SqliteStateStore.PlayerMail](../../Server/src/Serve100.Infrastructure/Storage/SqliteStateStore.PlayerMail.cs)。没有独立钱包、背包或 UID 登记数据库。

## 玩家寄信

仅支持当前本地账号内的其他角色，发送者须达到 5 级；拒绝寄给自己、陌生角色、特殊收件人和非零模式。姓名按 CP936 限制为 19 字节，正文至多 510 字节/255 个 UTF-16 单元。历史邮件继续按原保存格式读取，不因新的请求限制截断存档。

每封至多 10 个不同普通背包槽的附件，请求的模板和数量须与完整当前实例一致。预热资源明确允许 Free/Account、实例未绑定、无锁定/期限/detail 的普通附件；Sealed/TradeLimit 的封印及剩余交易次数没有完整 typed 对应关系，暂明确拒绝。资格检查不能通过任意 Raw119 偏移补字段。附件保留冻结模板、属性及核心；整件寄出保留源 UID，部分寄出在共同事务内为拆出的部分分配一个新 UID。

无附件基础邮费 100 金币；有附件每件 1,000 金币。另收寄送金币的 5%（向下取整，上限 10,000）。金币发送额度为每天 `10,000 × 等级²`，按北京时间 06:00 划日，已发送数量保存在角色 Gameplay。发送前核对邮费、寄出金币、收件角色等级的金币上限以及邮箱容量；附件、扣款、额度、收件邮件在同一次事务提交。未领取金币属于邮箱，领取时再次按实际余额检查携带上限。

规划基于完整账号/双方角色/资产快照； writer 内重新核对 owner、epoch、账号资产版本与双方 revision，复验预热的资源政策。更新双方角色并重读完整结果后才允许提交。准备失败、取消或已知提交失败共同回滚；未知 COMMIT 保留原异常并停止 owner，由重连读取持久化事实。

同连接只缓存最近成功寄信的完整请求及提交后双方/账号版本；相同请求立即重发时返回原结果。换角、重连、版本变化后失效。帧 sequence 不是长期业务身份，不据它永久去重；提交后发送失败不会再次寄信。

## 邮件展示、管理与未读

mail/claim ID 保留完整正 63 bit 身份，不套参考包的低位掩码，也不重排历史 ID。一次投递的稳定指纹包括发送人、标题、正文、金币和有序完整附件；生成时间不参与指纹。系统 delivery key 同内容重投返回原邮件，不同内容拒绝；删除仍保留历史邮件及 delivery receipt。

普通邮件每页展示创建时间最早的 20 封，并按创建时间倒序排列，ID 用于同时间排序；已收藏邮件全部保留展示。状态修改只接受当前展示页的身份，领取不能跨越未展示页。状态2为已读、3为收藏、0为删除；未领取资产时禁止删除。新增收藏上限 10 封，历史超过上限的收藏仍可读取。活动邮件上限 100、摘要上限 255；历史删除邮件不物理清理，不给旧信补推测的到期时间。

96 返回尚未加载数量；97 按原生单包 U8 计数分包，保持一封邮件的摘要完整。正文/姓名只在协议投影时按原生字节上限安全截断，不回写存档。纯文字邮件不伪造附件领取条目。未读状态基于全部活动未读 ID 的摘要，能发现比现存 ID 小的新信；99 仅在成功发送后更新本会话的基线。首次进城重置基线，打开邮箱不会重复弹正数报警，领取/阅读后的清零只发送一次。

## 附件领取与自动合堆

领取批次的所有附件和金币共同规划；任一容量、重量、金币或资格检查失败，整批保留。堆叠须完整模板、typed 属性、Raw119 和 detail 相同，仅合入已开放的背包格。合入目标保留目标 UID；有余量时保留附件源 UID 放入空格，全部吸收时源 UID 退休。

领取收据记录完整源附件、claim/mail 身份、目标 UID/数量变化和余量。writer 核对它与实际变更，保护已消耗源身份，拒绝重造源 UID。重复领取不能增加数量；角色金币、背包、claimed 状态与收据在同一事务保存。携带和容量规则见 [Assets](Assets.md)。

提交层保留既有投递收据、邮件全文及完整附件，已读/删除/金币领取/附件领取标志不能回退。不能通过覆盖历史profile把已领金币重新变为未领；校验同样覆盖纯金币邮件和旧版无合堆收据的历史邮件。

## 协议依据与验证边界

匹配客户端发送函数 `4031070..40312EC`：94 单附件、315 多附件（金币后 U8 数量），字段为 `Block(name)/U32 gold/[U8 space/U16 slot/U32 template/U32 count]/Block(body)/U32 special/U8 mode`。324 查询为 `Block(name)/U8 mode`，发送函数 `4029580..402968F`。严格解析完整包体，不猜测参考包的额外填充。

97 管理消费者 `40376F0` 保留 U64 身份，物品预览消费者 `342C660` 使用独立 153 字节核心；不能拿完整背包的 119 字节适配替代。强化预览来自核心 byte10；96 的原生有符号计数限定为 0..32767。请求与回应详见 [Protocol](../Protocol.md) 和 [LocalPlayerMailPackets](../../Server/src/Serve100.Protocol/LocalPlayerMailPackets.cs)。

依据绑定去保护客户端 SHA256 `AF04467894364A0224C6CB9ADC4C1A89663E6DCC9191C813A067B46A6CB4507E`，并与当前客户端/启动器交叉核对。本机 REA/Ghidra 因 JDK21 与 Node 版本不足未运行成功，采用匹配原始字节与反汇编证据，原始材料保存在仓库外研究目录。

[PlayerMailTests](../../Server/tests/Serve100.Tests/PlayerMailTests.cs)、[MailboxManagementTests](../../Server/tests/Serve100.Tests/MailboxManagementTests.cs)、[CommerceIntegrationTests.PlayerMail](../../Server/tests/Serve100.Tests/CommerceIntegrationTests.PlayerMail.cs) 使用合成资源、独立 SQLite 和 loopback TCP，覆盖共同事务、失败恢复、协议与合堆身份。自动验证不代表原生 UI 通过；游戏内寄信、分页、未读提醒和领取反馈由用户验收，当前为 NOT_OBSERVED。
