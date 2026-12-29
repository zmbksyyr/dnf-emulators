package gamewire

import (
	"bytes"
	"encoding/binary"
	"encoding/hex"
	"testing"
)

func TestEncodeUpgradeTicketFailure(t *testing.T) {
	if got := hex.EncodeToString(EncodeUpgradeTicketFailure(UpgradeTicketFailureCode)); got != "00010000" {
		t.Fatalf("failure = %s, want 00010000", got)
	}
}

func TestEncodeUpgradeTicketSuccessFixedLayout(t *testing.T) {
	out, err := EncodeUpgradeTicketSuccess(UpgradeTicketResultInput{
		Mode: 0, SourceSlot: 65, Remaining: 2, ConsumedProtectionSlot: -1, Method: 1,
		PreviousLevel: 0, Won: true, FailureResult: 1, NewLevel: 1,
		TargetSpace: 0, TargetSlot: 13, Gold: 3446,
	})
	if err != nil {
		t.Fatalf("encode: %v", err)
	}
	if len(out) != 44 {
		t.Fatalf("len = %d, want 44", len(out))
	}
	if out[0] != 1 || out[1] != 0 || out[10] != 1 || out[11] != 0 || out[12] != 0 || out[13] != 1 || out[14] != 0 {
		t.Fatalf("header bytes = %x", out[:19])
	}
	if binary.LittleEndian.Uint16(out[2:4]) != 65 || binary.LittleEndian.Uint32(out[4:8]) != 2 {
		t.Fatalf("source/remaining = %x", out[2:8])
	}
	if binary.LittleEndian.Uint16(out[8:10]) != 0xffff || binary.LittleEndian.Uint16(out[17:19]) != 0xffff {
		t.Fatalf("reserved -1 fields = %x", out)
	}
	if binary.LittleEndian.Uint16(out[19:21]) != 0 || binary.LittleEndian.Uint32(out[21:25]) != 3446 {
		t.Fatalf("tailA/gold = %x", out[19:25])
	}
	for i := 25; i < 44; i++ {
		if out[i] != 0 {
			t.Fatalf("byte %d = %#x, want 0", i, out[i])
		}
	}
}

func TestEncodeUpgradeTicketSuccessPortableLayout(t *testing.T) {
	var ext [12]byte
	for i := range ext {
		ext[i] = byte(i + 1)
	}
	out, err := EncodeUpgradeTicketSuccess(UpgradeTicketResultInput{
		Mode: 1, SourceSlot: 68, Remaining: 0, ConsumedProtectionSlot: -1, Method: 0,
		PreviousLevel: 3, Won: false, FailureResult: 2, NewLevel: 2,
		TargetSpace: 3, TargetSlot: 14, Gold: 3446, StateExtension: ext,
	})
	if err != nil {
		t.Fatalf("encode: %v", err)
	}
	if len(out) != 44 || out[12] != 2 || out[10] != 0 || out[13] != 2 || out[14] != 3 {
		t.Fatalf("unexpected receipt %x", out)
	}
	if binary.LittleEndian.Uint16(out[19:21]) != 0xffff {
		t.Fatalf("portable tailA = %x, want -1", out[19:21])
	}
	if binary.LittleEndian.Uint32(out[21:25]) != 0 {
		t.Fatalf("portable gold snapshot = %d, want 0", binary.LittleEndian.Uint32(out[21:25]))
	}
	if !bytes.Equal(out[25:37], ext[:]) || !bytes.Equal(out[37:42], make([]byte, 5)) {
		t.Fatalf("extension/trailer = %x", out[25:42])
	}
	for i := 42; i < 44; i++ {
		if out[i] != 0 {
			t.Fatalf("padding %d = %#x", i, out[i])
		}
	}
}

func TestEncodeUpgradeTicketSuccessDestructionRewards(t *testing.T) {
	out, err := EncodeUpgradeTicketSuccess(UpgradeTicketResultInput{
		Mode: 0, SourceSlot: 65, Remaining: 1, ConsumedProtectionSlot: -1, Method: 1,
		PreviousLevel: 12, Won: false, FailureResult: 3, NewLevel: 0,
		TargetSpace: 0, TargetSlot: 13,
		Rewards: []UpgradeTicketReward{{Slot: 7, Item: 1234, Count: 2}},
	})
	if err != nil {
		t.Fatalf("encode: %v", err)
	}
	if len(out) != 56 || out[12] != 3 || out[19] != 1 {
		t.Fatalf("len=%d receipt=%x", len(out), out)
	}
	if binary.LittleEndian.Uint16(out[20:22]) != 7 || binary.LittleEndian.Uint32(out[22:26]) != 1234 || binary.LittleEndian.Uint32(out[26:30]) != 2 {
		t.Fatalf("reward = %x", out[20:30])
	}
	if binary.LittleEndian.Uint16(out[30:32]) != 0 {
		t.Fatalf("tailA offset after rewards = %x", out[30:32])
	}
	if _, err := EncodeUpgradeTicketSuccess(UpgradeTicketResultInput{FailureResult: 0, SourceSlot: 1, TargetSlot: 1}); err == nil {
		t.Fatal("failureResult 0 accepted")
	}
}

