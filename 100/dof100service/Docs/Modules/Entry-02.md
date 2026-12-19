# 本地账号与角色合同（第 2/2 篇）

> 返回索引：[Entry.md](Entry.md)

## 城镇互见与普通组队

仅当 `Gameplay:LocalAccountEnabled`、`Server:NativeGameCodec=true` 且 `Party:Enabled`（默认 true）同时成立时启用；旧兼容/未适配原生 codec 的单机路径不创建在线世界，单人登录、选角、进城、副本和 Oculus 单成员队伍流量保持不变。`LocalPartyWorld` 是 Host 侧跨会话瞬态的唯一 owner，只保存在线连接、频道/城镇/区域、角色投影与普通队伍关系；角色、资产、任务、副本、持久 lease 仍归各自 `GameSession` 串行队列与存储 owner，世界不落库。

### 在线世界与互见

只在城镇频道（19）注册连接；同一频道、同一 `town/area` 的已就绪角色互相可见。`Party:PublicAreas` 留空表示所有城镇区域均公开；填写 `town/area` 列表后仅公开区域互见，同队成员在非公开区域仍保留队伍身份。进入/切区/回城时，在本人既有 `0/2`、`0/23`、`0/24` 之后向本人补发同场景他人的 `0/2` Mode0 与 `0/23`，并向他人补发本人投影；离开/断线/返回选角时向仍认识该 actor 的玩家发送 `0/6`。`0/24` 仍是单 actor 16B，不改为全员列表；队友通过 `0/23` 加入场景。`C35`/`C623` 保存成功后向同场景玩家广播 `0/22`（actor + 原始 7 字节 x/y/grid/speed）；失败、回放或非城镇移动不广播。`C36`/`C1418` 成功切区后重复同一替换流程；旧区域非队友收到 `0/6`，新区域收到 `0/2`+`0/23`，队友跨区保留身份与名册但不显示对方 actor，进入同区域后再补 `0/23`。

进入副本（已接受的 `C16` Loading/Ready）时从城镇场景隐藏 actor（向观察者发 `0/6`），保留队伍名册与身份；结算退出后客户端用真实 `C35` 城镇位置确认时重新加入原城镇场景。断线/顶号/切角/退出会撤销场景与队伍关系；同账号新连接准入前先撤销旧会话的在线世界身份，旧 `ClosedAsync` 不会误删新连接。队伍关系绑定连接代际，断线即离队，不自动回队。

### 普通队伍

支持 2–4 人城镇队伍：`C10` 邀请/菜单、`C11` 接受/拒绝、`C12` 建队/重放、`C13` 退队、`C14` 踢人、`C121` 转队长、`C166` 刷新血蓝、`C17` 队伍/区域聊天。邀请可由无队者发起（隐式建队，`0x6000` 起分配队伍索引）或由队长向无队者发起；也支持无队者向队长申请加入（锚点为被邀请的队长）。同一邀请 1 秒内重放只回 ACK，不重复弹窗；邀请 30 秒过期（`Party:InvitationSeconds`）。`C12` 单人建队仍由 `LocalOrdinaryParty` 维护既有单人字节与回归：`Party.Id` 沿用角色 ID，单人 `C12` 仍发送既有 70/74B `N9`；`C12` 登记到在线世界后可直接被邀请扩为多人，多人名册改由世界发布。`C12` 仅在队长且设置一致时允许重放/改组；隐式单人队可被正式建队替换，多人隐式队拒绝改组。`C13` 由既有 `LocalPartyLeave` 先完成会话 lease、城镇/副本阶段与 Game 状态校验；多人或隐式队由世界发送 `ACK13`、`N9 kind3` 并发布剩余成员，单人 `C12` 队仍由旧路径发 `N9 kind3` 后清理世界登记。踢人仅队长可操作，被踢者先收 `0/10 [slot,0]` 再收 `N9 kind3`；转队长更新名册 tail 的队长槽位，不单独回复 ACK；队长离队/断线后由最低槽位成员接任；队伍减至 1 人保留原队伍索引与槽位并继续发 `N9`/`N153`，减至 0 人解散并释放中继端口。

多人名册使用 `0/9` 的 `57+13n`（非零标题预设）或 `61+13n`（style0）布局；成员行 13 字节（slot/actor/状态位），队长槽位在成员列表后的 tail[2]，队员状态由 `0/153`（每行 6B）给出。当前血蓝条使用初始 100%、status 0，不跟随战斗伤害实时变化。`C17` mode2 仅发给队伍成员；mode0/3 发给同场景玩家（含本人）；不落库。`0/11` 与 `0/26` 只在存在服务端 UDP 中继且队伍不少于 2 人时发送。

