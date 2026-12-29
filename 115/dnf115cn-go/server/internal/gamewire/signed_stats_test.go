package gamewire

import (
	"encoding/binary"
	"testing"
)

func TestPVFNegativeElementResistanceIsSigned(t *testing.T) {
	b, e := PackedStats(map[string]float32{"[hp max]": 490, "[mp max]": 510, "[light resistance]": -20, "[dark resistance]": -20})
	if e != nil {
		t.Fatal(e)
	}
	if int16(binary.LittleEndian.Uint16(b[20:])) != -200 || int16(binary.LittleEndian.Uint16(b[22:])) != -200 {
		t.Fatal("negative PVF resistance was clamped or rejected")
	}
}
