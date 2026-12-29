package gamewire

const (
	TutorialFlagOpcode  uint16 = 143
	TutorialFlagAckSize        = 16
)

// TutorialFlagAck encodes the 16-byte opcode 143 success acknowledgement from
// Cn115TutorialFlagHandler (array[16] = {1, 0, ...}). Each call allocates a new
// slice so callers cannot alias the wire body.
func TutorialFlagAck() []byte {
	b := make([]byte, TutorialFlagAckSize)
	b[0] = 1
	return b
}
