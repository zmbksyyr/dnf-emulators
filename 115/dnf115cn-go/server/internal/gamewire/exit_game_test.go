package gamewire

import (
	"bytes"
	"encoding/binary"
	"testing"
)

func TestStage3ExitGameReplyAndValidation(t *testing.T) {
	for _, destination := range []byte{0, 1} {
		request := make([]byte, 16)
		request[0] = destination
		if err := ValidateMenu(3, request); err != nil {
			t.Fatalf("destination %d must be accepted: %v", destination, err)
		}
	}
	bad := make([]byte, 16)
	bad[0] = 2
	if err := ValidateMenu(3, bad); err == nil {
		t.Fatal("exit destination > 1 must be rejected")
	}
	bad = make([]byte, 16)
	bad[0] = 1
	bad[15] = 1
	if err := ValidateMenu(3, bad); err == nil {
		t.Fatal("non-zero exit padding must be rejected")
	}
	if err := ValidateMenu(3, make([]byte, 15)); err == nil {
		t.Fatal("short exit request must be rejected")
	}

	reply := ExitGameReply(ExitGameReplyValueDefault)
	if len(reply) != 16 {
		t.Fatalf("exit reply bytes = %d, want 16", len(reply))
	}
	if reply[0] != 1 || binary.LittleEndian.Uint32(reply[1:5]) != 0 {
		t.Fatalf("exit reply head = % x", reply[:5])
	}
	if !bytes.Equal(reply[5:], make([]byte, 11)) {
		t.Fatalf("exit reply tail must be zero: % x", reply[5:])
	}
	nonZero := ExitGameReply(0x11223344)
	if nonZero[0] != 1 || binary.LittleEndian.Uint32(nonZero[1:5]) != 0x11223344 || !bytes.Equal(nonZero[5:], make([]byte, 11)) {
		t.Fatalf("non-zero reply encoding = % x", nonZero)
	}
	if bytes.Equal(reply, MenuAck()) {
		t.Fatal("CMD3 reply must not reuse the 5-byte CMD7 menu ack")
	}
}
