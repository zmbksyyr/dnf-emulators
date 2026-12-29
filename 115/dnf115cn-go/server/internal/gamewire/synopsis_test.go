package gamewire

import (
	"bytes"
	"encoding/hex"
	"testing"
)

func TestStage5SynopsisWire(t *testing.T) {
	for _, tc := range []struct {
		hex string
		id  int32
	}{
		{"0002000000", 2},
		{"0002000000000000", 2},
	} {
		body, err := hex.DecodeString(tc.hex)
		if err != nil {
			t.Fatal(err)
		}
		got, err := ParseSynopsisReadID(body)
		if err != nil || got != tc.id {
			t.Fatalf("ParseSynopsisReadID(%s) = %d, %v; want %d", tc.hex, got, err, tc.id)
		}
	}
	if _, err := ParseSynopsisReadID(make([]byte, 7)); err == nil {
		t.Fatal("invalid synopsis request length accepted")
	}
	got, err := SynopsisSnapshot([]int32{2, 13})
	if err != nil {
		t.Fatal(err)
	}
	want, _ := hex.DecodeString("000200020000000d0000000000000000")
	if !bytes.Equal(got, want) {
		t.Fatalf("synopsis snapshot = %x, want %x", got, want)
	}
	empty, err := SynopsisSnapshot(nil)
	if err != nil || !bytes.Equal(empty, make([]byte, 8)) {
		t.Fatalf("empty synopsis snapshot = %x, %v", empty, err)
	}
	if _, err := SynopsisSnapshot([]int32{-1}); err == nil {
		t.Fatal("negative synopsis id accepted")
	}
}
