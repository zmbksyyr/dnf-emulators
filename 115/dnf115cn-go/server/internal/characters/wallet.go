package characters

import (
	"encoding/json"
	"fmt"
	"os"
)

// Wallet 是本地没有支付渠道时由服务端给出的货币余额(点券/代币券/积分这类,金币另有钱包表)。
// 数值放在 server/configs/local-wallet.json 里,不写进代码。
//
// Probe 是"打标探针":货币行的格位含义已实测不成立(补 slot=1..6 的行会被客户端当成物品
// 放进快捷栏,货币目录仍全是 0),所以这些余额只可能来自角色信息包 —— UserInfo 探针把
// 若干零区里的 u32 分别填成互不相同的数字,进游戏看货币目录显示哪个数即可定位字段。
// 定位完改成正式字段,Cera 等字段就从配置读,探针随即撤掉。
type Wallet struct {
	Note       string          `json:"note"`
	Cera       uint32          `json:"cera"`
	Token      uint32          `json:"token"`
	HappyToken uint32          `json:"happy_token"`
	Points     uint32          `json:"points"`
	Probe      []WalletRow     `json:"probe,omitempty"`
	UserInfo   []UserInfoProbe `json:"userinfo_probe,omitempty"`
	ListProbe  []ListProbeRow  `json:"list_probe,omitempty"`
	// CeraShopAckProbe 是 CMD64(商城购买)应答的打标探针:每条是十六进制正文,登录后
	// 按顺序当成 kind=1/id=64 一个包一个包地发给客户端。用它可以在**不需要真人购买**的情况下
	// 判定应答形状 —— 客户端读到包尾会立即回报 CMD217(正文 = 标志 + 命令号 + 6 个 0),
	// 把回报时间与服务端发包时间对齐,就知道哪一条形状是错的。定位完把配置清空即失效。
	CeraShopAckProbe []string `json:"cerashop_ack_probe,omitempty"`
	// CeraShopNoticeProbe 是 NOTI64(id 64 的**通知**处理器 0x14575FBB0)的打标探针:读取序为
	// `u8,u8,u8,u8,文字,u32,u8`,处理里把文字塞进一个公告/消息控件。商城购买后弹窗"正在购买,
	// 请稍候"很可能就是等这条"结果消息"。同样只在登录时按配置逐条发,定位完清空。
	CeraShopNoticeProbe []string `json:"cerashop_notice_probe,omitempty"`
	// CeraShopNotifyProbe 是"通知打标"探针:元素形如 `"id:hex"`(例如 `"29:"` = 空正文的
	// NOTI29)。服务端每收到一次客户端的 CMD63(点券余额心跳)就按顺序发一条 —— 用来验证
	// "哪条通知会让客户端把那个等待弹窗收掉"(购买按钮/发送器显示的是客户端通用的
	// 忙等弹窗 0x144FB7E30,而它的隐藏点挂在若干通知处理器上)。定位完清空。
	CeraShopNotifyProbe []string `json:"cerashop_notify_probe,omitempty"`
	// CeraShopAvatarEntryProbe 打开"进游戏时把空间 1(装扮栏)已存时装按 id 14 推给客户端"。
	// 依据:2026-09-17 实测客户端装扮栏显示 0/120,而隔离库里已有 4 件 —— 登录时客户端收不到
	// 空间 1 的条目。**默认关闭**:入口发错形状会让客户端在进游戏那一刻就卡住
	// (历史上 212+8 与纯 212 都在入口崩过),比"看不到时装"更糟。
	// 2026-09-17 v88 起行形状按客户端读序取真值(224 字节/行 = 212 + 两段空块 + u32),
	// 打开后请核对 events.jsonl 里的 avatar_restored 包长(1 行 = 227 或列表体 229)。
	CeraShopAvatarEntryProbe bool `json:"cerashop_avatar_entry_probe,omitempty"`
	// CeraShopAvatarEntryDelay 是"进游戏"到"投递装扮栏存货"之间的等待秒数(默认 0)。
	// 为什么有它:入口序列里推行会让客户端在进游戏那一刻 `0xC0000409`(容器还没建好),
	// 所以投递挪到进游戏之后;但 0 秒仍几乎是同一瞬间,给一点等待让世界先落定更稳。
	// 上限 120 秒,越界按配置错误拒绝(不猜、不截断)。
	CeraShopAvatarEntryDelay int `json:"cerashop_avatar_entry_delay,omitempty"`
	// CeraShopAvatarCapacityProbe 打开"进游戏时先发 id 13 的空间 1 容器行"。**默认关闭**,
	// 且与上面的存货投递分开:2026-09-17 实测把该行的 u16 误填成 120(基础容量,而它是
	// **扩展等级**)后客户端一进游戏就 `exit=0xC0000409`;分开才能在入口一次只试一条。
	CeraShopAvatarCapacityProbe bool `json:"cerashop_avatar_capacity_probe,omitempty"`
	// CeraShopAvatarRowMode 决定空间 1 的行形状:"full"(默认)= 212 + 两段长度前缀块 + u32
	// = 224 字节(按客户端 `0x145E50B70`/`0x145E50BB0` + `0x145F17180` 的读序取证),
	// "ext0" = 212 + u32 = 216(修正前的形状,少 8 字节),"plain" = 纯 212(少 12 字节)。
	// 后两种只作 A/B 对照 —— 客户端原生游标复验已判它们 overrun。
	CeraShopAvatarRowMode string `json:"cerashop_avatar_row_mode,omitempty"`
	// CeraShopAvatarChannel 选投递通道:"id14"(默认,NOTI14 增量)/"id13"(NOTI13 列表体)。
	// 三次实测 id14 的存货行都被客户端在 51~54 毫秒内以 0xC0000409 拒绝,所以留这条把
	// 参考实现用的 id13 列表体也试到(见 cmd/channelprobe/entry.go 的 avatarChannel 注释)。
	CeraShopAvatarChannel string `json:"cerashop_avatar_channel,omitempty"`
	// CeraShopAvatarRowLimit 限制一次推几行时装(0 = 全部)。**默认 0**;用于分辨
	// "同一模板重复多行导致客户端越界"这一假设(购买那次被接受的投递只带一行)。
	CeraShopAvatarRowLimit int `json:"cerashop_avatar_row_limit,omitempty"`
	// CeraShopAvatarActorDetailRefresh 打开"**场景就绪之后**再补发一次带装备段的
	// 角色信息包(kind 0 / id 2)"。**默认关闭**。
	//
	// 为什么要有这条:v94 把已穿时装塞进入场那一刻的 actor_detail 装备段,客户端进游戏后
	// 心跳全停(见 docs/BUG清单.md DNF-090)。同版本的参考实现(90CN,`dnfbridge`)对这条
	// 包的处理写得很直白 —— `game_select_scene_entry.go` 里 userinfo 在选角阶段被
	// **deferred**,理由是 `selected_userinfo_refresh_waits_for_enter_scene_state`,
	// 另有一类包标注 `client_crashes_when_sent_before_enter_scene_state`;真正带装备段的
	// "mode 1" 正文由 `game_select_scene_userinfo.go` 的
	// `sendSelectedSceneUserInfo23Mode1Only` 在**城镇落点 op23 之后**才发一次
	// (`selectedUserInfoRefreshSent` 保证只发一次),注释还写明"角色自己的容器子集要先于完整
	// mode1"。但 v99 取证已推翻"只是发得太早":旧139字节行缺少
	// 145842d20 的 u16 与 1455f41c0 的 u8,真机第二行开始错位。
	//
	// 本机沿用同一条时间线:入场那份 actor_detail 的装备段仍留空(与 v95 一致),
	// 由 `refreshWorn` 那条腿(城镇落点 NOTI23 / 首条 CMD35 / 2.5 s 兜底都是在场景就绪后)
	// 先补完整装备快照,再发 NOTI14 重登记比较表;穿脱时装成功后即时刷新。
	CeraShopAvatarActorDetailRefresh bool `json:"cerashop_avatar_actor_detail_refresh,omitempty"`
}

