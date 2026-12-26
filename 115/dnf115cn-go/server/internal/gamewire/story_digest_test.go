package gamewire

import (
	"bytes"
	"encoding/hex"
	"testing"
)

func TestStage5StoryDigestWire(t *testing.T) {
	// Real captured request 1438 has an empty decrypted body (13-byte frame).
	if err := ValidateStoryDigestRequest(nil); err != nil {
		t.Fatalf("empty story digest request rejected: %v", err)
	}
	if err := ValidateStoryDigestRequest([]byte{1}); err == nil {
		t.Fatal("non-empty story digest request accepted")
	}
	got := StoryDigestSnapshot(115)
	want, _ := hex.DecodeString("73000000000000000000000000000000")
	if !bytes.Equal(got, want) {
		t.Fatalf("StoryDigestSnapshot(115) = %x, want %x", got, want)
	}
	if StoryDigestCommandOpcode != 1438 || StoryDigestNotificationOpcode != 1370 {
		t.Fatalf("story digest opcodes = %d/%d", StoryDigestCommandOpcode, StoryDigestNotificationOpcode)
	}
}
