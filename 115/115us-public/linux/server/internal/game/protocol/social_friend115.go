// [115US-NEW:social-friend] 二开新增（上游基线无此文件）
package protocol

// 好友链路协议（NOTI1364/1365/1366 与 CMD1431/1432/1433/1434/1435）。
// 从官服抓包逐字节坐实的朋友子系统子集移植；好友分组（CMD1676/NOTI1682）在
// social_settings.go 已有实现，黑名单/跨服/代表名系列未随本文件移植。
//
// 上行编码注意：生产 CMD1431 的中文字段已确认 UTF-8；1365 下行沿用客户端全局
// 线路码页（wiretext：GBK，B-1 钉成 UTF-8 后随之翻转）。
// 未坐实的字段一律按同长度补零或按官服样本常量回填，绝不臆造语义。

import (
	"bytes"
	"encoding/binary"
	"fmt"
	"strings"
	"unicode"
	"unicode/utf8"

	"dfolan/internal/wiretext"
	"golang.org/x/text/encoding/simplifiedchinese"
)

// wireEncode 把内部 UTF-8 文本转成线路字节。无法表示时返回 nil，
// 调用方据此写空名字块（不猜、不塞替代字节）。
func wireEncode(s string) []byte {
	if s == "" {
		return nil
	}
	b, err := wiretext.Encode(s)
	if err != nil {
		return nil
	}
	return b
}

// wireDecode 把客户端发来的线路字节转成 UTF-8。空输入返回空串；非法序列按原字节保留
// （解码器通常只产生替换字符而不报错，这条分支基本不会走到）。
func wireDecode(b []byte) string {
	if len(b) == 0 {
		return ""
	}
	s, err := wiretext.Decode(b)
	if err != nil {
		return string(b)
	}
	return string(s)
}

// 没有字段级编码证据时，仅接受无损且唯一的 UTF-8/GBK 解释；
// 线路码页已钉成 UTF-8 时只接受 UTF-8 解释，不再要求 GBK 侧唯一。
func decodeSocialText(b []byte) (string, error) {
	return decodeSocialTextWithUTF8Evidence(b, false)
}

func decodeSocialTextWithUTF8Evidence(b []byte, preferUTF8 bool) (string, error) {
	if len(b) > 1024 {
		return "", fmt.Errorf("社交文本超过防御性字节上限")
	}
	validText := func(s string) bool {
		for _, r := range s {
			if unicode.IsControl(r) || r == utf8.RuneError {
				return false
			}
		}
		return true
	}
	u := string(b)
	utfOK := utf8.Valid(b)
	// UTF-8 控制字符不能回退为 GBK 绕过校验。
	if utfOK && !validText(u) {
		return "", fmt.Errorf("社交文本包含控制或替换字符")
	}
	if wiretext.UTF8() {
		if !utfOK {
			return "", fmt.Errorf("社交文本不是 UTF-8")
		}
		return u, nil
	}
	decoded, err := simplifiedchinese.GBK.NewDecoder().Bytes(b)
	encoded, encErr := simplifiedchinese.GBK.NewEncoder().Bytes(decoded)
	gbkOK := err == nil && encErr == nil && bytes.Equal(encoded, b) && validText(string(decoded))
	if utfOK && (preferUTF8 || !gbkOK || u == string(decoded)) {
		return u, nil
	}
	if utfOK && gbkOK {
		return "", fmt.Errorf("社交文本的 UTF-8/GBK 解释存在歧义")
	}
	if gbkOK {
		return string(decoded), nil
	}
	return "", fmt.Errorf("社交文本不是安全且可无损回编码的 UTF-8/GBK")
}

func readSocialName(p []byte, off *int, required bool) (string, error) {
	if *off < 0 || *off > len(p)-4 {
		return "", fmt.Errorf("社交名字长度字段截断")
	}
	n := uint64(binary.LittleEndian.Uint32(p[*off:]))
	*off += 4
	if n > uint64(len(p)-*off) || (required && n == 0) {
		return "", fmt.Errorf("社交名字长度越界或为空")
	}
	s, err := decodeSocialText(p[*off : *off+int(n)])
	*off += int(n)
	return s, err
}

func socialZeroPadding(p []byte) error {
	for _, b := range p {
		if b != 0 {
			return fmt.Errorf("社交请求填充区含非零字节")
		}
	}
	return nil
}

