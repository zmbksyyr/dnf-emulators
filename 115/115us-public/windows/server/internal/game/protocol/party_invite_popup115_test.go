// [115US-NEW:town-party] 二开新增（上游基线无此文件）
package protocol

import (
	"encoding/binary"
	"encoding/hex"
	"testing"
)

// 官方抓包（captures/20261007-035847 frames.jsonl 第1986行，参考源码
// peer_test.go 逐字节钉死）：邀请者自己的 CMD10 上行 + 服务端下发的 56B 邀请 NOTI7。
const (
	officialInviteRequest = "f8010056000000b7e200000000000000"
	officialInviteNotice  = "f9010056000000f90100560000000e004c3f00002a080000a4010000000000000000000000000000b7e20000000000000030d4e4ff340000"
	// 第二份（20261005 双机旧样本）：请求与通知不是同一对帧，正文 +40 的
	// roleID 因此只能单独断言，不能整帧比对。
	officialLongRequest = "e143000a000000bbb200000000000000"
	officialLongNotice  = "e143000a000000e143000a00000097004c3f0000230500006e000000000000000000000000000000dbb20000000000000087fff5333d0000"
)

// unprovenInviteSlots 是官方样本里非零、但来源未坐实的四个字段（取证文档 §5）：
// 正文 +14 常量、+20 常量、+24 数值、+48 尾部 8B。我们一律留零，绝不猜包。
var unprovenInviteSlots = [][2]int{{14, 18}, {20, 24}, {24, 28}, {48, 56}}

func mustInviteHex(t *testing.T, s string) []byte {
	t.Helper()
	p, e := hex.DecodeString(s)
	if e != nil {
		t.Fatal(e)
	}
	return p
}

func zeroUnproven(p []byte) []byte {
	out := append([]byte(nil), p...)
	for _, s := range unprovenInviteSlots {
		for i := s[0]; i < s[1]; i++ {
			out[i] = 0
		}
	}
	return out
}

func TestPartyInvitePopupNoticeMatchesOfficialCapture(t *testing.T) {
	request := mustInviteHex(t, officialInviteRequest)
	official := mustInviteHex(t, officialInviteNotice)
	if len(official) != PartyInvitePopupNoticeSize {
		t.Fatalf("official notice length %d", len(official))
	}
	got, e := PartyInvitePopupNotice115(request, 0x01f9)
	if e != nil {
		t.Fatal(e)
	}
	// 四个未坐实字段之外的每个字节都必须与官方一致。
	if diff := zeroUnproven(official); string(diff) != string(got) {
		t.Fatalf("56B 邀请通知逐字节不符\n got %x\nwant %x", got, diff)
	}
	// 反向确认：官方在这四处确实非零，我们没有把它们当成可复制的证据。
	for _, s := range unprovenInviteSlots {
		if allZero(official[s[0]:s[1]]) {
			t.Fatalf("official slot %d:%d is zero, mask is stale", s[0], s[1])
		}
		if !allZero(got[s[0]:s[1]]) {
			t.Fatalf("builder invented bytes at %d:%d", s[0], s[1])
		}
	}
	// 两份 7B 前缀：u16 邀请者 actor + u8 subcode0 + u32 参数原样。
	prefix := []byte{0xf9, 0x01, 0x00, request[3], request[4], request[5], request[6]}
	if string(got[:7]) != string(prefix) || string(got[7:14]) != string(prefix) {
		t.Fatalf("inviter prefixes wrong: %x / %x", got[:7], got[7:14])
	}
	// 正文 +40 = 邀请者 roleID（官方与请求 +7:11 同值）。
	if binary.LittleEndian.Uint32(got[40:44]) != binary.LittleEndian.Uint32(request[7:11]) {
		t.Fatalf("inviter role id wrong: %x", got[40:44])
	}
	// 正文 +36 是自动接受键：非零会让被邀请者直接入队，必须保持零。
	if binary.LittleEndian.Uint32(got[32:40]) != 0 {
		t.Fatalf("auto-accept key must stay zero: %x", got[32:40])
	}
}

func TestPartyInvitePopupNoticeLongSamplePrefixAndRoleID(t *testing.T) {
	request := mustInviteHex(t, officialLongRequest)
	official := mustInviteHex(t, officialLongNotice)
	got, e := PartyInvitePopupNotice115(request, 0x43e1)
	if e != nil {
		t.Fatal(e)
	}
	if string(got[:14]) != string(official[:14]) {
		t.Fatalf("long sample prefixes wrong\n got %x\nwant %x", got[:14], official[:14])
	}
	// 这份样本的请求与通知来自不同帧对，只有 subcode/参数/零区可逐字节比对，
	// +40 的 roleID 取本方请求自己的值。
	if got[2] != 0 || got[15] != 0 || binary.LittleEndian.Uint16(got) != 0x43e1 {
		t.Fatalf("long sample header wrong: %x", got[:3])
	}
	if binary.LittleEndian.Uint32(got[40:44]) != 0xb2bb {
		t.Fatalf("long sample role id not taken from the request: %x", got[40:44])
	}
	for _, s := range [][2]int{{14, 20}, {20, 24}, {24, 28}, {28, 40}, {44, 48}, {48, 56}} {
		if !allZero(got[s[0]:s[1]]) {
			t.Fatalf("builder wrote unproven bytes at %d:%d", s[0], s[1])
		}
	}
}

func TestPartyInvitePopupNoticeRejectsBadInput(t *testing.T) {
	request := mustInviteHex(t, officialInviteRequest)
	if _, e := PartyInvitePopupNotice115(request[:15], 0x01f9); e == nil {
		t.Fatal("short request accepted")
	}
	for _, self := range []uint16{0, 0xffff} {
		if _, e := PartyInvitePopupNotice115(request, self); e == nil {
			t.Fatalf("invalid inviter actor %d accepted", self)
		}
	}
	// 输出不得引用调用方缓冲区。
	got, e := PartyInvitePopupNotice115(request, 0x01f9)
	if e != nil {
		t.Fatal(e)
	}
	before := append([]byte(nil), request...)
	got[3] = 0xff
	if string(request) != string(before) {
		t.Fatal("notice aliases the caller request buffer")
	}
}

func TestDecodePartyInviteResponse115(t *testing.T) {
	for _, tc := range []struct {
		body   string
		actor  uint16
		action byte
		flag   byte
		reject bool
	}{
		{body: "f9010a00", actor: 0x01f9, action: 10, flag: 0},   // 弹窗接受按钮
		{body: "f9010000", actor: 0x01f9, action: 0, flag: 0},    // 弹窗拒绝按钮
		{body: "f9010001", actor: 0x01f9, action: 0, flag: 1},    // 原生自动接受
		{body: "f9010c00", actor: 0x01f9, action: 12, flag: 0},   // 客户端忙线拒绝
		{body: "ffff0a00", reject: true},                          // 广播 actor 不是成员
		{body: "00000a00", reject: true},                          // actor0 无效
		{body: "f901", reject: true},                              // 短包
	} {
		p := mustInviteHex(t, tc.body)
		actor, action, flag, e := DecodePartyInviteResponse115(p)
		if tc.reject {
			if e == nil {
				t.Fatalf("%s accepted: %d %d %d", tc.body, actor, action, flag)
			}
			continue
		}
		if e != nil || actor != tc.actor || action != tc.action || flag != tc.flag {
			t.Fatalf("%s decoded wrong: %d %d %d %v", tc.body, actor, action, flag, e)
		}
	}
}

func allZero(p []byte) bool {
	for _, b := range p {
		if b != 0 {
			return false
		}
	}
	return true
}
