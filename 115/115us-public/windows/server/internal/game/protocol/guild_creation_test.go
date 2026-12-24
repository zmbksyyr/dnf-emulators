package protocol

import (
	"bytes"
	"testing"
)

// Literal vectors come from the native writer/reader sequences, not a
// round-trip through our encoder. They establish body layout only, not live
// transport or runtime codepage compatibility.
func TestGuildCreationNativeBodyLayouts(t *testing.T) {
	if err := DecodeGuildCreateBody([]byte{1, 0, 0, 0}); err != nil {
		t.Fatal(err)
	}
	for _, p := range [][]byte{nil, {1}, {0, 0, 0, 1}, {2, 0, 0, 0}, {1, 0, 0, 0, 0}} {
		if err := DecodeGuildCreateBody(p); err == nil {
			t.Fatalf("accepted create body %x", p)
		}
	}
	r, err := DecodeGuildApproverBody([]byte{2, 3, 0, 0, 0, 'a', 'b', 'c'})
	if err != nil || r.Selector != 2 || string(r.EncodedName) != "abc" {
		t.Fatalf("approver: %+v %v", r, err)
	}
	for _, p := range [][]byte{nil, {0, 1, 0, 0, 0, 'a'}, {20, 1, 0, 0, 0, 'a'}, {1, 0, 0, 0, 0}, {1, 255, 255, 255, 255}, {1, 1, 0, 0, 0, 'a', 'b'}} {
		if _, err := DecodeGuildApproverBody(p); err == nil {
			t.Fatalf("accepted approver body %x", p)
		}
	}
	for _, p := range [][]byte{nil, {2}, {1, 0}} {
		if _, err := DecodeGuildApprovalBody(p); err == nil {
			t.Fatalf("accepted approval body %x", p)
		}
	}
	for _, value := range []byte{0, 1} {
		got, err := DecodeGuildApprovalBody([]byte{value})
		if err != nil || got != (value == 1) {
			t.Fatalf("approval %d: %v %v", value, got, err)
		}
	}
	p, err := GuildCreatedPayload(0x12345678, []byte("abc"))
	if err != nil || !bytes.Equal(p, []byte{0x78, 0x56, 0x34, 0x12, 3, 0, 0, 0, 'a', 'b', 'c'}) {
		t.Fatalf("created: %x %v", p, err)
	}
	if _, err = GuildApprovalResultPayload(2); err == nil {
		t.Fatal("database pending enum must not be sent as a native result")
	}
}

func TestGuildTextBoundsAndOwnership(t *testing.T) {
	p := []byte{3, 0, 0, 0, 'a', 'b', 'c'}
	name, err := DecodeGuildTextBody(p)
	if err != nil {
		t.Fatal(err)
	}
	p[4] = 'z'
	if string(name) != "abc" {
		t.Fatal("decoded checked name aliases reusable network buffer")
	}
	for _, p := range [][]byte{{1, 0, 0}, {255, 255, 255, 255}, {3, 0, 0, 0, 'a', 'b'}, {3, 0, 0, 0, 'a', 0, 'b'}} {
		if _, err := DecodeGuildTextBody(p); err == nil {
			t.Fatalf("accepted text body %x", p)
		}
	}
}

func TestGuildNameCheckRequestCapturedPadding(t *testing.T) {
	// Cloud events.jsonl line 59052, 2026-10-22T15:44:44.5868225Z.
	// This is captured decrypted C2S data, not a locally generated round trip.
	p := []byte{4, 0, 0, 0, 'c', 'e', 's', 'e', 0, 0, 0, 0, 0, 0, 0, 0}
	name, err := DecodeGuildNameCheckRequest(p)
	if err != nil || string(name) != "cese" {
		t.Fatalf("captured name: %q %v", name, err)
	}
	if _, err = DecodeGuildTextBody(p); err == nil {
		t.Fatal("body-only decoder unexpectedly accepts transport padding")
	}
	for n := 0; n < len(p); n++ {
		if _, err = DecodeGuildNameCheckRequest(p[:n]); err == nil {
			t.Fatalf("accepted truncated padded frame at %d", n)
		}
	}
	bad := append([]byte(nil), p...)
	bad[15] = 1
	if _, err = DecodeGuildNameCheckRequest(bad); err == nil {
		t.Fatal("accepted nonzero padding")
	}
	if _, err = DecodeGuildNameCheckRequest(append(p, make([]byte, 16)...)); err == nil {
		t.Fatal("accepted a redundant encrypted block")
	}
	p[4] = 'x'
	if string(name) != "cese" {
		t.Fatal("decoded name aliases transport buffer")
	}
}
