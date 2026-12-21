# 普通副本入口协议

实现：[LocalDungeonPackets](../../Server/src/Serve100.Protocol/LocalDungeonPackets.cs)；状态规则与范围见[Dungeon模块](../Modules/Dungeon.md)。所有整数小端，长度不含帧头。以下是匹配100客户端与当前固定启动器的线上格式，不能直接推广到未打补丁客户端。

NOTI37 基础正文为91字节，原生模式补5个零至96字节。开头依次为等级 U8、角色经验 U64、独立保留值 U32、两份 SP U16 和两份 TP U16。原生模式下，偏移59为熟练度等级 U32，偏移63为级内经验 U64。NOTI2 Mode1 的这两个字段分别在偏移7、11，角色经验在偏移28。角色经验满级上限为 5,317,313,722。SP偏移13/15，TP偏移17/19。原生RVA033FB3EB读取U64，当前资源兼容工具恢复该点的原生读法；旧87字节U32正文不再混用。NOTI28偏移4为真实难度U8，觉醒副本采用PVF明确指定难度，不能固定写0。

觉醒地图的敌对APC保留原 `[ai character]` 行号（`AiScriptIndex`），NOTI29类别普通为5、Boss为8；业务分类仍为普通0/Boss3。RVA05270131与03B6E8A6确认APC的Boss类别8，不能把AIC模板放进普通monster索引。地图monster行的 `[dummy]` 与 `[boss]` 是独立标记；0528AC2D写dummy字段后继续读取类型。NOTI29按原普通monster行号及Type3发送，03B74377/03B6F5C7再从地图资源读取dummy属性，无额外线上dummy字段。

## 分篇索引

> 原文按主题拆为以下各篇，每篇不超过 30KB；点击小节直接打开所在篇。

| 小节 | 所在篇 |
| --- | --- |
| [客户端请求](Dungeon-01.md#客户端请求) | [01](Dungeon-01.md) |
| [回复与通知](Dungeon-02.md#回复与通知) | [02](Dungeon-02.md) |
| [智慧柱子预备掉落通知](Dungeon-02.md#智慧柱子预备掉落通知) | [02](Dungeon-02.md) |
| [证据边界](Dungeon-03.md#证据边界) | [03](Dungeon-03.md) |
| [入场等级不足原生提示](Dungeon-03.md#入场等级不足原生提示) | [03](Dungeon-03.md) |
