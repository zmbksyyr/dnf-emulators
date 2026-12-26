package main

import "encoding/binary"

// Current-client capture 2026-09-15: CMD132 -> NOTI23/24 -> CMD35 ->
// bodyless-in-intent CMD15, 43 ms after the scene response. That one CMD15
// completes the return; sending NOTI27 there reopens the cancelled selector.
func consumeSelectorReturnFinalizer(pending *bool, command uint16, body []byte) bool {
	if !*pending || command != 15 || len(body) != 8 || binary.LittleEndian.Uint32(body) != 0 {
		return false
	}
	*pending = false
	return true
}
