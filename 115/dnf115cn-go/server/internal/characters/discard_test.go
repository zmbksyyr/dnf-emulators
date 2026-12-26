package characters

import (
	"context"
	"path/filepath"
	"testing"
)

// 三份实测捕获的 CMD18 请求,原文来自 runtime/ 下 32 字节的 .decrypted fixture。
var capturedDiscards = []struct {
	hex      string
	space    byte
	slot     uint16
	template uint32
	count    uint32
}{
	{"0f00000010001a090801104418d20820012000" + "00000000000000000000000000", 0, 68, 1106, 1},
	{"1100000010001a0b0801105c18c0edfb0420012000" + "0000000000000000000000", 0, 92, 10417856, 1},
}

func TestDecodeDiscardRequestReadsTheCapturedEnvelopes(t *testing.T) {
	for _, c := range capturedDiscards {
		raw := make([]byte, 0, 32)
		for i := 0; i < len(c.hex); i += 2 {
			raw = append(raw, parseHexByte(t, c.hex[i:i+2]))
		}
		if len(raw) != 32 {
			t.Fatalf("fixture %s is %d bytes, want 32", c.hex, len(raw))
		}
		r, e := DecodeDiscardRequest(raw)
		if e != nil {
			t.Fatalf("fixture %s: %v", c.hex, e)
		}
		if r.Space != c.space || r.Slot != c.slot || r.Template != c.template || r.Count != c.count {
			t.Fatalf("fixture %s -> %+v, want space %d slot %d template %d count %d", c.hex, r, c.space, c.slot, c.template, c.count)
		}
	}
}

func parseHexByte(t *testing.T, s string) byte {
	t.Helper()
	var v byte
	for _, ch := range s {
		v <<= 4
		switch {
		case ch >= '0' && ch <= '9':
			v |= byte(ch - '0')
		case ch >= 'a' && ch <= 'f':
			v |= byte(ch-'a') + 10
		case ch >= 'A' && ch <= 'F':
			v |= byte(ch-'A') + 10
		default:
			t.Fatalf("bad hex %q", s)
		}
	}
	return v
}

// 长度前缀、零填充、字段种类任何一条不对都必须拒绝:丢弃是破坏性操作,不许猜。
func TestDecodeDiscardRequestRefusesForeignEnvelopes(t *testing.T) {
	good := make([]byte, 0, 32)
	for i := 0; i < 64; i += 2 {
		good = append(good, parseHexByte(t, capturedDiscards[0].hex[i:i+2]))
	}
	if _, e := DecodeDiscardRequest(good); e != nil {
		t.Fatalf("fixture must decode: %v", e)
	}
	short := good[:31]
	if _, e := DecodeDiscardRequest(short); e == nil {
		t.Fatal("a short envelope must be refused")
	}
	lengthChanged := append([]byte(nil), good...)
	lengthChanged[0] = 0x12
	if _, e := DecodeDiscardRequest(lengthChanged); e == nil {
		t.Fatal("a length prefix that does not match the body must be refused")
	}
	padded := append([]byte(nil), good...)
	padded[31] = 7
	if _, e := DecodeDiscardRequest(padded); e == nil {
		t.Fatal("non-zero padding must be refused")
	}
	// 实测排布里没有的字段(field 5)必须被拒。
	unknown := make([]byte, 32)
	body := []byte{0x10, 0x00, 0x1a, 0x09, 0x08, 0x01, 0x10, 0x44, 0x18, 0xd2, 0x08, 0x20, 0x01, 0x20, 0x00, 0x28, 0x01}
	unknown[0] = byte(len(body))
	copy(unknown[4:], body)
	if _, e := DecodeDiscardRequest(unknown); e == nil {
		t.Fatal("a field outside the captured layout must be refused")
	}
}

func discardStore(t *testing.T) (*Store, int64) {
	t.Helper()
	ctx := context.Background()
	s, e := Open(filepath.Join(t.TempDir(), "discard.db"))
	if e != nil {
		t.Fatal(e)
	}
	t.Cleanup(func() { s.Close() })
	if e = s.OpenGameplay(ctx); e != nil {
		t.Fatal(e)
	}
	role, e := s.Create(ctx, "DiscardTest", 16, make([]byte, 12))
	if e != nil {
		t.Fatal(e)
	}
	return s, role.ID
}

// 丢弃可堆叠物品按数量扣减,丢掉最后一个就把整格删掉;模板号对不上不许动。
func TestDiscardConsumesTheStackAndRefusesAMismatchedTemplate(t *testing.T) {
	ctx := context.Background()
	s, role := discardStore(t)
	if _, e := s.db.Exec("INSERT INTO stackable_items VALUES(?,65,1106,3)", role); e != nil {
		t.Fatal(e)
	}
	left, e := s.Discard(ctx, role, DiscardRequest{Space: 0, Slot: 65, Template: 1106, Count: 2})
	if e != nil {
		t.Fatal(e)
	}
	if left.Quantity != 1 {
		t.Fatalf("remaining = %d, want 1", left.Quantity)
	}
	if _, e = s.Discard(ctx, role, DiscardRequest{Space: 0, Slot: 65, Template: 1107, Count: 1}); e == nil {
		t.Fatal("a mismatched template must be refused")
	}
	var template uint32
	var quantity uint32
	if e = s.db.QueryRow("SELECT template,quantity FROM stackable_items WHERE character_id=? AND slot=?", role, 65).Scan(&template, &quantity); e != nil {
		t.Fatal(e)
	}
	if template != 1106 || quantity != 1 {
		t.Fatalf("refused discard changed the slot to %d x%d", template, quantity)
	}
	if _, e = s.Discard(ctx, role, DiscardRequest{Space: 0, Slot: 65, Template: 1106, Count: 1}); e != nil {
		t.Fatal(e)
	}
	var rows int
	if e = s.db.QueryRow("SELECT count(*) FROM stackable_items WHERE character_id=? AND slot=?", role, 65).Scan(&rows); e != nil {
		t.Fatal(e)
	}
	if rows != 0 {
		t.Fatalf("slot 65 still holds %d rows after the last unit was discarded", rows)
	}
}

// 装备只许整件丢:数量多于 1 一律拒绝,装备本身要真的从库里消失。
func TestDiscardRemovesAnEquipmentRowOnlyOneAtATime(t *testing.T) {
	ctx := context.Background()
	s, role := discardStore(t)
	if _, e := s.db.Exec("INSERT INTO items(character_id,space,slot,template,durability,origin) VALUES(?,0,9,101010373,20,'discard-test')", role); e != nil {
		t.Fatal(e)
	}
	if _, e := s.Discard(ctx, role, DiscardRequest{Space: 0, Slot: 9, Template: 101010373, Count: 2}); e == nil {
		t.Fatal("discarding two pieces of one equipment row must be refused")
	}
	if _, e := s.Discard(ctx, role, DiscardRequest{Space: 0, Slot: 9, Template: 101010373, Count: 1}); e != nil {
		t.Fatal(e)
	}
	var rows int
	if e := s.db.QueryRow("SELECT count(*) FROM items WHERE character_id=? AND slot=9", role).Scan(&rows); e != nil {
		t.Fatal(e)
	}
	if rows != 0 {
		t.Fatalf("equipment row survived the discard (%d rows)", rows)
	}
}
