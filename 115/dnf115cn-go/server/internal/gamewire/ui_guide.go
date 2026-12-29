package gamewire

import (
	"encoding/binary"
	"fmt"
	"sort"
)

const (
	UiGuideCommandOpcode      uint16 = 495
	UiGuideNotificationOpcode uint16 = 426
	UiGuideTrailerSize               = 5
)

// DefaultUiGuideTrailer returns the five-byte trailer from the reference
// server configuration (uiGuideTrailerHex = "0000000000").
func DefaultUiGuideTrailer() []byte {
	return make([]byte, UiGuideTrailerSize)
}

// ParseUiGuideCompleted mirrors UiGuideCn115.ParseCompleted: the decrypted
// request body must be 8 bytes with u32 LE guide <= 127, byte 4 == 1 and the
// remaining three bytes zero. It returns the guide index.
func ParseUiGuideCompleted(body []byte) (byte, error) {
	if len(body) != 8 {
		return 0, fmt.Errorf("ui guide request body length = %d, want 8", len(body))
	}
	if binary.LittleEndian.Uint32(body[:4]) > 127 {
		return 0, fmt.Errorf("ui guide index outside range")
	}
	if body[4] != 1 {
		return 0, fmt.Errorf("ui guide completion marker = %d, want 1", body[4])
	}
	for _, b := range body[5:] {
		if b != 0 {
			return 0, fmt.Errorf("ui guide request padding is non-zero")
		}
	}
	return body[0], nil
}

// BuildUiGuideSnapshot mirrors UiGuideCn115.Build: completed guides are
// deduplicated and sorted ascending, then encoded as [count][guides...][trailer]
// padded to an 8-byte boundary.
func BuildUiGuideSnapshot(completed []byte, trailer []byte) ([]byte, error) {
	if len(trailer) != UiGuideTrailerSize {
		return nil, fmt.Errorf("ui guide trailer length = %d, want %d", len(trailer), UiGuideTrailerSize)
	}
	guides := append([]byte(nil), completed...)
	for _, guide := range guides {
		if guide > 127 {
			return nil, fmt.Errorf("ui guide index %d outside range", guide)
		}
	}
	sort.Slice(guides, func(i, j int) bool { return guides[i] < guides[j] })
	unique := guides[:0]
	for _, guide := range guides {
		if len(unique) == 0 || unique[len(unique)-1] != guide {
			unique = append(unique, guide)
		}
	}
	size := (1 + len(unique) + UiGuideTrailerSize + 7) / 8 * 8
	body := make([]byte, size)
	body[0] = byte(len(unique))
	copy(body[1:], unique)
	copy(body[1+len(unique):], trailer)
	return body, nil
}