const (
	// AccountFriendInfoEmptySize 是 NOTI1364 空态的体长。
	AccountFriendInfoEmptySize = 8
	// AccountFriendRequestEmptySize 是 NOTI1365 空态的体长。
	AccountFriendRequestEmptySize = 8
	// socialTokenSize 是空态应答尾部那 5 字节 token 的长度（语义未坐实）。
	socialTokenSize = 5
	// friendInfoNameLead 是 NOTI1364 有好友时名字块之前的 12 字节，语义未坐实，补零。
	friendInfoNameLead = 12
	// friendInfoEntryTailSize 是 NOTI1364 每条好友记录之后的公共尾部核心长度：
	// `[5B 字段①][u32 字段②][7B 零][5B 戳]`。字段①/② 官服逐条变化但与内容无关，
	// 本实现补零。总长由「前置内容 + 21 + 补零到 8 的倍数」决定。
	friendInfoEntryTailSize = 21

	// friendRequestMark 是 NOTI1365 体首标记，8 条样本恒 0x01。
	friendRequestMark = 0x01
	// friendRequestFormEcho / Incoming 是体第 2 字节的形态标志。
	friendRequestFormEcho     = 0x01 // 发起者本机回执
	friendRequestFormIncoming = 0x00 // 被添加者入站申请
	// friendRequestSep 是 4B token 之后、第三个名字块之前的分隔标志，恒 0x01。
	friendRequestSep = 0x01
	// AccountFriendAcceptReplySize 是 s2c 1432 应答的固定体长（官服两次接受样本均为 32）。
	AccountFriendAcceptReplySize = 32
	// friendInfoGroupSlots 是 CMD1435 允许的分组号上限（与 1676/1682 的 8 槽一致）。
	friendInfoGroupSlots = 8
)

// friendRequestTailActor 返回 NOTI1365 条目 14B 尾部的前 8 字节（+0..+7）：
//
//	73 00 <roleTag 小端> <actorID 小端> 00 00
//
// 同一连接上，NOTI1364 在线形态的 5B 身份段与 NOTI1365 尾部的 +2..+3 逐字节相同，
// 两个包共用同一段「角色身份」。roleTag 的取值语义尚未坐实，由调用方传入本服务端
// 自己的角色标识，只保证每个角色不同、跨会话稳定、1364/1365 两处一致。
func friendRequestTailActor(actorID, roleTag uint16) [8]byte {
	return [8]byte{0x73, 0x00, byte(roleTag), byte(roleTag >> 8), byte(actorID), byte(actorID >> 8), 0x00, 0x00}
}

// friendRequestTailStampEcho / Incoming 是 14B 尾部 +8..+13 的 6 字节。官服里逐条变化、
// 每侧各自生成、同一 token 两侧不同，已排除「单调时间戳」：取值随帧 ts 不单调，且同一
// token 两帧逐字节相同，说明是申请创建时落定的存储值。编码无法确证，按官服同侧样本
// 常量回填（不补零）。
var (
	friendRequestTailStampEcho     = [6]byte{0x00, 0x3e, 0x07, 0x8a, 0xc7, 0x3c}
	friendRequestTailStampIncoming = [6]byte{0x00, 0xf7, 0xec, 0xaa, 0xaf, 0x39}
)

// socialListToken 是 1364/1365 空态体 off1..5 的 5 字节常量。语义未坐实，但不是补零：
// 官服三份抓包共 7 个空态样本恒为 3E 74 5E 7A 40。客户端好友子系统按它匹配列表应答，
// 「点开好友申请」触发的 CMD1677 → s2c 1364 若回全零会被判为无效、申请列表打不开。
var socialListToken = [socialTokenSize]byte{0x3e, 0x74, 0x5e, 0x7a, 0x40}

// AccountFriendInfoEmpty 构造 NOTI1364 空态（8 字节）：00 <5B token> 0000。
// 固定向量（7 个官服样本一致）：003e745e7a400000。
func AccountFriendInfoEmpty() []byte {
	p := []byte{0}
	p = append(p, socialListToken[:]...)
	p = append(p, 0, 0)
	return p
}

// FriendInfoEntry 是 NOTI1364 好友列表里的一条好友记录：
//
//	[u32 名字长][名字] [u32 备注长][备注]
//
// Name 是对端账号级名（官服 = 其冒险团名）；Memo 是本机为该好友设的备注
// （CMD1435 写库）。备注块由 2026-10-07 双机抓包坐实。
type FriendInfoEntry struct {
	Name string
	Memo string
}

