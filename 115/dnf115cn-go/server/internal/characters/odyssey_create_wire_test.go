package characters

import (
	"encoding/binary"
	"testing"
)

// clientCreateBody reproduces what the current create sender (141a345b0)
// hands to the transport: the profession byte, a u32 name length, the name,
// then the ten option bytes the dialog fills in. The transport pads the
// plaintext to an eight-byte boundary, which is why longer names arrive with
// trailing zero bytes our parser has to tolerate.
func clientCreateBody(name string, options []byte) []byte {
	body := []byte{16}
	body = binary.LittleEndian.AppendUint32(body, uint32(len(name)))
	body = append(body, []byte(name)...)
	body = append(body, options...)
	for len(body)%8 != 0 {
		body = append(body, 0)
	}
	return body
}

// Arad Odyssey is chosen in the create dialog, whose answer lands at option
// index 8 (value 2). It must survive parsing for every padding length the
// transport can produce, because the create handler decides the character's
// mode from these bytes before the role is committed.
func TestCreateRequestKeepsOdysseyDialogOption(t *testing.T) {
	ordinary := []byte{0, 0, 0, 0, 0xff, 0, 1, 0, 0, 0}
	odyssey := append([]byte(nil), ordinary...)
	odyssey[creationModeIndex] = odysseyDialogMode
	// Name lengths 7/11/1 produce two, six and zero padding bytes respectively.
	for _, name := range []string{"Seven77", "ElevenChars", "A"} {
		body := clientCreateBody(name, odyssey)
		job, got, options, err := CreateRequest(body)
		if err != nil {
			t.Fatalf("%s: %v", name, err)
		}
		if job != 16 || got != name {
			t.Fatalf("%s: job=%d name=%q", name, job, got)
		}
		if len(options) < creationModeIndex+1 || options[creationModeIndex] != odysseyDialogMode {
			t.Fatalf("%s: odyssey answer lost in %x", name, options)
		}
		if mode := CharacterMode(options); mode != CharacterModeOdyssey {
			t.Fatalf("%s: mode %d", name, mode)
		}
		if growth := CreationGrowth(options); growth != 1 {
			t.Fatalf("%s: growth %d", name, growth)
		}
	}
	for _, name := range []string{"Seven77", "ElevenChars", "A"} {
		_, _, options, err := CreateRequest(clientCreateBody(name, ordinary))
		if err != nil {
			t.Fatalf("%s: %v", name, err)
		}
		if mode := CharacterMode(options); mode != CharacterModeOrdinary {
			t.Fatalf("%s: ordinary creation became mode %d", name, mode)
		}
	}
}

// The bytes past the option block are cipher padding, never a second record:
// a non-zero tail must still be refused instead of being read as options.
func TestCreateRequestRefusesNonZeroPadding(t *testing.T) {
	options := []byte{0, 0, 0, 0, 0xff, 0, 1, 0, 0, 0}
	body := clientCreateBody("ElevenChars", options)
	body[len(body)-1] = 0x7f
	if _, _, _, err := CreateRequest(body); err == nil {
		t.Fatal("non-zero creation tail was accepted")
	}
}
