package gamewire

import (
	"encoding/binary"
	"testing"
)

func TestAdventureCollectionNotifyLayout(t *testing.T) {
	body, err := AdventureCollectionNotify([]uint32{100261068}, 10, 20260916)
	if err != nil {
		t.Fatalf("build: %v", err)
	}
	if got := binary.LittleEndian.Uint32(body[:4]); got != 1 {
		t.Fatalf("mode = %d, want 1", got)
	}
	if body[4] != 0 || binary.LittleEndian.Uint32(body[5:9]) != 0 || binary.LittleEndian.Uint16(body[9:11]) != 10 {
		t.Fatalf("session echo header wrong: %x", body[4:11])
	}
	if got := binary.LittleEndian.Uint32(body[11:15]); got != 20260916 {
		t.Fatalf("date = %d", got)
	}
	for _, v := range body[15:19] {
		if v != 0 {
			t.Fatalf("u8x4 not zero")
		}
	}
	blobLen := binary.LittleEndian.Uint32(body[19:23])
	if blobLen != 0x2418 {
		t.Fatalf("blob length = %#x, want 0x2418", blobLen)
	}
	blob := body[23 : 23+blobLen]
	if got := binary.LittleEndian.Uint32(blob[0x70:]); got != 100261068 {
		t.Fatalf("pair key = %d", got)
	}
	if got := binary.LittleEndian.Uint32(blob[0x74:]); got != 1 {
		t.Fatalf("pair status = %d, want 1", got)
	}
	if got := binary.LittleEndian.Uint32(blob[0x78:]); got != 0 {
		t.Fatalf("second pair must stay zero, got %d", got)
	}
	rest := body[23+blobLen:]
	if got := binary.LittleEndian.Uint32(rest[:4]); got != 0 {
		t.Fatalf("wstr(0x11) length = %d", got)
	}
	if got := binary.LittleEndian.Uint16(rest[4:6]); got != 0 {
		t.Fatalf("entry count = %d", got)
	}
	// 尾部:u32 + u16 + u8 + wstr(0x1e) u32 + 组数 u32,全部为 0。
	wantTail := []byte{0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0}
	if len(rest[6:]) != len(wantTail) {
		t.Fatalf("tail length = %d, want %d", len(rest[6:]), len(wantTail))
	}
	for i, v := range rest[6:] {
		if v != wantTail[i] {
			t.Fatalf("tail[%d] = %d", i, v)
		}
	}
}

func TestAdventureCollectionNotifyRejects(t *testing.T) {
	if _, err := AdventureCollectionNotify([]uint32{0}, 10, 20260916); err == nil {
		t.Fatalf("zero template must be rejected")
	}
	many := make([]uint32, 0x401)
	for i := range many {
		many[i] = uint32(i + 1)
	}
	if _, err := AdventureCollectionNotify(many, 10, 20260916); err == nil {
		t.Fatalf("over-long template list must be rejected")
	}
}
