package gamewire

import (
	"encoding/binary"
	"testing"
)

func TestAdventureCollectionQueryNotifyLayout(t *testing.T) {
	body, err := AdventureCollectionQueryNotify(1, []uint32{100261068}, []uint32{0})
	if err != nil {
		t.Fatalf("build: %v", err)
	}
	want := []byte{}
	want = binary.LittleEndian.AppendUint32(want, 1)
	want = binary.LittleEndian.AppendUint32(want, 1)
	want = binary.LittleEndian.AppendUint32(want, 100261068)
	want = binary.LittleEndian.AppendUint32(want, 1)
	want = binary.LittleEndian.AppendUint32(want, 0)
	if len(body) != len(want) {
		t.Fatalf("len = %d, want %d", len(body), len(want))
	}
	for i := range body {
		if body[i] != want[i] {
			t.Fatalf("byte %d = %d, want %d", i, body[i], want[i])
		}
	}
}
