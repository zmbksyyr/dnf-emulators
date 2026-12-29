package gamewire

import (
	"dnflocal/internal/characters"
	"testing"
)

// 145a94bd5 consumes one byte and stores it at info+0x664, the field every
// client odyssey test compares with 5. The retained native cursor oracle
// places that byte at 305+len(name) for name lengths 11 and 20, so the offset
// must follow the name length and must not disturb its neighbours.
func TestUserInfoBasicCarriesCharacterModeAtNameRelativeOffset(t *testing.T) {
	for _, tc := range []struct {
		name string
		mode byte
	}{
		{"LocalTest01", 0},
		{"AAAAAAAAAAAAAAAAAAAA", 5},
		{"奥德赛角色", 5},
	} {
		b, e := UserInfoBasic(7, tc.name, 16, 1, 3, tc.mode)
		if e != nil {
			t.Fatal(tc.name, e)
		}
		// Native offsets count GBK bytes, not Go UTF-8 string bytes.
		wireName, e := characters.EncodeName(tc.name)
		if e != nil {
			t.Fatal(e)
		}
		tc.name = string(wireName)
		if len(b) != 442+len(tc.name) {
			t.Fatalf("%s: envelope length %d", tc.name, len(b))
		}
		if b[305+len(tc.name)] != tc.mode {
			t.Fatalf("%s: mode byte at %d is %d, want %d", tc.name, 305+len(tc.name), b[305+len(tc.name)], tc.mode)
		}
		if b[301+len(tc.name)] != 0 || b[306+len(tc.name)] != 0 {
			t.Fatalf("%s: mode write disturbed neighbouring fields", tc.name)
		}
		if b[180+len(tc.name)] != 0 {
			t.Fatalf("%s: worn-appearance envelope placeholder changed", tc.name)
		}
	}
}

// The odyssey byte is the client's own mode selector, so a normal character
// keeps the byte the previous packets already carried.
func TestUserInfoBasicOrdinaryModeStaysZero(t *testing.T) {
	b, e := UserInfoBasic(9, "666", 0, 1, 5, 0)
	if e != nil {
		t.Fatal(e)
	}
	if b[308] != 0 {
		t.Fatalf("ordinary character carried mode %d", b[308])
	}
}

// Worn equipment is inserted at 180+len(name), in front of the mode byte, so
// the client reads the mode at 305+len(name)+35*wornRows. The empty probe and
// the live six-item actor packet agree: 305+7 = 312, and the real packet's
// 145a94bd5 read sits at 522 = 312+6*35.
func TestWornEquipmentShiftsTheCharacterModeByte(t *testing.T) {
	const name = "4447777"
	base, e := UserInfoBasic(12, name, 17, 1, 4, 5)
	if e != nil {
		t.Fatal(e)
	}
	for _, count := range []int{0, 1, 6} {
		items := make([]characters.Item, 0, count)
		for slot := 0; slot < count; slot++ {
			items = append(items, characters.Item{Space: 3, Slot: 12 + uint16(slot), Template: 101010912 + uint32(slot)})
		}
		b, e := BasicWithEquipment(base, name, items)
		if e != nil {
			t.Fatal(count, e)
		}
		index := 305 + len(name) + 35*count
		if len(b) != 442+len(name)+35*count {
			t.Fatalf("%d worn rows: length %d", count, len(b))
		}
		if b[index] != 5 {
			t.Fatalf("%d worn rows: mode byte at %d is %d", count, index, b[index])
		}
	}
}