// AccountFriendInfo 构造 NOTI1364 有好友下发（离线形态）：
//
//	[u8 条目数] [12B 零] 每条 [u32 名字长][名字][u32 备注长][备注] [21B 尾部核心]，补零到 8 的倍数
//
// 21B 尾部两段官服逐条变化但与内容无关，语义未坐实，本实现一律补零。多好友形态官服
// 会混入在线状态等额外块（尚未坐实），故这里对每条都产出离线形态。entries 为空时
// 返回空态（8 字节）——不产出「条目数 0」的非空体。
func AccountFriendInfo(entries []FriendInfoEntry) []byte {
	if len(entries) == 0 {
		return AccountFriendInfoEmpty()
	}
	if len(entries) > 255 {
		return nil
	}
	p := []byte{byte(len(entries))}
	for _, e := range entries {
		p = append(p, make([]byte, friendInfoNameLead)...)
		p = appendNameBlock(p, e.Name)
		p = appendNameBlock(p, e.Memo)
		p = append(p, make([]byte, friendInfoEntryTailSize-socialTokenSize)...)
	}
	p = append(p, make([]byte, socialTokenSize)...)
	for len(p)%8 != 0 {
		p = append(p, 0)
	}
	return p
}

// === NOTI1364 `01 01 00 01` 列表形态（好友「在线状态」所在） ===
//
// 官服在「接受好友 / 列表刷新」时会在旧形态之外再下发一条 `01 01 00 01` 头的列表形态，
// 缺它时客户端好友条目恒显示「不在线」。两个名字块都是「对端」：首块 = 对端角色名，
// 次块 = 对端冒险团名（客户端拿次块当好友条目的标识键）。离线不产出此形态（仍走
// AccountFriendInfo，客户端显示不在线）。
const (
	// AccountFriendInfoOnlineSize 是 `01 01 00 01` 单好友列表形态的体长。
	AccountFriendInfoOnlineSize = 56
	// friendOnlineStatusOnline 是 5B 身份段的在线字节。2026-10-06 双机官服抓包复核：
	// 两侧样本同为 0x0010（旧值 0x11 取自更早抓包，按现役样本改为 0x10）。
	friendOnlineStatusOnline = 0x10
	// friendOnlineStatusOffsetFromName 是身份段内在线字节相对「对端账号名块末尾」的偏移。
	friendOnlineStatusOffsetFromName = 3
)

// 以下常量注释：⚠️ 官服样本里的对端身份段字节是「那位玩家本人的数据」，照抄会把别人的
// 身份/数值发给所有人。因此对端身份标识清零：宁可留空，也绝不伪造别人的身份数据。
var (
	// friendOnlineMark 是 5B 身份段首字节（协议常量，官服恒定 0x73）。
	friendOnlineMark = byte(0x73)
	// friendOnlineStamp 是「本机角色名后 u32」之后的逐条戳（官服逐条变化，取常量）。
	friendOnlineStamp = [4]byte{0x08, 0x7b, 0xc3, 0x6a}
	// friendOnlineStampPad 是逐条戳后的 2 字节 00。
	friendOnlineStampPad = [2]byte{0x00, 0x00}
	// friendOnlineFieldA 是 A 侧固定的 5B id 段（官服 A 样本 `05 00 00 00 00`）。
	friendOnlineFieldA = [5]byte{0x05, 0x00, 0x00, 0x00, 0x00}
	// friendOnlinePeerID 是「对端 4B id 段」——真实数据，非协议常量，清零。
	friendOnlinePeerID = [5]byte{0x00, 0x00, 0x00, 0x00, 0x00}
	// friendOnlineToken 是 A 侧样本的 5B token（官服逐条变化，取常量）。
	friendOnlineToken = [5]byte{0x5e, 0xa0, 0x05, 0x76, 0x3e}
)

// AccountFriendInfoOnline 构造 NOTI1364 `01 01 00 01` 单好友在线列表形态。
// roleTag = 收件方自己角色的标识段。任一名字为空时返回空（调用方应改走
// AccountFriendInfo / 空态）。
func AccountFriendInfoOnline(friendChar, friendClub string, roleTag uint16) []byte {
	return AccountFriendInfoOnlineWithMemo(friendChar, friendClub, "", roleTag)
}

// AccountFriendInfoOnlineWithMemo 保留在线记录的备注块；抓包显示冒险团名后为
// [u32 长度][备注]，并非恒为零的占位字段。
func AccountFriendInfoOnlineWithMemo(friendChar, friendClub, memo string, roleTag uint16) []byte {
	if friendChar == "" || friendClub == "" {
		return nil
	}
	p := []byte{1, 1, 0, 1}
	p = appendNameBlock(p, friendChar)
	p = append(p, friendOnlineMark, byte(roleTag), byte(roleTag>>8), friendOnlineStatusOnline, 0x00)
	p = appendNameBlock(p, friendClub)
	p = appendNameBlock(p, memo)
	p = append(p, friendOnlineStamp[:]...)
	p = append(p, friendOnlineStampPad[:]...)
	p = append(p, friendOnlineFieldA[:]...)
	p = append(p, friendOnlinePeerID[:]...)
	p = append(p, friendOnlineToken[:]...)
	for len(p)%8 != 0 {
		p = append(p, 0)
	}
	return p
}

