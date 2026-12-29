package gamewire

import (
	"encoding/hex"
	"testing"
)

func TestCapturedSingleAndTenBoxRequests(t *testing.T) {
	for raw, want := range map[string]uint32{"4800010000000000": 1, "48000a0000000000": 10} {
		p, _ := hex.DecodeString(raw)
		slot, n, e := DecodeWeightedBooster(p)
		if e != nil || slot != 72 || n != want {
			t.Fatal(slot, n, e)
		}
	}
	for _, raw := range []string{"", "4800", "4800000000000000", "4800010000000100", "4800650000000000"} {
		p, _ := hex.DecodeString(raw)
		if _, _, e := DecodeWeightedBooster(p); e == nil {
			t.Fatal("malformed accepted", raw)
		}
	}
}
