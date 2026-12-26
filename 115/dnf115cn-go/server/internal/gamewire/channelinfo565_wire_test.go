package gamewire

import (
	"bytes"
	"encoding/binary"
	"testing"
)

func rol8(x byte, n uint) byte { return (x << n) | (x >> (8 - n)) }

func TestChannelInfo565WireRoundTrip(t *testing.T) {
	body, err := ChannelInfo565(ChannelInfo565Input{
		SessionKeys: bytes.Repeat([]byte{0x5a}, ChannelInfoSessionKeyBytes),
		ServerTime:  1798051482,
		RandomSeed:  205302807,
		ServerID:    1,
		ChannelID:   10,
		ServerType:  0,
		TimeSync:    1798051482,
	})
	if err != nil {
		t.Fatal(err)
	}
	if len(body) != 362 {
		t.Fatalf("body length = %d, want 362", len(body))
	}
	wire := ChannelInfo565Wire(body)
	if len(wire) != 16+4+len(body) {
		t.Fatalf("wire length = %d, want %d", len(wire), 16+4+len(body))
	}
	if wire[0] != 0 || binary.LittleEndian.Uint16(wire[1:]) != 1 {
		t.Fatalf("header kind/id = %d/%d, want 0/1", wire[0], binary.LittleEndian.Uint16(wire[1:]))
	}
	if got := binary.LittleEndian.Uint32(wire[3:]); got != uint32(len(wire)) {
		t.Fatalf("totalLen = %d, want %d", got, len(wire))
	}
	// Independent client-side inverse: sub_14933C000 = ROL8(cipher,6)^0xB5.
	plain := make([]byte, len(wire)-16)
	for i, c := range wire[16:] {
		plain[i] = rol8(c, 6) ^ 0xb5
	}
	if got := binary.LittleEndian.Uint32(plain[:4]); got != uint32(len(body)) {
		t.Fatalf("decoded length prefix = %d, want %d", got, len(body))
	}
	if !bytes.Equal(plain[4:], body) {
		t.Fatalf("decoded protobuf differs from body")
	}
	// Wire must not be ordinary slot-1 cryptoref output; first ciphertext byte
	// of the proper C000 encoding for this vector is 0x7f (see encoder inverse).
	if wire[16] != 0x7f {
		t.Fatalf("first ciphertext byte = %#x, want 0x7f", wire[16])
	}
}

func TestChannelInfo565OptionalField30002(t *testing.T) {
	base := ChannelInfo565Input{
		SessionKeys: bytes.Repeat([]byte{0x33}, ChannelInfoSessionKeyBytes),
		ServerID:    1, ChannelID: 10,
	}
	off, err := ChannelInfo565(base)
	if err != nil {
		t.Fatal(err)
	}
	on := base
	on.MTPacketXOR = true
	body, err := ChannelInfo565(on)
	if err != nil {
		t.Fatal(err)
	}
	if bytes.Contains(off, []byte{0x90, 0xd3, 0x0e}) {
		t.Fatalf("default payload unexpectedly contains field30002")
	}
	if !bytes.HasSuffix(body, []byte{0x90, 0xd3, 0x0e, 0x01}) {
		t.Fatalf("enabled payload does not end with field30002=1: %x", body[len(body)-6:])
	}
}