// AccountFriendInfoOnlineStatus 从 `01 01 00 01` 列表形态里取出首个好友条目的在线字节
// （身份段第 4 字节）。非该形态时返回 (0,false)。仅用于测试与诊断。
func AccountFriendInfoOnlineStatus(p []byte) (byte, bool) {
	if len(p) < 4+friendInfoNameLead || p[0] != 1 || p[1] != 1 || p[2] != 0 || p[3] != 1 {
		return 0, false
	}
	n := int(binary.LittleEndian.Uint32(p[4:]))
	// 账名块末 = 4 + 4 + n；身份段 5B 内 offset 3 为在线字节。
	off := 4 + 4 + n + friendOnlineStatusOffsetFromName
	if n < 0 || off >= len(p) {
		return 0, false
	}
	return p[off], true
}

// AccountFriendRequestEmpty 构造 NOTI1365 空态（8 字节）：00 <5B token> 0000。
// 接受好友后服务端会先回这条，把该申请从客户端申请列表里清掉，再下发 1364 好友列表。
func AccountFriendRequestEmpty() []byte {
	p := []byte{0}
	p = append(p, socialListToken[:]...)
	p = append(p, 0, 0)
	return p
}

// appendNameBlock 追加一个 [u32 长度 + UTF-8] 名字块。
func appendNameBlock(p []byte, name string) []byte {
	b := wireEncode(name)
	p = add32(p, uint32(len(b)))
	return append(p, b...)
}

// accountFriendRequestNotice 是 NOTI1365 条目（本机回执 / 对端入站两形态共用）的编码器：
//
//	01 <form> <对方账号级名> <申请好友名> <4B token> 01 <对方角色名> <14B 尾部>，补零到 8 的整数倍
//
// 「对方」= 收件方看到的对端：本机回执（发给发起者）的对方是被添加者；入站（发给
// 被添加者）的对方是发起者。两形态都只写对方的名字。
func accountFriendRequestNotice(form byte, counterpartAccount, requestedName, counterpartChar string, token [4]byte, actorID, roleTag uint16) []byte {
	p := []byte{friendRequestMark, form}
	p = appendNameBlock(p, counterpartAccount)
	p = appendNameBlock(p, requestedName)
	p = append(p, token[:]...)
	p = append(p, friendRequestSep)
	p = appendNameBlock(p, counterpartChar)
	tail := friendRequestTailActor(actorID, roleTag)
	p = append(p, tail[:]...)
	if form == friendRequestFormIncoming {
		p = append(p, friendRequestTailStampIncoming[:]...)
	} else {
		p = append(p, friendRequestTailStampEcho[:]...)
	}
	for len(p)%8 != 0 {
		p = append(p, 0)
	}
	return p
}

// AccountFriendRequestEntry 构造 NOTI1365「发起者本机回执」（形态字节 0x01）。
// counterpartAccount = 被添加者的账号级名；requestedName = 申请里填的好友名；
// counterpartChar = 被添加者的角色名；actorID / roleTag = 收件方（发起者自己）角色的
// 两段身份标识。名字未知时传空串（块长为 0 仍不越界）。
func AccountFriendRequestEntry(counterpartAccount, requestedName, counterpartChar string, token [4]byte, actorID, roleTag uint16) []byte {
	return accountFriendRequestNotice(friendRequestFormEcho, counterpartAccount, requestedName, counterpartChar, token, actorID, roleTag)
}

// AccountFriendRequestIncoming 构造发给「被添加者」的 NOTI1365 入站申请（形态 0x00）。
// counterpartAccount = 发起者的账号级名；counterpartChar = 发起者的角色名；
// actorID / roleTag = 收件方（被添加者自己）角色的两段身份标识。
func AccountFriendRequestIncoming(counterpartAccount, requestedName, counterpartChar string, token [4]byte, actorID, roleTag uint16) []byte {
	return accountFriendRequestNotice(friendRequestFormIncoming, counterpartAccount, requestedName, counterpartChar, token, actorID, roleTag)
}

// FriendRequestProfile 是对方角色的资料，不包含 actor 或数据库角色 ID。
// 1365 reader 起按 u16/u8/u8/u32/u8 读取；末字节暂保持零。
type FriendRequestProfile struct {
	Level       uint16
	Profession  byte
	Advancement byte
	Fame        uint32
}

type FriendRequestListEntry struct {
	Outgoing  bool
	Adventure string
	Message   string
	Character string
	Token     [4]byte
	Profile   FriendRequestProfile
}

