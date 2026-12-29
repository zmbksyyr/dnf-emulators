package nudp

import (
	"bytes"
	"encoding/binary"
	"errors"
	"testing"
)

func TestChecksum32Vector(t *testing.T) {
	if got, want := Checksum32([]byte("123456789")), uint32(0xdeefc3e9); got != want {
		t.Fatalf("checksum: got 0x%08x, want 0x%08x", got, want)
	}
}

func TestPayloadCodecGoldenAndRoundTrip(t *testing.T) {
	if got, want := EncodePayload(DefaultPayloadState, []byte{0x00}), []byte{0xd6}; !bytes.Equal(got, want) {
		t.Fatalf("default-state golden: got %x, want %x", got, want)
	}
	plain := make([]byte, 256)
	for i := range plain {
		plain[i] = byte(i)
	}
	states := []uint32{
		0x00000000,
		0x00000001,
		0x00003eb5,
		DefaultPayloadState,
		0xdead3eb5,
		0xffffffff,
	}
	for _, state := range states {
		encoded := EncodePayload(state, plain)
		// state 0 means XOR 0 and rotate 0: the codec is intentionally identity.
		if state&0xffff != 0 && bytes.Equal(encoded, plain) {
			t.Fatalf("state %#x left payload unchanged", state)
		}
		if got := DecodePayload(state, encoded); !bytes.Equal(got, plain) {
			t.Fatalf("state %#x round trip mismatch", state)
		}
		// Only the low 16 bits participate.
		huge := state | 0xabcd0000
		if got := EncodePayload(huge, plain); !bytes.Equal(got, encoded) {
			t.Fatalf("state %#x high bits affected encode", state)
		}
		if got := DecodePayload(huge, encoded); !bytes.Equal(got, plain) {
			t.Fatalf("state %#x high bits affected decode", state)
		}
	}
	if got := DecodePayload(0, nil); len(got) != 0 {
		t.Fatalf("empty decode returned %d bytes", len(got))
	}
}

func TestACKRoundTripAndLayout(t *testing.T) {
	state := uint32(0x3f0a)
	ack := ACK{PeerIndex: 7, Bitmap: []byte{0x01, 0x00, 0x00, 0x00, 0x08, 0x81}}
	wire, err := EncodeACK(state, ack)
	if err != nil {
		t.Fatal(err)
	}
	if len(wire) != 4+len(ack.Bitmap)+2 {
		t.Fatalf("wire length %d", len(wire))
	}
	if wire[0] != byte(TypeACK) || wire[1] != ack.PeerIndex {
		t.Fatalf("header %x", wire[:4])
	}
	if got := binary.LittleEndian.Uint16(wire[2:4]); got != uint16(len(ack.Bitmap)) {
		t.Fatalf("L = %d", got)
	}
	if bytes.Equal(wire[4:4+len(ack.Bitmap)], ack.Bitmap) {
		t.Fatal("bitmap was not codec-encoded")
	}
	plain := append([]byte{0, 7, byte(len(ack.Bitmap)), 0}, ack.Bitmap...)
	if got, want := binary.LittleEndian.Uint16(wire[len(wire)-2:]), uint16(Checksum32(plain)); got != want {
		t.Fatalf("ack checksum: got 0x%04x, want 0x%04x", got, want)
	}
	got, err := DecodeACK(state, wire)
	if err != nil {
		t.Fatal(err)
	}
	if got.PeerIndex != ack.PeerIndex || !bytes.Equal(got.Bitmap, ack.Bitmap) {
		t.Fatalf("round trip mismatch: %+v", got)
	}
}

