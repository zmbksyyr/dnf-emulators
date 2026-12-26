package gamewire

import (
	"encoding/hex"
	"testing"
)

func TestCapturedDeliveryTriggerHasReasonNotPadding(t *testing.T) {
	p, _ := hex.DecodeString("2100650c100000000000000000000000")
	q, e := QuestID(33, p)
	if e != nil || q != 3173 {
		t.Fatalf("%d %v", q, e)
	}
	for _, index := range []int{5, 8, 9, 15} {
		b := append([]byte(nil), p...)
		b[index] = 1
		if _, e := QuestID(33, b); e == nil {
			t.Fatalf("unsupported field %d accepted", index)
		}
	}
}
