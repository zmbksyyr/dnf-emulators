package gamewire

import (
	"encoding/binary"
	"testing"
)

// 形状来自两步取证:90CN 参考的 buildCurrentCeraShopBalanceBody(u8 1 + i32 点券 +
// u32 代币券 + u32 欢乐代币券)与本机客户端 id 53 通知处理器 0x145755740 的读取序
// (u8, u32, u32, u32)—— 两者逐字段吻合。
func TestCeraBalanceCarriesTheThreeBalances(t *testing.T) {
	body := CeraBalance(5000, 0, 0)
	if len(body) != 13 {
		t.Fatalf("length = %d, want 13", len(body))
	}
	if body[0] != 1 {
		t.Fatalf("flag = %d, want 1", body[0])
	}
	if got := binary.LittleEndian.Uint32(body[1:]); got != 5000 {
		t.Fatalf("cera = %d", got)
	}
	if got := binary.LittleEndian.Uint32(body[5:]); got != 0 {
		t.Fatalf("token = %d", got)
	}
	if got := binary.LittleEndian.Uint32(body[9:]); got != 0 {
		t.Fatalf("happy token = %d", got)
	}
	other := CeraBalance(1, 2, 3)
	if binary.LittleEndian.Uint32(other[1:]) != 1 ||
		binary.LittleEndian.Uint32(other[5:]) != 2 ||
		binary.LittleEndian.Uint32(other[9:]) != 3 {
		t.Fatalf("the three fields must stay independent: % x", other)
	}
}