func TestACKRejectsInvalidWire(t *testing.T) {
	state := uint32(0x5a5a)
	wire, err := EncodeACK(state, ACK{PeerIndex: 2, Bitmap: []byte{1, 2, 3, 4, 5}})
	if err != nil {
		t.Fatal(err)
	}
	if _, err := EncodeACK(state, ACK{}); !errors.Is(err, ErrInvalidLength) {
		t.Fatalf("empty encode: %v", err)
	}
	if _, err := EncodeACK(state, ACK{Bitmap: make([]byte, MaxPayloadLength+1)}); !errors.Is(err, ErrInvalidLength) {
		t.Fatalf("oversize encode: %v", err)
	}

	checksumTamper := append([]byte(nil), wire...)
	checksumTamper[len(checksumTamper)-1] ^= 1
	if _, err := DecodeACK(state, checksumTamper); !errors.Is(err, ErrChecksum) {
		t.Fatalf("checksum tamper: %v", err)
	}
	bitmapTamper := append([]byte(nil), wire...)
	bitmapTamper[4] ^= 1
	if _, err := DecodeACK(state, bitmapTamper); !errors.Is(err, ErrChecksum) {
		t.Fatalf("bitmap tamper: %v", err)
	}
	if _, err := DecodeACK(state, wire[:len(wire)-1]); !errors.Is(err, ErrTruncated) {
		t.Fatalf("truncated: %v", err)
	}
	if _, err := DecodeACK(state, append(append([]byte(nil), wire...), 0)); !errors.Is(err, ErrTrailing) {
		t.Fatalf("trailing: %v", err)
	}
	zeroLength := append([]byte(nil), wire...)
	zeroLength[2], zeroLength[3] = 0, 0
	if _, err := DecodeACK(state, zeroLength); !errors.Is(err, ErrInvalidLength) {
		t.Fatalf("zero length: %v", err)
	}
	wrongType := append([]byte(nil), wire...)
	wrongType[0] = byte(TypeReliable)
	if _, err := DecodeACK(state, wrongType); !errors.Is(err, ErrInvalidType) {
		t.Fatalf("wrong type: %v", err)
	}
}

func TestReliableRoundTrip(t *testing.T) {
	cases := []DataPacket{
		{Type: TypeReliable, FromID: 3, Seq: 1, Flag: 0, Flag2: 0, Payload: []byte("reliable")},
		{Type: TypeReliable, FromID: 0xff, Seq: 0x89abcdef, Flag: 0x5a, Flag2: 0xc3, Payload: []byte{0, 1, 2}},
		{Type: TypeReliable, FromID: 9, Seq: 0xffffffff, Flag: 1, Flag2: 0, Payload: []byte{0xff}},
	}
	states := []uint32{DefaultPayloadState, 0x00000000, 0xdead0700}
	for _, p := range cases {
		for _, state := range states {
			wire, err := EncodeData(state, p)
			if err != nil {
				t.Fatal(err)
			}
			header := 9
			if p.Flag != 0 {
				header = 10
			}
			if len(wire) != header+len(p.Payload)+4 {
				t.Fatalf("wire length %d, header %d, payload %d", len(wire), header, len(p.Payload))
			}
			if wire[0] != byte(TypeReliable) || wire[1] != p.FromID || wire[8] != p.Flag {
				t.Fatalf("reliable header %x", wire[:header])
			}
			if got := binary.LittleEndian.Uint32(wire[2:6]); got != p.Seq {
				t.Fatalf("seq %#x, want %#x", got, p.Seq)
			}
			if got := binary.LittleEndian.Uint16(wire[6:8]); got != uint16(len(p.Payload)) {
				t.Fatalf("L = %d", got)
			}
			if p.Flag != 0 && wire[9] != p.Flag2 {
				t.Fatalf("flag2 = %#x", wire[9])
			}
			plain := make([]byte, header+len(p.Payload))
			copy(plain[:header], wire[:header])
			copy(plain[header:], p.Payload)
			if got, want := binary.LittleEndian.Uint32(wire[header+len(p.Payload):]), Checksum32(plain); got != want {
				t.Fatalf("checksum: got %#x, want %#x", got, want)
			}
			got, err := DecodeData(state, wire)
			if err != nil {
				t.Fatal(err)
			}
			if got.Type != p.Type || got.FromID != p.FromID || got.Seq != p.Seq ||
				got.Flag != p.Flag || got.Flag2 != p.Flag2 || !bytes.Equal(got.Payload, p.Payload) {
				t.Fatalf("round trip mismatch: got %+v, want %+v", got, p)
			}
		}
	}
}

