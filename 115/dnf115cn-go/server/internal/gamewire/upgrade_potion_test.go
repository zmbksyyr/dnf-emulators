package gamewire

import (
	"bytes"
	"encoding/binary"
	"testing"
)

func TestEncodeUpgradePotionTimersWire(t *testing.T) {
	if got := EncodeUpgradePotionTimers(nil); got != nil {
		t.Fatalf("empty timers = %x, want nil", got)
	}
	one := EncodeUpgradePotionTimers([]UpgradePotionTimer{{Item: 10004744, Seconds: 180}})
	if len(one) != 16 || one[0] != 1 {
		t.Fatalf("one timer len=%d body=%x", len(one), one)
	}
	if binary.LittleEndian.Uint32(one[1:5]) != 10004744 || int32(binary.LittleEndian.Uint32(one[5:9])) != 180 {
		t.Fatalf("one timer payload = %x", one)
	}
	if !bytes.Equal(one[9:], make([]byte, 7)) {
		t.Fatalf("one timer padding = %x", one[9:])
	}
	two := EncodeUpgradePotionTimers([]UpgradePotionTimer{{Item: 10004744, Seconds: 180}, {Item: 10004745, Seconds: 179}})
	if len(two) != 24 || two[0] != 2 {
		t.Fatalf("two timers len=%d body=%x", len(two), two)
	}
	if binary.LittleEndian.Uint32(two[1:5]) != 10004744 || int32(binary.LittleEndian.Uint32(two[5:9])) != 180 ||
		binary.LittleEndian.Uint32(two[9:13]) != 10004745 || int32(binary.LittleEndian.Uint32(two[13:17])) != 179 {
		t.Fatalf("two timers payload = %x", two)
	}
	if !bytes.Equal(two[17:], make([]byte, 7)) {
		t.Fatalf("two timers padding = %x", two[17:])
	}
}
