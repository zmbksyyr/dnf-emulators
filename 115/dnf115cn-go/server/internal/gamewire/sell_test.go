package gamewire

import (
	"dnflocal/internal/characters"
	"testing"
)

// 处理器 0x1456e4ff0 在成功字节之后依次读 u32 金币总额、u32 条目数,
// 每条 u8 空间 + u16 格号 + u32 数量。
func TestSoldItemsMatchesTheClientReader(t *testing.T) {
	b := SoldItems(123456, []characters.SoldItem{{Space: 0, Slot: 10, Quantity: 1}})
	if len(b) != 1+4+4+7 {
		t.Fatalf("unexpected sell ack length %d", len(b))
	}
	if b[0] != 1 {
		t.Fatal("the command response must start with the success byte")
	}
	if b[1] != 0x40 || b[2] != 0xe2 || b[3] != 0x01 || b[4] != 0 {
		t.Fatalf("gold total is not little-endian: %x", b[1:5])
	}
	if b[5] != 1 || b[6] != 0 || b[7] != 0 || b[8] != 0 {
		t.Fatalf("row count is not little-endian: %x", b[5:9])
	}
	if b[9] != 0 || b[10] != 10 || b[11] != 0 {
		t.Fatalf("row space/slot mismatch: %x", b[9:12])
	}
	if b[12] != 1 || b[13] != 0 || b[14] != 0 || b[15] != 0 {
		t.Fatalf("row quantity mismatch: %x", b[12:16])
	}
}

func TestSoldItemsCarriesEveryRow(t *testing.T) {
	b := SoldItems(7, []characters.SoldItem{{Slot: 10, Quantity: 1}, {Slot: 70, Quantity: 3}})
	if len(b) != 1+4+4+7+7 {
		t.Fatalf("unexpected batch ack length %d", len(b))
	}
	if b[5] != 2 {
		t.Fatalf("batch row count %d", b[5])
	}
}