func TestUnreliableRoundTripAndLayout(t *testing.T) {
	state := uint32(0x04453eb5)
	p := DataPacket{Type: TypeUnreliable, FromID: 4, Seq: 0x01020304, Payload: []byte("unreliable")}
	wire, err := EncodeData(state, p)
	if err != nil {
		t.Fatal(err)
	}
	if len(wire) != 8+len(p.Payload)+4 || wire[0] != byte(TypeUnreliable) || wire[1] != p.FromID {
		t.Fatalf("unreliable wire %x", wire)
	}
	if got := binary.LittleEndian.Uint32(wire[2:6]); got != p.Seq {
		t.Fatalf("seq %#x", got)
	}
	plain := make([]byte, 8+len(p.Payload))
	copy(plain[:8], wire[:8])
	copy(plain[8:], p.Payload)
	if got, want := binary.LittleEndian.Uint32(wire[len(wire)-4:]), Checksum32(plain); got != want {
		t.Fatalf("checksum: got %#x, want %#x", got, want)
	}
	got, err := DecodeData(state, wire)
	if err != nil {
		t.Fatal(err)
	}
	if got.Type != p.Type || got.FromID != p.FromID || got.Seq != p.Seq ||
		got.Flag != 0 || got.Flag2 != 0 || !bytes.Equal(got.Payload, p.Payload) {
		t.Fatalf("round trip mismatch: got %+v, want %+v", got, p)
	}
}

func TestDataRejectsInvalidInput(t *testing.T) {
	state := uint32(0x1234)
	valid := DataPacket{Type: TypeReliable, FromID: 1, Seq: 1, Flag: 0x10, Flag2: 0x20, Payload: []byte{1, 2, 3}}
	wire, err := EncodeData(state, valid)
	if err != nil {
		t.Fatal(err)
	}

	bad := []struct {
		name string
		p    DataPacket
		want error
	}{
		{"ack type", DataPacket{Type: TypeACK, Payload: []byte{1}}, ErrInvalidType},
		{"unknown type", DataPacket{Type: 3, Payload: []byte{1}}, ErrInvalidType},
		{"empty", DataPacket{Type: TypeUnreliable}, ErrInvalidLength},
		{"oversize", DataPacket{Type: TypeUnreliable, Payload: make([]byte, MaxPayloadLength+1)}, ErrInvalidLength},
		{"flag2 without flag", DataPacket{Type: TypeReliable, Flag2: 1, Payload: []byte{1}}, ErrInvalidFlags},
		{"unreliable flag", DataPacket{Type: TypeUnreliable, Flag: 1, Payload: []byte{1}}, ErrInvalidFlags},
		{"unreliable flag2", DataPacket{Type: TypeUnreliable, Flag2: 1, Payload: []byte{1}}, ErrInvalidFlags},
	}
	for _, tc := range bad {
		if _, err := EncodeData(state, tc.p); !errors.Is(err, tc.want) {
			t.Fatalf("%s: got %v, want %v", tc.name, err, tc.want)
		}
	}

	tamper := append([]byte(nil), wire...)
	tamper[len(tamper)-1] ^= 1
	if _, err := DecodeData(state, tamper); !errors.Is(err, ErrChecksum) {
		t.Fatalf("checksum tamper: %v", err)
	}
	tamper = append([]byte(nil), wire...)
	tamper[10] ^= 1
	if _, err := DecodeData(state, tamper); !errors.Is(err, ErrChecksum) {
		t.Fatalf("payload tamper: %v", err)
	}
	if _, err := DecodeData(state, wire[:len(wire)-1]); !errors.Is(err, ErrTruncated) {
		t.Fatalf("truncated: %v", err)
	}
	if _, err := DecodeData(state, append(append([]byte(nil), wire...), 0)); !errors.Is(err, ErrTrailing) {
		t.Fatalf("trailing: %v", err)
	}
	for _, n := range []int{0, 1, 7, 8, 9} {
		if _, err := DecodeData(state, wire[:n]); !errors.Is(err, ErrTruncated) && !errors.Is(err, ErrInvalidLength) {
			t.Fatalf("short wire %d: %v", n, err)
		}
	}
	zeroLength := append([]byte(nil), wire[:10]...)
	zeroLength[6], zeroLength[7] = 0, 0
	if _, err := DecodeData(state, zeroLength); !errors.Is(err, ErrInvalidLength) {
		t.Fatalf("zero length: %v", err)
	}
	wrongType := append([]byte(nil), wire...)
	wrongType[0] = byte(TypeACK)
	if _, err := DecodeData(state, wrongType); !errors.Is(err, ErrInvalidType) {
		t.Fatalf("wrong type: %v", err)
	}
}

