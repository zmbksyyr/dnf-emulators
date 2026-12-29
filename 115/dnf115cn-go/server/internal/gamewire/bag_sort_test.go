package gamewire

import (
	"encoding/binary"
	"os"
	"testing"
)

func loadBagSortFixture(t *testing.T, name string) []byte {
	t.Helper()
	b, err := os.ReadFile("testdata/" + name)
	if err != nil {
		t.Fatal(err)
	}
	return b
}

func TestDecodeBagSortRealRequest49(t *testing.T) {
	b := loadBagSortFixture(t, "cmd20-request-49.decrypted.bin")
	req, err := DecodeBagSort(b)
	if err != nil {
		t.Fatalf("decode: %v", err)
	}
	if req.A != 768 || req.Count != 380 {
		t.Fatalf("A/count = %d/%d, want 768/380", req.A, req.Count)
	}
	if req.Permutation[122] != 131 || req.Permutation[131] != 122 {
		t.Fatalf("122<->131 mapping = %d,%d", req.Permutation[122], req.Permutation[131])
	}
	if req.Permutation[65] != 65 || req.Permutation[68] != 68 {
		t.Fatalf("identity slots changed: 65->%d 68->%d", req.Permutation[65], req.Permutation[68])
	}
	for old, next := range req.Permutation {
		if old != 122 && old != 131 && next != uint16(old) {
			t.Fatalf("unexpected mapping %d->%d", old, next)
		}
	}
}

func TestDecodeBagSortRealRequest124(t *testing.T) {
	b := loadBagSortFixture(t, "cmd20-request-124.decrypted.bin")
	req, err := DecodeBagSort(b)
	if err != nil {
		t.Fatalf("decode: %v", err)
	}
	if req.A != 512 || req.Count != 380 {
		t.Fatalf("A/count = %d/%d, want 512/380", req.A, req.Count)
	}
	want := map[int]uint16{66: 83, 67: 71, 68: 66, 69: 67, 70: 68, 71: 69, 83: 70}
	for old, next := range want {
		if req.Permutation[old] != next {
			t.Fatalf("p[%d] = %d, want %d", old, req.Permutation[old], next)
		}
	}
	for old, next := range req.Permutation {
		if _, ok := want[old]; !ok && next != uint16(old) {
			t.Fatalf("unexpected mapping %d->%d", old, next)
		}
	}
}

func TestDecodeBagSortRejectsMalformed(t *testing.T) {
	base := loadBagSortFixture(t, "cmd20-request-124.decrypted.bin")
	cases := []struct {
		name string
		mut  func([]byte) []byte
	}{
		{"short", func(b []byte) []byte { return b[:767] }},
		{"count", func(b []byte) []byte {
			c := append([]byte(nil), b...)
			binary.LittleEndian.PutUint16(c[2:], 379)
			return c
		}},
		{"duplicate", func(b []byte) []byte {
			c := append([]byte(nil), b...)
			binary.LittleEndian.PutUint16(c[4+25*2:], binary.LittleEndian.Uint16(c[4+24*2:]))
			return c
		}},
		{"missing", func(b []byte) []byte {
			c := append([]byte(nil), b...)
			binary.LittleEndian.PutUint16(c[4+25*2:], 380)
			return c
		}},
		{"trailer", func(b []byte) []byte {
			c := append([]byte(nil), b...)
			binary.LittleEndian.PutUint16(c[764:], 1)
			return c
		}},
	}
	for _, tc := range cases {
		t.Run(tc.name, func(t *testing.T) {
			if _, err := DecodeBagSort(tc.mut(base)); err == nil {
				t.Fatal("malformed CMD20 accepted")
			}
		})
	}
}
