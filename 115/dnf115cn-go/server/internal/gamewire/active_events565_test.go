package gamewire

import (
	"encoding/binary"
	"testing"
)

func TestActiveEvents565PlainLayout(t *testing.T) {
	body, err := ActiveEvents565([]uint16{812, 627, 1007})
	if err != nil {
		t.Fatal(err)
	}
	if len(body)%4 != 0 {
		t.Fatalf("length %d not 4-byte aligned", len(body))
	}
	if got := binary.LittleEndian.Uint16(body[0:]); got != 3 {
		t.Fatalf("count=%d want 3", got)
	}
	// first entry: u16 id, u32 color, u32 start len, u32 end len, u8 hasDetails; 15 bytes each
	want := []uint16{627, 812, 1007}
	off := 2
	for i, id := range want {
		if got := binary.LittleEndian.Uint16(body[off:]); got != id {
			t.Fatalf("entry[%d] id=%d want %d", i, got, id)
		}
		if got := binary.LittleEndian.Uint32(body[off+2:]); got != 0 {
			t.Fatalf("entry[%d] color=%d want 0", i, got)
		}
		if got := binary.LittleEndian.Uint32(body[off+6:]); got != 0 {
			t.Fatalf("entry[%d] start len=%d want 0", i, got)
		}
		if got := binary.LittleEndian.Uint32(body[off+10:]); got != 0 {
			t.Fatalf("entry[%d] end len=%d want 0", i, got)
		}
		if body[off+14] != 0 {
			t.Fatalf("entry[%d] hasDetails=%d want 0", i, body[off+14])
		}
		off += 15
	}
	// terminator plus zero padding
	for i := off; i < len(body); i++ {
		if body[i] != 0 {
			t.Fatalf("byte %d after entries = %d want 0", i, body[i])
		}
	}
	if got, wantLen := len(body), 2+3*15+1; (got+3)/4*4 != got || got < wantLen || got-wantLen > 3 {
		t.Fatalf("length=%d want %d padded to 4 (got len %d)", got, wantLen, got)
	}
}

func TestActiveEvents565RejectsInvalid(t *testing.T) {
	if _, err := ActiveEvents565([]uint16{0}); err == nil {
		t.Fatal("id 0 accepted")
	}
	if _, err := ActiveEvents565([]uint16{11000}); err == nil {
		t.Fatal("id 11000 accepted")
	}
	if _, err := ActiveEvents565([]uint16{627, 627}); err == nil {
		t.Fatal("duplicate accepted")
	}
	if body, err := ActiveEvents565(nil); err != nil || len(body) != 4 || !(body[0] == 0 && body[1] == 0) {
		t.Fatalf("empty list: body=%x err=%v", body, err)
	}
}