func TestPrefixRoundTripAndUDPPayload(t *testing.T) {
	peerState := uint64(0x1122334404453eb5)
	state := uint32(peerState) // low 32 bits drive both codec and peer state.
	prefix := Prefix{
		Cookie:    [8]byte{0xde, 0xad, 0xbe, 0xef, 0x01, 0x23, 0x45, 0x67},
		PeerState: peerState,
	}
	data := DataPacket{Type: TypeReliable, FromID: 2, Seq: 42, Flag: 7, Flag2: 8, Payload: []byte("hello nudp")}
	subpacket, err := EncodeData(state, data)
	if err != nil {
		t.Fatal(err)
	}
	datagram, err := WrapPrefix(prefix, subpacket)
	if err != nil {
		t.Fatal(err)
	}
	if len(datagram) != PrefixSize+len(subpacket) {
		t.Fatalf("datagram length %d", len(datagram))
	}
	if binary.LittleEndian.Uint16(datagram[0:2]) != 1 {
		t.Fatal("leading word is not 1")
	}
	if got := int(binary.LittleEndian.Uint16(datagram[2:4])); got != len(datagram) {
		t.Fatalf("declared total %d, actual %d", got, len(datagram))
	}
	if !bytes.Equal(datagram[4:12], prefix.Cookie[:]) {
		t.Fatalf("cookie raw bytes changed: %x", datagram[4:12])
	}
	if got := binary.LittleEndian.Uint64(datagram[12:20]); got != prefix.PeerState {
		t.Fatalf("peer state %#x, want %#x", got, prefix.PeerState)
	}
	if datagram[20] != 0 {
		t.Fatalf("reserved byte %#x", datagram[20])
	}
	if !bytes.Equal(datagram[PrefixSize:], subpacket) {
		t.Fatal("subject bytes changed")
	}
	gotPrefix, gotBody, err := UnwrapPrefix(datagram)
	if err != nil {
		t.Fatal(err)
	}
	if gotPrefix.Cookie != prefix.Cookie || gotPrefix.PeerState != prefix.PeerState || !bytes.Equal(gotBody, subpacket) {
		t.Fatalf("prefix round trip mismatch: %+v", gotPrefix)
	}
	decoded, err := DecodeData(uint32(gotPrefix.PeerState), gotBody)
	if err != nil {
		t.Fatal(err)
	}
	if decoded.Type != data.Type || decoded.FromID != data.FromID || decoded.Seq != data.Seq ||
		decoded.Flag != data.Flag || decoded.Flag2 != data.Flag2 || !bytes.Equal(decoded.Payload, data.Payload) {
		t.Fatalf("datapacket round trip mismatch: %+v", decoded)
	}
}

func TestPrefixRejectsInvalidInput(t *testing.T) {
	prefix := Prefix{Cookie: [8]byte{1, 2, 3, 4, 5, 6, 7, 8}, PeerState: 0x0102030405060708}
	if _, err := WrapPrefix(prefix, nil); !errors.Is(err, ErrInvalidLength) {
		t.Fatalf("empty body encode: %v", err)
	}
	if _, err := WrapPrefix(prefix, make([]byte, maxUint16-PrefixSize+1)); !errors.Is(err, ErrInvalidLength) {
		t.Fatalf("oversize encode: %v", err)
	}
	wire, err := WrapPrefix(prefix, []byte{1, 2, 3})
	if err != nil {
		t.Fatal(err)
	}
	badWord := append([]byte(nil), wire...)
	badWord[0] = 2
	if _, _, err := UnwrapPrefix(badWord); !errors.Is(err, ErrInvalidPrefix) {
		t.Fatalf("bad word: %v", err)
	}
	badTotal := append([]byte(nil), wire...)
	badTotal[2]++
	if _, _, err := UnwrapPrefix(badTotal); !errors.Is(err, ErrInvalidLength) {
		t.Fatalf("bad total: %v", err)
	}
	badReserved := append([]byte(nil), wire...)
	badReserved[20] = 1
	if _, _, err := UnwrapPrefix(badReserved); !errors.Is(err, ErrInvalidPrefix) {
		t.Fatalf("bad reserved: %v", err)
	}
	if _, _, err := UnwrapPrefix(wire[:PrefixSize-1]); !errors.Is(err, ErrTruncated) {
		t.Fatalf("short prefix: %v", err)
	}
	if _, _, err := UnwrapPrefix(wire[:PrefixSize]); !errors.Is(err, ErrInvalidLength) {
		t.Fatalf("declared prefix without body: %v", err)
	}
}
