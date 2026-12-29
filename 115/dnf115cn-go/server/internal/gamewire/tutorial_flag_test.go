package gamewire

import "testing"

func TestStage5TutorialFlagAck(t *testing.T) {
	if TutorialFlagOpcode != 143 || TutorialFlagAckSize != 16 {
		t.Fatalf("tutorial flag constants = opcode %d ack size %d", TutorialFlagOpcode, TutorialFlagAckSize)
	}

	first := TutorialFlagAck()
	second := TutorialFlagAck()
	if len(first) != 16 || len(second) != 16 {
		t.Fatalf("tutorial flag ack lengths = %d, %d, want 16, 16", len(first), len(second))
	}
	if first[0] != 1 {
		t.Fatalf("tutorial flag ack status = %d, want 1", first[0])
	}
	for i := 1; i < 16; i++ {
		if first[i] != 0 {
			t.Fatalf("tutorial flag ack byte[%d] = %d, want 0", i, first[i])
		}
		if second[i] != 0 {
			t.Fatalf("second tutorial flag ack byte[%d] = %d, want 0", i, second[i])
		}
	}
	if &first[0] == &second[0] {
		t.Fatal("TutorialFlagAck must allocate a fresh backing array on each call")
	}
	first[0] = 0x7f
	if second[0] != 1 {
		t.Fatalf("mutating first ack changed second ack status to %d", second[0])
	}
}
