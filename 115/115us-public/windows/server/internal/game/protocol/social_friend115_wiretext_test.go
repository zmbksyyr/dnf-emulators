package protocol

import (
	"strings"
	"testing"
)

// B-1 线路统一 UTF-8 后，好友链路的中文名不再被 GBK/UTF-8 双解释判成歧义，
// 角色名预算也从 29 字节抬到 31 字节。开关关闭时必须保持已验收的 GBK 口径。
func TestSocialTextUsesWireCodepage(t *testing.T) {
	name := "测试" // UTF-8 字节同时是合法 GBK（娴嬭瘯），legacy 口径判为歧义
	raw := []byte(name)

	t.Setenv("DFO_WIRE_TEXT_UTF8", "")
	if _, err := decodeSocialText(raw); err == nil || !strings.Contains(err.Error(), "歧义") {
		t.Fatalf("GBK 线路下应拒绝双解释中文名，得到 err=%v", err)
	}

	t.Setenv("DFO_WIRE_TEXT_UTF8", "1")
	decoded, err := decodeSocialText(raw)
	if err != nil || decoded != name {
		t.Fatalf("UTF-8 线路下应原样解出中文名，得到 %q err=%v", decoded, err)
	}
}

func TestAccountFriendRequestListEncodesWithWireCodepage(t *testing.T) {
	entry := FriendRequestListEntry{
		Adventure: "千海天",
		Message:   "",
		Character: "谷木语测试角色名",
		Profile:   FriendRequestProfile{Level: 100, Profession: 1, Advancement: 2, Fame: 1},
	}

	t.Setenv("DFO_WIRE_TEXT_UTF8", "")
	gbk, err := AccountFriendRequestList([]FriendRequestListEntry{entry})
	if err != nil {
		t.Fatalf("GBK 线路下好友申请应可构造：%v", err)
	}
	if strings.Contains(string(gbk), entry.Character) {
		t.Fatalf("GBK 线路不应出现 UTF-8 角色名字节")
	}

	t.Setenv("DFO_WIRE_TEXT_UTF8", "1")
	utf8Body, err := AccountFriendRequestList([]FriendRequestListEntry{entry})
	if err != nil {
		t.Fatalf("UTF-8 线路下好友申请应可构造：%v", err)
	}
	if !strings.Contains(string(utf8Body), entry.Character) {
		t.Fatalf("UTF-8 线路下角色名应按 UTF-8 字节出现在包里")
	}
}

// 30 字节的 10 个汉字角色名是 UTF-8 线路下的最长合法名字；GBK 口径仍按 29 拒绝。
func TestAccountFriendRequestListNameBudget(t *testing.T) {
	long := strings.Repeat("谷", 10) // 30 字节 UTF-8
	entry := FriendRequestListEntry{Adventure: "a", Character: long,
		Profile: FriendRequestProfile{Level: 1, Profession: 1, Advancement: 1}}

	t.Setenv("DFO_WIRE_TEXT_UTF8", "1")
	if _, err := AccountFriendRequestList([]FriendRequestListEntry{entry}); err != nil {
		t.Fatalf("UTF-8 线路下 30 字节角色名应通过：%v", err)
	}

	t.Setenv("DFO_WIRE_TEXT_UTF8", "")
	if _, err := AccountFriendRequestList([]FriendRequestListEntry{
		{Adventure: "a", Character: long, Profile: entry.Profile}}); err != nil {
		t.Fatalf("GBK 线路下 10 个汉字是 20 字节，应通过：%v", err)
	}
}