// AccountFriendRequestList 每帧替换两个方向的全部申请，条目之间没有戳或填充。
func AccountFriendRequestList(entries []FriendRequestListEntry) ([]byte, error) {
	if len(entries) > 255 {
		return nil, fmt.Errorf("好友申请数超过 u8 上限")
	}
	if len(entries) == 0 {
		return AccountFriendRequestEmpty(), nil
	}
	p := []byte{byte(len(entries))}
	for _, e := range entries {
		form := byte(0)
		if e.Outgoing {
			form = 1
		}
		for _, s := range []string{e.Adventure, e.Message, e.Character} {
			if !utf8.ValidString(s) {
				return nil, fmt.Errorf("好友申请文本不是 UTF-8")
			}
		}
		blocks := [3][]byte{}
		for i, s := range []string{e.Adventure, e.Message, e.Character} {
			if !utf8.ValidString(s) || strings.IndexByte(s, 0) >= 0 || strings.IndexFunc(s, func(r rune) bool { return r < 0x20 }) >= 0 {
				return nil, fmt.Errorf("好友申请字段 %d 文本非法", i)
			}
			b := []byte{}
			if s != "" {
				var err error
				b, err = wiretext.Encode(s)
				if err != nil {
					return nil, fmt.Errorf("好友申请字段 %d 无法编码：%w", i, err)
				}
			}
			// 冒险团名 16 字节受存储侧预算约束，未随线路翻转放宽；角色名按统一的
			// 31 字节名字预算（见 parseName），否则 8 个汉字的中文名发不出申请。
			if len(b) > [3]int{16, 40, wiretext.NameLimit(29)}[i] {
				return nil, fmt.Errorf("好友申请字段 %d 超过 reader 边界", i)
			}
			blocks[i] = b
		}
		p = append(p, form)
		for _, b := range blocks[:2] {
			p = append(add32(p, uint32(len(b))), b...)
		}
		p = append(p, e.Token[:]...)
		p = append(p, 1)
		p = append(add32(p, uint32(len(blocks[2]))), blocks[2]...)
		p = add16(p, e.Profile.Level)
		p = append(p, e.Profile.Profession, e.Profile.Advancement)
		p = add32(p, e.Profile.Fame)
		p = append(p, 0)
	}
	p = append(p, make([]byte, 5)...)
	for len(p)%8 != 0 {
		p = append(p, 0)
	}
	return p, nil
}

// FriendRequestEntry 是 NOTI1365 一条申请的完整解码结果（两形态共用布局）。
type FriendRequestEntry struct {
	// Form 是体第 2 字节的形态标志：0x01 = 本机回执，0x00 = 对端入站。
	Form byte
	// SelfChar 是名字块0：对方账号级名（官服=对方冒险团名）。
	SelfChar string
	// RequestedName 是名字块1（申请里填的好友名）。
	RequestedName string
	// Token 是 4B 请求 token（回执与入站共用）。
	Token [4]byte
	// OtherAccount 是名字块2：对方角色名。
	OtherAccount string
	// Body 是原始体，供诊断留证（含 14B 尾部与补零）。
	Body []byte
}

// DecodeFriendRequestEntry 解析整条 NOTI1365 条目：标记、形态、两个名字块、4B token、
// 分隔标志、第三个名字块。只读取官服样本坐实的字段，14B 尾部不解析。
func DecodeFriendRequestEntry(p []byte) (FriendRequestEntry, error) {
	var r FriendRequestEntry
	r.Body = append([]byte(nil), p...)
	if len(p) < 2 {
		return r, fmt.Errorf("friend request entry: body %d bytes, need at least 2", len(p))
	}
	if p[0] != friendRequestMark {
		return r, fmt.Errorf("friend request entry: mark = 0x%02x, want 0x%02x", p[0], friendRequestMark)
	}
	r.Form = p[1]
	off := 2
	readName := func() (string, error) {
		if off+4 > len(p) {
			return "", fmt.Errorf("friend request entry: short length prefix at %d", off)
		}
		n := int(binary.LittleEndian.Uint32(p[off:]))
		off += 4
		if n < 0 || off+n > len(p) {
			return "", fmt.Errorf("friend request entry: name length %d out of range at %d", n, off)
		}
		name := wireDecode(p[off : off+n])
		off += n
		return name, nil
	}
	var err error
	if r.SelfChar, err = readName(); err != nil {
		return r, err
	}
	if r.RequestedName, err = readName(); err != nil {
		return r, err
	}
	if off+4 > len(p) {
		return r, fmt.Errorf("friend request entry: missing token at %d", off)
	}
	copy(r.Token[:], p[off:off+4])
	off += 4
	if off+1 > len(p) {
		return r, fmt.Errorf("friend request entry: missing separator at %d", off)
	}
	if p[off] != friendRequestSep {
		return r, fmt.Errorf("friend request entry: separator = 0x%02x, want 0x%02x", p[off], friendRequestSep)
	}
	off++
	if r.OtherAccount, err = readName(); err != nil {
		return r, err
	}
	return r, nil
}

