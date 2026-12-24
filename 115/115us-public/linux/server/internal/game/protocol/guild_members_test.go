package protocol

import (
	"encoding/hex"
	"strings"
	"testing"
)

func TestGuildMembers67NativeReadOrder(t *testing.T) {
	// Synthetic layout vector following the native calls, not a live capture.
	hexBody := `01000000 01000000 47 0200 0100
 0a000000 01000000 41 01000000 42 7300 0102030405060708
 09000000 0a0b0c0d 0e 01000000 43 0f101112
 13000000 14000000 15000000 16 17000000 18000000 19000000 1a000000`
	p, err := hex.DecodeString(strings.Join(strings.Fields(hexBody), ""))
	if err != nil {
		t.Fatal(err)
	}
	list, err := DecodeGuildMembers67(p, 1)
	if err != nil {
		t.Fatal(err)
	}
	if string(list.EncodedGuildName) != "G" || list.HeaderWord != 2 || len(list.Members) != 1 {
		t.Fatalf("header: %+v", list)
	}
	m := list.Members[0]
	if m.NativeID != 10 || string(m.EncodedName) != "A" || string(m.EncodedSecondaryName) != "B" || m.Word != 115 ||
		m.PrefixFlags != [8]byte{1, 2, 3, 4, 5, 6, 7, 8} || m.Value != 9 || m.RawValue != [4]byte{10, 11, 12, 13} || m.Flag != 14 ||
		string(m.EncodedExtraName) != "C" || m.DetailFlags != [4]byte{15, 16, 17, 18} || m.Values != [3]uint32{19, 20, 21} ||
		m.TailFlag != 22 || m.TailValues != [4]uint32{23, 24, 25, 26} {
		t.Fatalf("member layout: %+v", m)
	}
	for n := 0; n < len(p); n++ {
		if _, err := DecodeGuildMembers67(p[:n], 1); err == nil {
			t.Fatalf("accepted truncation at %d", n)
		}
	}
	if _, err = DecodeGuildMembers67(append(p, 0), 1); err == nil {
		t.Fatal("accepted another opcode's tail")
	}
	if _, err = DecodeGuildMembers67(p, 2); err == nil {
		t.Fatal("accepted wrong guild")
	}
	p[21] = 'z'
	if string(m.EncodedName) != "A" {
		t.Fatal("snapshot aliases packet buffer")
	}
}

func TestGuildMembers67CountIsBoundedByPacket(t *testing.T) {
	p := []byte{1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 255, 255}
	if _, err := DecodeGuildMembers67(p, 1); err == nil {
		t.Fatal("untrusted count allocated missing members")
	}
	p[10], p[11] = 0, 0
	if result, err := DecodeGuildMembers67(p, 1); err != nil || len(result.Members) != 0 {
		t.Fatalf("empty list: %+v %v", result, err)
	}
}
