package gamewire

import (
	"encoding/binary"
	"testing"
)

func TestFatigueActionUsesCaptured58NotReference54(t *testing.T) {
	p := make([]byte, 64)
	binary.LittleEndian.PutUint16(p, 66)
	binary.LittleEndian.PutUint32(p[7:], 58)
	slot, e := DecodeFatigueAction55(p)
	if e != nil || slot != 66 {
		t.Fatal(slot, e)
	}
	p[7] = 54
	if _, e = DecodeFatigueAction55(p); e == nil {
		t.Fatal("reference action accepted")
	}
	p[7] = 58
	p[11] = 1
	if _, e = DecodeFatigueAction55(p); e == nil {
		t.Fatal("unknown action parameter accepted")
	}
	ack := FatiguePotionUsed55(66)
	if len(ack) != 8 || ack[0] != 1 || binary.LittleEndian.Uint16(ack[1:]) != 66 || binary.LittleEndian.Uint32(ack[4:]) != 58 {
		t.Fatal(ack)
	}
}