// FriendAddRequest 是 CMD1431 ACCOUNT_FRIEND_ADD_REQUEST 的解析结果。
type FriendAddRequest struct {
	// Names 是按出现顺序解析出的 4 个 [u32 长度 + UTF-8] 名字块。各块角色
	// （哪个是被添加的好友名、哪个是账号名等）未坐实，交由调用方决定。
	Names [4]string
	// Flags 是夹在名字块之间的标志字节：第 2、3 块之间与第 3、4 块之间各 1 字节，
	// 官服样本实测依次为 0x00、0x01。
	Flags []byte
	// Body 是原始请求体，供诊断整段留证（末尾未坐实字段也包含在内）。
	Body []byte
}

// DecodeFriendAddRequest 解析 CMD1431 请求体。只读取已被官服样本坐实的
// 「u32 长度 + 名字」块与两个标志字节；块之后的尾部语义未坐实，原样保留在 Body 里。
// 生产 CMD1431 的中文字段已确认使用 UTF-8；旧客户端 GBK 仅作无损回退。
func DecodeFriendAddRequest(p []byte) (FriendAddRequest, error) {
	var r FriendAddRequest
	r.Body = append([]byte(nil), p...)
	off := 0
	field := 0
	readName := func() (string, error) {
		if off+4 > len(p) {
			return "", fmt.Errorf("friend add request: short length prefix at %d", off)
		}
		n := int(binary.LittleEndian.Uint32(p[off:]))
		off += 4
		if n < 0 || off+n > len(p) {
			return "", fmt.Errorf("friend add request: name length %d out of range at %d", n, off)
		}
		if n > [4]int{16, 40, 1024, 29}[field] {
			return "", fmt.Errorf("好友申请字段 %d 超过 reader 字节上限", field)
		}
		field++
		name, err := decodeSocialTextWithUTF8Evidence(p[off:off+n], true)
		off += n
		return name, err
	}
	readFlag := func() (byte, error) {
		if off+1 > len(p) {
			return 0, fmt.Errorf("friend add request: missing flag at %d", off)
		}
		v := p[off]
		off++
		return v, nil
	}
	// 官服样本顺序：块1 块2 标志 块3 标志 块4。
	var err error
	if r.Names[0], err = readName(); err != nil {
		return r, err
	}
	if r.Names[1], err = readName(); err != nil {
		return r, err
	}
	var flag byte
	if flag, err = readFlag(); err != nil {
		return r, err
	}
	r.Flags = append(r.Flags, flag)
	if r.Names[2], err = readName(); err != nil {
		return r, err
	}
	if flag, err = readFlag(); err != nil {
		return r, err
	}
	r.Flags = append(r.Flags, flag)
	if r.Names[3], err = readName(); err != nil {
		return r, err
	}
	return r, nil
}

// === CMD1435 UPDATE_ACCOUNT_FRIEND_INFO（设置好友备注 + 指定分组）===
//
// c2s 1435 体：`[u32 长度][好友名][u32 长度][备注][1B 分组][补零]`；
// s2c 1435 体：`[01][u32 长度][好友名][u32 长度][备注][1B 分组][5B 戳]，补零到 8 的倍数`。
// 备注与分组共用这一个包；分组名/分组表另由 CMD1676 + NOTI1682 维护（social_settings.go）。

// FriendInfoUpdate 是 CMD1435 的解析结果。
type FriendInfoUpdate struct {
	// Name 是目标好友名。
	Name string
	// Memo 是备注；空表示清空备注（官服样本里表现为 [u32 0] 占位）。
	Memo string
	// Group 是好友所属分组号（0 通常表示未分组）。
	Group byte
}

// DecodeFriendInfoUpdate 解析 CMD1435：
// [u32 长度][好友名][u32 长度][备注][1B 分组]（其后为补零，不解释）。
func DecodeFriendInfoUpdate(p []byte) (FriendInfoUpdate, error) {
	var r FriendInfoUpdate
	if len(p) < 4 {
		return r, fmt.Errorf("friend info update: body %d bytes, need at least 4", len(p))
	}
	off := 0
	var err error
	if r.Name, err = readSocialName(p, &off, true); err != nil {
		return r, err
	}
	if r.Memo, err = readSocialName(p, &off, false); err != nil {
		return r, err
	}
	if off >= len(p) || p[off] > friendInfoGroupSlots {
		return r, fmt.Errorf("好友分组越界或缺失")
	}
	r.Group = p[off]
	return r, socialZeroPadding(p[off+1:])
}

