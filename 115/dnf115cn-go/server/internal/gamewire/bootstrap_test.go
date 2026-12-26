package gamewire

import (
	"bytes"
	"encoding/binary"
	"testing"
)

func TestBootstrapIncludesNativeChannelIdentity(t *testing.T) {
	frame, e := BootstrapChannel(make([]byte, 334), "Test", 1, 10)
	if e != nil {
		t.Fatal(e)
	}
	plain := make([]byte, len(frame)-16)
	for i, c := range frame[16:] {
		plain[i] = ((c << 6) | (c >> 2)) ^ 0xb5
	}
	if int(binary.LittleEndian.Uint32(plain)) != len(plain)-4 {
		t.Fatal("size")
	}
	if !bytes.HasSuffix(plain, []byte{0x38, 1, 0x40, 10}) {
		t.Fatalf("identity omitted: %x", plain[len(plain)-8:])
	}
}

func TestNativeChecksumFixture(t *testing.T) {
	// Expected value comes from executing exact CN function 1471161f0 in
	// the native-code oracle, recorded in checksum-fixture.json.
	b := ServerFrame(0, 1, []byte("CN-stage1-checksum-fixture"))
	if got := binary.LittleEndian.Uint32(b[11:15]); got != 0xe37d0cc6 {
		t.Fatalf("native checksum mismatch: %x", got)
	}
	if binary.LittleEndian.Uint32(b[3:7]) != uint32(len(b)) {
		t.Fatal("wire size")
	}
}
