package gamewire

import (
	"bytes"
	"dnflocal/internal/characters"
	"encoding/binary"
	"testing"
)

func TestAttachActorBasic565EquipmentWritesWornRows(t *testing.T) {
	base, err := UserInfoBasic565(2, "理塘王", 0, 1, 6)
	if err != nil {
		t.Fatal(err)
	}
	if len(base) != 885 {
		t.Fatalf("base length=%d", len(base))
	}
	items := []characters.Item{
		{Space: 3, Slot: 21, Template: 24002},
		{Space: 3, Slot: 12, Template: 401040095},
		{Space: 0, Slot: 9, Template: 20002},
		{Space: 3, Slot: 19, Template: 20002},
	}
	got, err := AttachActorBasic565Equipment(base, items)
	if err != nil {
		t.Fatal(err)
	}
	if want := 885 + 35*3; len(got) != want {
		t.Fatalf("len=%d want %d", len(got), want)
	}
	if !IsEntry565ActorBasic(got) {
		t.Fatal("enriched body no longer recognized as 56.5 actor_basic")
	}
	nameLen := int(binary.LittleEndian.Uint32(base[185:189]))
	pos := 185 + 4 + nameLen + 6
	if pos != 201 {
		t.Fatalf("row count position=%d want 201", pos)
	}
	if got[pos] != 3 {
		t.Fatalf("row count=%d want 3", got[pos])
	}
	// slots ascending: 12,19,21
	wantSlots := []byte{12, 19, 21}
	wantTemplates := []uint32{401040095, 20002, 24002}
	for i := 0; i < 3; i++ {
		row := got[pos+1+i*35 : pos+1+(i+1)*35]
		if row[0] != wantSlots[i] || binary.LittleEndian.Uint32(row[1:5]) != wantTemplates[i] {
			t.Fatalf("row %d slot=%d template=%d", i, row[0], binary.LittleEndian.Uint32(row[1:5]))
		}
		// row[5:9] is the u32 extension length read by 0x145047f10 mode 0x32.
		if binary.LittleEndian.Uint32(row[5:9]) != 0 {
			t.Fatalf("row %d extension length=%d, want 0", i, binary.LittleEndian.Uint32(row[5:9]))
		}
		for j := 9; j < 35; j++ {
			if row[j] != 0 {
				t.Fatalf("row %d optional byte %d=%d, want zero", i, j, row[j])
			}
		}
	}
	// Bytes before and after the inserted rows stay unchanged apart from shift.
	if !bytes.Equal(got[:pos], base[:pos]) {
		t.Fatal("prefix changed")
	}
	if !bytes.Equal(got[pos+1+35*3:], base[pos+1:]) {
		t.Fatal("suffix changed")
	}
}

