package gamewire

import (
	"bytes"
	"encoding/binary"
	"testing"
)

func TestNamespaceInitialization565Layout(t *testing.T) {
	body, err := NamespaceInitialization565(2, 33, 22)
	if err != nil {
		t.Fatal(err)
	}
	// Mirrors the CN 56.5.15.0 reference edge channelIdentity:
	// u32 ServerID, u32 channel ID, u32 0, u32 channel type.
	want := []uint32{2, 33, 0, 22}
	if len(body) != 16 {
		t.Fatalf("namespace565 length=%d want16", len(body))
	}
	for i, value := range want {
		if got := binary.LittleEndian.Uint32(body[i*4:]); got != value {
			t.Fatalf("namespace565 u32[%d]=%d want%d", i, got, value)
		}
	}
	if bytes.Equal(body, make([]byte, 16)) {
		t.Fatal("namespace565 must not be all zero")
	}
	// A raid channel row carries its own type (ozma raid row type 76).
	raid, err := NamespaceInitialization565(2, 11, 76)
	if err != nil {
		t.Fatal(err)
	}
	if got := binary.LittleEndian.Uint32(raid[12:]); got != 76 {
		t.Fatalf("raid namespace type=%d want76", got)
	}
	// Legacy fixture shape: type 0 keeps the last u32 zero.
	legacy, err := NamespaceInitialization565(1, 10, 0)
	if err != nil {
		t.Fatal(err)
	}
	if binary.LittleEndian.Uint32(legacy[12:]) != 0 {
		t.Fatalf("legacy namespace type=%d want0", binary.LittleEndian.Uint32(legacy[12:]))
	}
	for _, pair := range [][2]uint32{{0, 10}, {1, 0}, {0x10000, 1}, {1, 0x10000}} {
		if _, err := NamespaceInitialization565(pair[0], pair[1], 22); err == nil {
			t.Fatalf("invalid namespace accepted: %v", pair)
		}
	}
	if _, err := NamespaceInitialization565(1, 10, 256); err == nil {
		t.Fatal("channel type above one byte accepted")
	}
}