// ListProbeRow 是往某个列表类型里发一条货币行的打标探针(货币行可能属于别的列表类型,
// 而不是主背包——主背包里补行会被当成物品)。
type ListProbeRow struct {
	List   uint8  `json:"list"`
	Slot   uint16 `json:"slot"`
	Amount uint32 `json:"amount"`
	Guess  string `json:"guess,omitempty"`
}

// WalletRow 是库存快照探针的一行:格位 0 是货币行,模板号区分是哪种货币
// (0 = 金币,已实测;1..6 待打标确认)。
type WalletRow struct {
	Slot     uint16 `json:"slot"`
	Template uint16 `json:"template"`
	Amount   uint32 `json:"amount"`
	Guess    string `json:"guess,omitempty"`
}

// UserInfoProbe 是在角色信息包里按偏移打标的一条探针。
type UserInfoProbe struct {
	Packet string `json:"packet"`
	Offset int    `json:"offset"`
	Amount uint32 `json:"amount"`
	Guess  string `json:"guess,omitempty"`
}

func LoadWallet(path string) (Wallet, error) {
	var w Wallet
	raw, e := os.ReadFile(path)
	if e != nil {
		return w, e
	}
	if e = json.Unmarshal(raw, &w); e != nil {
		return w, fmt.Errorf("wallet config: %w", e)
	}
	for _, row := range w.Probe {
		if row.Amount == 0 || row.Slot != 0 {
			return w, fmt.Errorf("wallet probe row %+v must use slot 0 (the currency row)", row)
		}
	}
	for _, probe := range w.UserInfo {
		if probe.Packet != "actor_basic" && probe.Packet != "actor_detail" {
			return w, fmt.Errorf("wallet userinfo probe names an unknown packet %q", probe.Packet)
		}
		if probe.Offset < 0 || probe.Amount == 0 {
			return w, fmt.Errorf("wallet userinfo probe %+v is out of range", probe)
		}
	}
	for _, probe := range w.ListProbe {
		if probe.Amount == 0 || probe.Slot > 8 {
			return w, fmt.Errorf("wallet list probe %+v is out of range", probe)
		}
	}
	if w.CeraShopAvatarEntryDelay < 0 || w.CeraShopAvatarEntryDelay > 120 {
		return w, fmt.Errorf("wallet cerashop avatar entry delay %d is out of range (0..120 seconds)", w.CeraShopAvatarEntryDelay)
	}
	return w, nil
}
