// Package wiretext is the transitional boundary between the server's internal
// UTF-8 text and the client's global wire text codepage (DFO.exe data global
// 0x14F0FC530, read by every length-prefixed writeString/readString field).
//
// DFO_WIRE_TEXT_UTF8=1 pins that boundary to UTF-8, which is what the
// chinese-input plugin does in the same batch with wire_codepage=65001. Flipping
// only one side breaks guild names, oath history, channel scripts, the avatar
// inventory notice and friend text, so the two switches ship and roll back
// together. Delete this package once B-1 is accepted and the flag is gone.
package wiretext

import (
	"bytes"
	"fmt"
	"os"
	"strings"
	"unicode/utf8"

	"golang.org/x/text/encoding/simplifiedchinese"
)

// MaxNameBytes is the byte budget for one player-visible name on the wire. It
// matches parseName in protocol/characters.go, the only length constraint left
// after the client naming edit box keeps its unbounded [ctrl+0x5E4].
const MaxNameBytes = 31

// UTF8 reports whether this process sends and receives wire text as UTF-8.
func UTF8() bool { return os.Getenv("DFO_WIRE_TEXT_UTF8") == "1" }

// NameLimit returns the byte cap a length-prefixed field accepts: the single
// 31-byte name budget once the wire is UTF-8, otherwise the legacy per-field cap
// that was sized for GBK's two bytes per Han character.
func NameLimit(legacy int) int {
	if UTF8() {
		return MaxNameBytes
	}
	return legacy
}

// Encode converts internal text to wire bytes.
func Encode(text string) ([]byte, error) {
	if text == "" {
		return nil, fmt.Errorf("wire text: empty")
	}
	if UTF8() {
		if !utf8.ValidString(text) || strings.ContainsRune(text, 0) {
			return nil, fmt.Errorf("wire text %q is not valid UTF-8", text)
		}
		return []byte(text), nil
	}
	encoded, err := simplifiedchinese.GBK.NewEncoder().Bytes([]byte(text))
	if err != nil {
		return nil, fmt.Errorf("wire text cannot be encoded as GBK: %w", err)
	}
	decoded, err := simplifiedchinese.GBK.NewDecoder().Bytes(encoded)
	if err != nil || !bytes.Equal(decoded, []byte(text)) {
		return nil, fmt.Errorf("wire text %q cannot roundtrip through GBK", text)
	}
	return encoded, nil
}

// Decode converts wire bytes to internal text. Under UTF-8 an undecodable byte
// sequence is refused instead of replaced: the client's UTF-8 converter yields
// U+FFFD for invalid bytes, and storing that would hide a codepage mismatch.
func Decode(raw []byte) (string, error) {
	if len(raw) == 0 {
		return "", fmt.Errorf("wire text: empty")
	}
	if UTF8() {
		if bytes.IndexByte(raw, 0) >= 0 || !utf8.Valid(raw) {
			return "", fmt.Errorf("wire text is not valid UTF-8")
		}
		return string(raw), nil
	}
	text, err := simplifiedchinese.GBK.NewDecoder().Bytes(raw)
	if err != nil {
		return "", fmt.Errorf("wire text cannot be decoded as GBK: %w", err)
	}
	encoded, err := simplifiedchinese.GBK.NewEncoder().Bytes(text)
	if err != nil || !bytes.Equal(encoded, raw) {
		return "", fmt.Errorf("wire text is not a GBK roundtrip")
	}
	return string(text), nil
}
