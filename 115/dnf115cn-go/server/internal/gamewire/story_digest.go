package gamewire

import (
	"encoding/binary"
	"fmt"
)

const (
	StoryDigestCommandOpcode      uint16 = 1438
	StoryDigestNotificationOpcode uint16 = 1370
	StoryDigestSnapshotSize              = 16
)

// StoryDigestSnapshot encodes StoryDigestCn115.Snapshot(level): uint32 LE
// level at [0:4], followed by 12 zero bytes.
func StoryDigestSnapshot(level uint32) []byte {
	body := make([]byte, StoryDigestSnapshotSize)
	binary.LittleEndian.PutUint32(body[:4], level)
	return body
}

// ValidateStoryDigestRequest checks the opcode 1438 request body. The client
// sends a 13-byte frame (13-byte header plus empty plaintext body).
func ValidateStoryDigestRequest(plain []byte) error {
	if len(plain) != 0 {
		return fmt.Errorf("story digest request body length = %d, want 0", len(plain))
	}
	return nil
}
