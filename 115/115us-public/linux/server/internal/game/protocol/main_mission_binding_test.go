package protocol

import (
	"bytes"
	"encoding/hex"
	"testing"
)

func TestMainMissionBindingNativeLayout(t *testing.T) {
	// Native NOTI2623, 20261002 capture: only the eight-byte character name
	// is anonymized to "role0001". All counts and native numeric cells remain.
	for _, body := range []string{
		"00000000",
		"01000000010000000308000000726f6c65303030310100000000000000",
		"01000000010000000308000000726f6c65303030310200000000000000",
	} {
		p, err := hex.DecodeString(body)
		if err != nil {
			t.Fatal(err)
		}
		info, consumed, err := DecodeCharacterBindContents(append(append([]byte(nil), p...), 0x5a, 0xa5))
		if err != nil || consumed != len(p) {
			t.Fatalf("native binding consumption: %d, %v", consumed, err)
		}
		out, err := info.Payload()
		if err != nil || !bytes.Equal(out, p) {
			t.Fatal("binding bytes or tail changed")
		}
		if len(info.Groups) == 1 && (len(info.Groups[0]) != 1 || string(info.Groups[0][0].Name) != "role0001" || info.Groups[0][0].NativeByte != 3) {
			t.Fatal("binding field offsets")
		}
		for n := 0; n < len(p); n++ {
			if _, _, err := DecodeCharacterBindContents(p[:n]); err == nil {
				t.Fatalf("truncated binding payload accepted at %d", n)
			}
		}
	}
	for _, p := range [][]byte{{255, 255, 255, 255}, {1, 0, 0, 0, 255, 255, 255, 255}, {1, 0, 0, 0, 1, 0, 0, 0, 3, 255, 255, 255, 255, 0, 0, 0, 0, 0, 0, 0, 0}} {
		if _, _, err := DecodeCharacterBindContents(p); err == nil {
			t.Fatal("malformed binding size accepted")
		}
	}
}