// FriendInfoUpdateReply 构造 s2c 1435：
// [01][u32 长度][好友名][u32 长度][备注][1B 分组][5B 戳]，补零到 8 的倍数。
func FriendInfoUpdateReply(name, memo string, group byte, stamp [5]byte) []byte {
	p := []byte{0x01}
	p = appendNameBlock(p, name)
	p = appendNameBlock(p, memo)
	p = append(p, group)
	p = append(p, stamp[:]...)
	for len(p)%8 != 0 {
		p = append(p, 0)
	}
	return p
}

// FriendAcceptRequest 是 CMD1432 ACCOUNT_FRIEND_ACCEPT 的解析结果（上行）。
// 布局：[u32 len1][名] + 1 字节间隔 + [u32 len2][名] + 尾零（补到 8 的整数倍）。
// 两个名字块已确证；中间 1 字节间隔与尾部字节语义未坐实，只按该布局跳过。
type FriendAcceptRequest struct {
	// Names 是按出现顺序解析出的 2 个 [u32 长度 + UTF-8] 名字块。
	Names [2]string
	// Separator 是名字块间的原始字节，现抓包含00与01，不能固定回零。
	Separator byte
	// Body 是原始请求体，供诊断整段留证。
	Body []byte
}

// DecodeFriendAccept 解析 CMD1432 请求体：读第一个名字块，跳过一个未坐实的
// 间隔字节，再读第二个名字块；其后字节保留在 Body 中不解释。
func DecodeFriendAccept(p []byte) (FriendAcceptRequest, error) {
	var r FriendAcceptRequest
	r.Body = append([]byte(nil), p...)
	off := 0
	var err error
	if r.Names[0], err = readSocialName(p, &off, true); err != nil {
		return r, err
	}
	if off >= len(p) {
		return r, fmt.Errorf("好友接受缺少间隔字节")
	}
	r.Separator = p[off]
	off++
	if r.Names[1], err = readSocialName(p, &off, false); err != nil {
		return r, err
	}
	return r, socialZeroPadding(p[off:])
}

// FriendRefuseCancelRequest 是 CMD1434 ACCOUNT_FRIEND_REFUSE_CANCEL 的解析结果。
// 布局：[u8 flag] + [u32 len][名] + 尾零。首字节 flag 语义未坐实，原样保留并在应答里回传。
type FriendRefuseCancelRequest struct {
	// Flag 是首字节，语义未坐实，应答原样回传。
	Flag byte
	// Name 是 [u32 长度 + UTF-8] 名字块解析出的名字。
	Name string
	// Body 是原始请求体，供诊断整段留证（含首字节未坐实标志）。
	Body []byte
}

// DecodeFriendRefuseCancel 解析 CMD1434 请求体：读 1 字节 flag，再读 [u32 长度 + 名字]。
func DecodeFriendRefuseCancel(p []byte) (FriendRefuseCancelRequest, error) {
	var r FriendRefuseCancelRequest
	r.Body = append([]byte(nil), p...)
	if len(p) < 5 {
		return r, fmt.Errorf("friend refuse/cancel: body %d bytes, need at least 5", len(p))
	}
	r.Flag = p[0]
	off := 1
	var err error
	if r.Name, err = readSocialName(p, &off, true); err != nil {
		return r, err
	}
	return r, socialZeroPadding(p[off:])
}

// === NOTI1366 ACCOUNT_FRIEND_DELETE / CMD1433 ACCOUNT_FRIEND_DELETE（删除好友）===
//
// c2s 1433 体 16：`[u32 长度][UTF-8 名][补零到 8 的倍数]`。
// s2c 1366 体 16：`[u32 长度][UTF-8 名][5B 戳]，补零到 16`（删除通知，无前置字节）。
// s2c 1433 体 16：`01 [u32 长度][名][5B 戳]`（同号应答，有前置 01，双机抓包坐实）。

// DecodeFriendDelete 解析 c2s 1433 ACCOUNT_FRIEND_DELETE 的目标名。
func DecodeFriendDelete(p []byte) (string, error) {
	if len(p) < 4 {
		return "", fmt.Errorf("friend delete: body %d bytes, need at least 4", len(p))
	}
	off := 0
	name, err := readSocialName(p, &off, true)
	if err != nil {
		return "", err
	}
	return name, socialZeroPadding(p[off:])
}

// AccountFriendDeleteReply 构造 CMD1433 ACCOUNT_FRIEND_DELETE 的同号应答（s2c 1433）。
// 官服实证：c2s→s2c 紧邻，`01 06"PPPPPP" b9c361f235`（有前置 01），固定 16 字节。
func AccountFriendDeleteReply(name string, stamp [5]byte) []byte {
	p := []byte{0x01}
	p = appendNameBlock(p, name)
	p = append(p, stamp[:]...)
	for len(p) < 16 || len(p)%8 != 0 {
		p = append(p, 0)
	}
	return p
}