// TestAttachActorBasic565EquipmentEightRowsWithAccessorySlots replays the
// slot/template set from the crashing 2026-12-25 actor_basic packet
// (send-000039, 8 rows including slot 19 necklace 20002) and walks the bytes
// with the native 0x14392ddc0 reader shape: 35 bytes per row, with a u32
// extension length after the template that must be 0 for ordinary gear.
func TestAttachActorBasic565EquipmentEightRowsWithAccessorySlots(t *testing.T) {
	base, err := UserInfoBasic565(2, "理塘王", 0, 1, 6)
	if err != nil {
		t.Fatal(err)
	}
	items := []characters.Item{
		{Space: 3, Slot: 21, Template: 400320513},
		{Space: 3, Slot: 19, Template: 20002},
		{Space: 3, Slot: 12, Template: 401040095},
		{Space: 3, Slot: 14, Template: 100050240},
		{Space: 3, Slot: 15, Template: 400170171},
		{Space: 3, Slot: 16, Template: 400120172},
		{Space: 3, Slot: 17, Template: 400270175},
		{Space: 3, Slot: 18, Template: 400220171},
	}
	got, err := AttachActorBasic565Equipment(base, items)
	if err != nil {
		t.Fatal(err)
	}
	if want := len(base) + 8*35; len(got) != want {
		t.Fatalf("len=%d want %d", len(got), want)
	}
	if !IsEntry565ActorBasic(got) {
		t.Fatal("8-row body rejected by IsEntry565ActorBasic")
	}
	pos := 201
	if got[pos] != 8 {
		t.Fatalf("row count=%d want 8", got[pos])
	}
	wantSlots := []byte{12, 14, 15, 16, 17, 18, 19, 21}
	wantTemplates := []uint32{401040095, 100050240, 400170171, 400120172, 400270175, 400220171, 20002, 400320513}
	off := pos + 1
	for i, wantSlot := range wantSlots {
		row := got[off : off+35]
		if row[0] != wantSlot {
			t.Fatalf("row %d slot=%d want %d", i, row[0], wantSlot)
		}
		if tpl := binary.LittleEndian.Uint32(row[1:5]); tpl != wantTemplates[i] {
			t.Fatalf("row %d template=%d want %d", i, tpl, wantTemplates[i])
		}
		if ext := binary.LittleEndian.Uint32(row[5:9]); ext != 0 {
			t.Fatalf("row %d extension length=%d (0x%x), native reader would read past row", i, ext, ext)
		}
		for j := 9; j < 35; j++ {
			if row[j] != 0 {
				t.Fatalf("row %d byte %d=%d, want 0", i, j, row[j])
			}
		}
		off += 35
	}
	// The slot-19 row's first bytes are the key regression signature.
	row19 := got[pos+1+6*35 : pos+1+7*35]
	if want := []byte{19, 0x22, 0x4e, 0, 0, 0, 0, 0, 0}; !bytes.Equal(row19[:9], want) {
		t.Fatalf("slot19 head=% x want % x", row19[:9], want)
	}
	if off != pos+1+8*35 {
		t.Fatalf("native reader ended at %d want %d", off, pos+1+8*35)
	}
	if !bytes.Equal(got[off:], base[pos+1:]) {
		t.Fatal("suffix after 8 rows differs from base")
	}
}

// TestAttachActorBasic565EquipmentSevenRowsStayAligned verifies the 7-row
// no-accessory case still parses cleanly with the corrected 35-byte rows.
func TestAttachActorBasic565EquipmentSevenRowsStayAligned(t *testing.T) {
	base, err := UserInfoBasic565(2, "理塘王", 0, 1, 6)
	if err != nil {
		t.Fatal(err)
	}
	items := []characters.Item{
		{Space: 3, Slot: 12, Template: 401040095},
		{Space: 3, Slot: 14, Template: 100050240},
		{Space: 3, Slot: 15, Template: 400170171},
		{Space: 3, Slot: 16, Template: 400120172},
		{Space: 3, Slot: 17, Template: 400270175},
		{Space: 3, Slot: 18, Template: 400220171},
		{Space: 3, Slot: 21, Template: 400320513},
	}
	got, err := AttachActorBasic565Equipment(base, items)
	if err != nil {
		t.Fatal(err)
	}
	if want := len(base) + 7*35; len(got) != want {
		t.Fatalf("len=%d want %d", len(got), want)
	}
	pos := 201
	if got[pos] != 7 {
		t.Fatalf("row count=%d want 7", got[pos])
	}
	off := pos + 1
	wantSlots := []byte{12, 14, 15, 16, 17, 18, 21}
	for i, wantSlot := range wantSlots {
		row := got[off : off+35]
		if row[0] != wantSlot || binary.LittleEndian.Uint32(row[5:9]) != 0 {
			t.Fatalf("row %d slot=%d extLen=%d", i, row[0], binary.LittleEndian.Uint32(row[5:9]))
		}
		off += 35
	}
	if !bytes.Equal(got[off:], base[pos+1:]) {
		t.Fatal("suffix after 7 rows differs from base")
	}
}

func TestAttachActorBasic565EquipmentEmptyKeepsBase(t *testing.T) {
	base, err := UserInfoBasic565(2, "理塘王", 0, 1, 6)
	if err != nil {
		t.Fatal(err)
	}
	got, err := AttachActorBasic565Equipment(base, []characters.Item{{Space: 0, Slot: 9, Template: 20002}})
	if err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(got, base) {
		t.Fatal("no worn items should leave the structural base unchanged")
	}
	if _, err := AttachActorBasic565Equipment(base[:884], nil); err == nil {
		t.Fatal("short base accepted")
	}
}
