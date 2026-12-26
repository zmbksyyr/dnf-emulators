package gamewire

import (
	"bytes"
	"encoding/hex"
	"testing"
)

func TestStage5UiGuideWire(t *testing.T) {
	// Captured decrypted CMD495 bodies: guide 16 and guide 65.
	for _, tc := range []struct {
		hex   string
		guide byte
	}{
		{"1000000001000000", 16},
		{"4100000001000000", 65},
	} {
		body, err := hex.DecodeString(tc.hex)
		if err != nil {
			t.Fatal(err)
		}
		guide, err := ParseUiGuideCompleted(body)
		if err != nil || guide != tc.guide {
			t.Fatalf("ParseUiGuideCompleted(%s) = %d, %v; want %d", tc.hex, guide, err, tc.guide)
		}
	}
	for _, bad := range [][]byte{
		{0x10, 0, 0, 0, 0, 0, 0, 0},
		{0x10, 0, 0, 0, 1, 1, 0, 0},
		{0x80, 0, 0, 0, 1, 0, 0, 0},
		make([]byte, 7),
	} {
		if _, err := ParseUiGuideCompleted(bad); err == nil {
			t.Fatalf("invalid ui guide body accepted: %x", bad)
		}
	}

	empty, err := BuildUiGuideSnapshot(nil, DefaultUiGuideTrailer())
	if err != nil || !bytes.Equal(empty, make([]byte, 8)) {
		t.Fatalf("empty ui guide snapshot = %x, %v; want 8 zero bytes", empty, err)
	}
	got, err := BuildUiGuideSnapshot([]byte{65, 16, 65}, DefaultUiGuideTrailer())
	if err != nil {
		t.Fatal(err)
	}
	want, _ := hex.DecodeString("0210410000000000")
	if !bytes.Equal(got, want) {
		t.Fatalf("ui guide snapshot = %x, want %x", got, want)
	}
	three, err := BuildUiGuideSnapshot([]byte{3, 1, 2}, DefaultUiGuideTrailer())
	if err != nil || len(three) != 16 || three[0] != 3 || !bytes.Equal(three[1:4], []byte{1, 2, 3}) {
		t.Fatalf("three-guide snapshot = %x, %v", three, err)
	}
	if _, err := BuildUiGuideSnapshot([]byte{128}, DefaultUiGuideTrailer()); err == nil {
		t.Fatal("out-of-range guide accepted")
	}
	if _, err := BuildUiGuideSnapshot(nil, []byte{0, 0, 0}); err == nil {
		t.Fatal("wrong trailer length accepted")
	}
}