多人队伍普通副本（参考 115cn `Cn115PartyRun` 与其成品服抓包结论）：只有队长可以 `C15`/`C16`，队员选图/进图回既有失败体并发 `N488`“只有队长可以选择副本”；智慧、红宝石、风暴航路、阿巴顿等特殊副本对多人队伍拒绝，比武大会由队长单人进入。队长 `C16` 提交并渲染后，`LocalPartyWorld.StartPartyDungeonAsync` 让城内就绪的队员各自持有一份同源运行：`LocalDungeonFollowCommand` 复制队长本次的副本定义、种子与怪物编号段（客户端之间按 actor 同步怪物），按队员自身疲劳扣费，`PartyMemberCount` 记全队人数；渲染为 `N27` + 既有进图包且不回 `ACK16`（与 Oculus 自动进图相同）。每个城镇连接持有一个串行信箱，跟随进图与重放都在该队员自己的路由上下文执行。`LocalPartyDungeonModule` 作为路由最外层：`C37` 在全员加载完成前扣住、到齐后统一重放；`C39` 击杀（Accepted）、`C45` 过房（RoomStarted）、`C46`/`C117` 结算确认由发送者处理后重放到其他已加载队员，经验、掉落与进度各自结算；重放带 `Forwarding` 标记不再转发。队员进副本时不再向同队队友发 `0/6`，保留彼此角色对象。翻牌（`C70`/`C71`）与座位、`PartyMemberCount` 对队长运行的回写尚未接入，待双号实测。查看他人装备/信息（`C8` mode3）、`0/2` Mode1 绑定投影、公会、跨频道组队、组队持久化/重连保留亦未接入。

### 外网 UDP 中继

100CN 不使用 115CN 的 `C2116`/`N2373`。`CHANNELINFO` 在 `Party:EnableUdp=true` 时追加 protobuf 字段 12（探测 IP）、13/14（两个 UDP 探测端口）、30001（重复探测 IP）；连接登录 `ACK1` 偏移 5 对城镇频道写入每连接非零且互异的 NoPack 路由键（非城镇频道保持旧固定值）。`C2S 1/2`（32B 路径回报）记录客户端上报的 NAT 类型/端口/MTU 并返回 16B ACK；`C2S 1/2` 的 NAT 类型暂不改变端点表，`0/11` 每行 `+16` 暂固定为 1（服务端中继），是否为客户端必需值待真机验证。

`LocalPartyRelay` 为每个有序成员对分配一个 UDP 端口（默认 `30000-30499`，`Party:RelayPortBase/RelayPortCount`），从真实 UDP 来源学习对端公网端点并校验来源 IP 等于该成员 TCP 远端 IP（`Party:RequireSameSourceAddress`，默认 true）；支持来源端口迁移与先到数据暂存。`LocalPartyUdpProbe` 监听 `Party:ProbeFirstPort/ProbeSecondPort`（默认 `12311/12312`），对单字节请求按原生字节序回显来源 IPv4/端口。`0/11` 每行 22B（actor、两份 IPv4、大端端口、routing key、NAT=1、MTU、百分比）；`0/26` 指定队长/中继 host 槽位；`0/11` 全队屏障先于任何 `0/9`。中继是四层转发，不解析或加密 NoPack 数据。

外网部署必须同时放通 TCP 服务端口与 UDP 探测/中继端口（默认 `UDP 12311-12312,30000-30499`）；Windows 主机模式由控制台防火墙入口追加同名 UDP 规则，云服务器还需在安全组/NAT 放通同一范围并保持端口映射不变。`Party:RelayAdvertisedAddress`/`Server:AdvertisedAddress` 必须是客户端可达的公网 IPv4；`LocalEntryPackets.Login` 与 `N11` 均使用该地址。若客户端实测证明 ACK1 偏移 5 不能改为动态路由键，可将 `Party:DynamicRoutingKey` 设为 false 回退为固定键（此时允许重复键，UDP 路由是否可用需实测）。

### 配置与验证边界

`Server` 配置示例：`"Party": { "Enabled": true, "EnableUdp": true, "RelayPortBase": 30000, "RelayPortCount": 500, "ProbeFirstPort": 12311, "ProbeSecondPort": 12312, "RelayAdvertisedAddress": "公网IP", "RelayBindAddress": "0.0.0.0", "PublicAreas": [], "InvitationSeconds": 30, "RequireSameSourceAddress": true, "DynamicRoutingKey": true }`。留空 `RelayBindAddress`/`RelayAdvertisedAddress` 时分别跟随 `Server:Address`/`Server:AdvertisedAddress`。`PartyWorldTests` 覆盖协议字节、N9 单/多人布局、互见/移动/切区/断线、邀请/应答/踢人/转队长/退队/聊天、N11/N26/N153 顺序、探测端口与中继转发；真实双账号 TCP 与游戏内邀请弹窗、队伍血条、UDP 连通性仍需用户实测，当前自动验证不代表客户端 UI 或完整组队副本通过。
