package gamewire

import (
	"dnflocal/internal/characters"
	"encoding/binary"
	"testing"
)

func TestBoughtItemMatchesTheExactResponseReader(t *testing.T) {
	// 读序:成功字节之后 u32 金币 ×2 + u32 ×3 + 212 字节物品记录 + u8 行数
	//      + 行 + u32 + u16(见 gamewire/buy.go 的取证注释)。
	item := characters.Item{Slot: 12, Template: 3161, Durability: 40}
	body := BoughtItem(18807, item, 7, 922219)
	want := len([]byte{1}) + 4*5 + 212 + 1 + 4 + 2
	if len(body) != want {
		t.Fatalf("body length = %d, want %d", len(body), want)
	}
	if body[0] != 1 {
		t.Fatalf("success byte = %d", body[0])
	}
	if got := binary.LittleEndian.Uint32(body[1:]); got != 18807 {
		t.Fatalf("gold = %d", got)
	}
	if got := binary.LittleEndian.Uint32(body[5:]); got != 7 {
		t.Fatalf("independent secondary currency = %d", got)
	}
	if got := binary.LittleEndian.Uint32(body[13:17]); got != 922219 {
		t.Fatalf("purchase cleared Cera: %d", got)
	}
	for i, v := range append(append([]byte(nil), body[9:13]...), body[17:21]...) {
		if v != 0 {
			t.Fatalf("reserved u32[%d] = %d", i, v)
		}
	}
	record := body[21 : 21+212]
	if got := binary.LittleEndian.Uint16(record[0:]); got != 12 {
		t.Fatalf("record slot = %d", got)
	}
	if got := binary.LittleEndian.Uint16(record[11:]); got != 40 {
		t.Fatalf("record durability = %d", got)
	}
	if body[21+212] != 0 {
		t.Fatalf("row count = %d", body[21+212])
	}
	for _, v := range body[21+212+1:] {
		if v != 0 {
			t.Fatalf("trailing counter not zero")
		}
	}
}
