package gamewire

import (
	"bytes"
	"dnflocal/internal/characters"
	"testing"
)

// TestPersonalVaultBodyShape 钉住金库列表体的字节形状:u8 空间号(2)+ u16 容量 +
// u16 条数 + 每条 212 字节(空间 2 的行**不带**空间 1/3 那 4 字节扩展)。
func TestPersonalVaultBodyShape(t *testing.T) {
	if got := PersonalVault(8, nil); !bytes.Equal(got, []byte{2, 8, 0, 0, 0}) {
		t.Fatalf("empty vault body % x", got)
	}
	rows := []ItemRecord{
		StoredItemRecord(characters.Item{Space: PersonalVaultSpace, Slot: 3, Template: 490720252, Quantity: 1}),
		StoredItemRecord(characters.Item{Space: PersonalVaultSpace, Slot: 5, Template: 1000, Quantity: 7}),
	}
	body := PersonalVault(8, rows)
	if len(body) != 5+2*212 {
		t.Fatalf("vault body length %d", len(body))
	}
	if body[0] != PersonalVaultSpace || body[1] != 8 || body[2] != 0 || body[3] != 2 || body[4] != 0 {
		t.Fatalf("vault header % x", body[:5])
	}
	if !bytes.Equal(body[5:5+212], rows[0][:]) || !bytes.Equal(body[5+212:], rows[1][:]) {
		t.Fatal("vault rows are not the stored 212-byte records verbatim")
	}
}