// AccountFriendDeleteNotice 构造 s2c 1366 ACCOUNT_FRIEND_DELETE（删除通知）：
// [u32 长度][UTF-8 名][5B 戳]，补零到 16。注意它没有前置字节，而 1433 的同号应答有。
func AccountFriendDeleteNotice(name string, stamp [5]byte) []byte {
	p := make([]byte, 0, 16)
	p = appendNameBlock(p, name)
	p = append(p, stamp[:]...)
	for len(p) < 16 || len(p)%8 != 0 {
		p = append(p, 0)
	}
	return p
}

// AccountFriendAcceptReply 构造 CMD1432 ACCOUNT_FRIEND_ACCEPT 的服务端应答
// （s2c，op 号与上行复用 1432）。官服双机抓包 B 的两次接受应答体均为 32 字节：
//
//	01 [u32 len][名] 00 [u32 len][名] <5B 戳> <00 填充到 32>
//
// 两个名字块与上行的两块同序。5B 戳语义未坐实，补零。未坐实特例：官服「第二个名字
// 为空」的样本在 5B 戳前多 1 个 00，本实现不复现该空名特例；非空名样本逐字节一致。
func AccountFriendAcceptReply(names [2]string) []byte {
	return AccountFriendAcceptReplyWithSeparator(names, 0)
}

func AccountFriendAcceptReplyWithSeparator(names [2]string, separator byte) []byte {
	p := []byte{friendRequestMark}
	p = appendNameBlock(p, names[0])
	p = append(p, separator)
	p = appendNameBlock(p, names[1])
	p = append(p, make([]byte, socialTokenSize)...)
	for len(p) < AccountFriendAcceptReplySize {
		p = append(p, 0)
	}
	for len(p)%8 != 0 {
		p = append(p, 0)
	}
	return p
}

// AccountFriendAddReply 构造 CMD1431 ACCOUNT_FRIEND_ADD_REQUEST 的服务端应答
// （s2c，op 号与上行复用 1431，kind=1）。布局：
// `01 <上行第 1 个名字块> <空名块(u32 0)> <5B 戳> 补零到 32`。缺它时好友申请只在
// 发送那一刻渲染一次、之后申请列表里再也看不到。
func AccountFriendAddReply(accountName string) []byte {
	p := []byte{friendRequestMark}
	p = appendNameBlock(p, accountName)
	p = appendNameBlock(p, "")
	p = append(p, make([]byte, socialTokenSize)...)
	for len(p) < AccountFriendAcceptReplySize {
		p = append(p, 0)
	}
	for len(p)%8 != 0 {
		p = append(p, 0)
	}
	return p
}

// AccountFriendRefuseReply 构造 CMD1434 ACCOUNT_FRIEND_REFUSE_CANCEL 的服务端应答
// （s2c，op 号与上行复用 1434）。官服双机抓包 B 实测样本体 16 字节：
//
//	01 [u8 flag] [u32 len][名] <5B 戳>
//
// flag 原样回上行首字节（官服样本 0x04）；名 = 上行解析出的名字；5B 戳补零。
func AccountFriendRefuseReply(flag byte, name string) []byte {
	p := []byte{friendRequestMark, flag}
	p = appendNameBlock(p, name)
	p = append(p, make([]byte, socialTokenSize)...)
	return p
}

// FriendStampFor 为本服务端生成 name 对应的 5 字节戳。
//
// 官服各社交应答尾部的 5B 戳编码未坐实（既非名字哈希、也非全局账号常量），因此这里
// **不猜官服算法**，只产出一个满足已观测不变式的本服务端 token：
//
//   - 同一流程内稳定：对同一 name 恒返回同一值；
//   - 随名字变化：不同 name 基本得到不同值（与官服「不同名字不同戳」一致）；
//   - 恒非零：官服样本该戳均非零，零戳疑似被客户端视为无效。
//
// 取值方式：FNV-1a 64 哈希的低 5 字节；极小概率恰为全零时置首字节 0x01 兜底。这是本
// 服务端自产值，**不声称**与官服同算法；如需与官服逐字节一致，须先坐实其算法。
func FriendStampFor(name string) [5]byte {
	const (
		fnv1aOffset64 = 14695981039346656037
		fnv1aPrime64  = 1099511628211
	)
	h := uint64(fnv1aOffset64)
	for i := 0; i < len(name); i++ {
		h ^= uint64(name[i])
		h *= fnv1aPrime64
	}
	var stamp [5]byte
	for i := range stamp {
		stamp[i] = byte(h >> (8 * i))
	}
	if stamp == ([5]byte{}) {
		stamp[0] = 0x01
	}
	return stamp
}