func TestUpgradeTicketSlotsAndExtension(t *testing.T) {
	in := UpgradeTicketResultInput{
		Mode: 1, SourceSlot: 68, Remaining: 0, ConsumedProtectionSlot: 69, Method: 0,
		PreviousLevel: 3, Won: true, FailureResult: 2, NewLevel: 5, TargetSpace: 3, TargetSlot: 14,
	}
	out, err := EncodeUpgradeTicketSuccess(in)
	if err != nil {
		t.Fatal(err)
	}
	slots, ok := UpgradeTicketSlots(out)
	if !ok || len(slots) != 4 {
		t.Fatalf("slots=%+v ok=%v", slots, ok)
	}
	want := []UpgradeSlotAddress{{3, 14}, {0, 68}, {0, 69}, {0, 0}}
	for i := range want {
		if slots[i] != want[i] {
			t.Fatalf("slot[%d]=%+v want %+v", i, slots[i], want[i])
		}
	}
	if _, ok := UpgradeTicketSlots(EncodeUpgradeTicketFailure(1)); ok {
		t.Fatal("4-byte failure returned slots")
	}
	destroyed, _ := EncodeUpgradeTicketSuccess(UpgradeTicketResultInput{Mode: 0, SourceSlot: 1, Remaining: 0, Method: 1, PreviousLevel: 12, Won: false, FailureResult: 3, NewLevel: 0, TargetSpace: 0, TargetSlot: 1})
	if _, ok := UpgradeTicketSlots(destroyed); ok {
		t.Fatal("destruction receipt returned slots")
	}
	state := make([]byte, 212)
	state[121], state[122] = 0xaa, 0xbb
	for i := 175; i < 185; i++ {
		state[i] = byte(i - 175 + 1)
	}
	ext, err := UpgradeTicketResultExtension(state)
	if err != nil {
		t.Fatal(err)
	}
	if ext[0] != 0xaa || ext[1] != 0xbb || ext[2] != 1 || ext[11] != 10 {
		t.Fatalf("extension = %x", ext)
	}
}

func TestEncodeEquipmentEditSlotVariants(t *testing.T) {
	state := make([]byte, 212)
	binary.LittleEndian.PutUint32(state[2:6], 100050240)
	binary.LittleEndian.PutUint16(state[0:2], 14)
	body, err := EncodeEquipmentEditSlot(3, 14, state)
	if err != nil || len(body) != 216 {
		t.Fatalf("slot len=%d err=%v", len(body), err)
	}
	if body[0] != 3 || binary.LittleEndian.Uint16(body[1:3]) != 1 || binary.LittleEndian.Uint16(body[3:5]) != 14 || binary.LittleEndian.Uint32(body[5:9]) != 100050240 {
		t.Fatalf("slot header = %x", body[:13])
	}
	if body[215] != 0 {
		t.Fatalf("trailing byte = %#x", body[215])
	}
	empty, err := EncodeEquipmentEditSlot(0, 65, nil)
	if err != nil || len(empty) != 216 || binary.LittleEndian.Uint32(empty[5:9]) != 0xffffffff {
		t.Fatalf("empty slot = %x err=%v", empty[:12], err)
	}
	gold, err := EncodeEquipmentEditGold(3446)
	if err != nil || binary.LittleEndian.Uint32(gold[9:13]) != 3446 {
		t.Fatalf("gold slot = %x err=%v", gold[:13], err)
	}
	shared, err := EncodeEquipmentEditSharedMaterial(363, 3037, 50)
	if err != nil || binary.LittleEndian.Uint32(shared[5:9]) != 3037 || binary.LittleEndian.Uint32(shared[9:13]) != 50 {
		t.Fatalf("shared slot = %x err=%v", shared[:13], err)
	}
}

func TestEncodeDestructionNotice33Bytes(t *testing.T) {
	got := EncodeDestructionNotice()
	const wantHex = "001c000000d7b0b1b8d2f2c7bfbbafbbf2d4f6b7f9caa7b0dcb6f8c6c6cbe9a1a3"
	if len(got) != 33 || hex.EncodeToString(got) != wantHex {
		t.Fatalf("destruction notice len=%d hex=%s want=%s", len(got), hex.EncodeToString(got), wantHex)
	}
	if got[0] != 0 || binary.LittleEndian.Uint32(got[1:5]) != 28 {
		t.Fatalf("destruction notice header = %x", got[:5])
	}
}
