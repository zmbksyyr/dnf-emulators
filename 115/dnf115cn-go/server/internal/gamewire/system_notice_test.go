package gamewire

import (
	"encoding/binary"
	"testing"
)

func TestSystemNoticeUsesGBKLengthAndBounds(t *testing.T) {
	b, e := SystemNotice(10, "缺少材料")
	if e != nil || len(b) != 24 || b[0] != 3 || binary.LittleEndian.Uint16(b[1:]) != 10 || binary.LittleEndian.Uint32(b[4:]) != 8 {
		t.Fatal(b, e)
	}
	long := make([]rune, 256)
	for i := range long {
		long[i] = '中'
	}
	if _, e = SystemNotice(10, string(long)); e == nil {
		t.Fatal("oversized native string accepted")
	}
}
