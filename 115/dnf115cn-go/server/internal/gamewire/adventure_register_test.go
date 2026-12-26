package gamewire

import (
	"encoding/binary"
	"testing"
)

// 1440c6360 读 12 字节后只有第一个 u32 为 0 才刷新图鉴窗口(0x213);少一个字节都
// 会让读包器 147243b90 下溢并触发 CMD217。锁死长度与首个 u32。
func TestAdventureCollectionRegisteredMatchesTheExactResponseReader(t *testing.T) {
	body := AdventureCollectionRegistered()
	if len(body) != 1+currentAdventureRegisterResult {
		t.Fatalf("CMD2139 success body must be %d bytes, got %d", 1+currentAdventureRegisterResult, len(body))
	}
	if body[0] != 1 {
		t.Fatalf("CMD2139 must report success, got %x", body[0])
	}
	if binary.LittleEndian.Uint32(body[1:]) != 0 {
		t.Fatalf("the first result u32 must be zero or 1440c6360 skips the refresh: %x", body)
	}
	for _, v := range body[5:] {
		if v != 0 {
			t.Fatalf("unknown trailing result bytes must stay zero: %x", body)
		}
	}
}
