package gamewire

import (
	"encoding/binary"
	"testing"

	"dnflocal/internal/characters"
)

func TestGrowthStateApplyReadAndProjection(t *testing.T) {
	var rec ItemRecord
	rec[10] = 0xa0 // preserve high 3 bits
	rec[56] = 0x12 // unrelated offset must survive
	rec[148] = 0x44
	state := GrowthState{Reinforcement: 3, Card: 0x11223344, CardLevel: 7, AmplifyType: 3, AmplifyValue: 5}
	if err := rec.ApplyGrowth(state); err != nil {
		t.Fatalf("ApplyGrowth: %v", err)
	}
	if rec[10] != 0xa3 {
		t.Fatalf("byte 10 = %#x, want 0xa3", rec[10])
	}
	if rec[56] != 0x12 || rec[148] != 0x44 {
		t.Fatalf("unrelated state bytes changed: [56]=%#x [148]=%#x", rec[56], rec[148])
	}
	if got := binary.LittleEndian.Uint32(rec[14:18]); got != state.Card {
		t.Fatalf("card = %#x, want %#x", got, state.Card)
	}
	read, err := rec.Growth()
	if err != nil || read != state {
		t.Fatalf("Growth() = %+v, err=%v; want %+v", read, err, state)
	}
	meta, err := ReadItemStateMetadata(rec[:])
	if err != nil {
		t.Fatalf("ReadItemStateMetadata: %v", err)
	}
	if meta.Reinforcement != 3 || meta.Card != state.Card || meta.CardLevel != 7 || meta.AmplifyType != 3 || meta.AmplifyValue != 5 ||
		meta.Expiration != 0x12 || meta.Forge != 0 || meta.TrainingGroup != 0x44 {
		t.Fatalf("metadata = %+v", meta)
	}

	prefix := make([]byte, 40)
	if err := ProjectWornPrefix(rec, prefix); err != nil {
		t.Fatalf("ProjectWornPrefix: %v", err)
	}
	if binary.LittleEndian.Uint32(prefix[32:36]) != state.Card || prefix[36] != 7 || prefix[37] != 3 ||
		binary.LittleEndian.Uint16(prefix[38:40]) != 5 {
		t.Fatalf("worn prefix = %x", prefix)
	}
}

func TestGrowthStateRejectsInvalidValues(t *testing.T) {
	var rec ItemRecord
	if err := rec.ApplyGrowth(GrowthState{Reinforcement: 32}); err == nil {
		t.Fatal("reinforcement 32 accepted")
	}
	if err := rec.ApplyGrowth(GrowthState{Card: 0xffffffff}); err == nil {
		t.Fatal("card 0xffffffff accepted")
	}
	binary.LittleEndian.PutUint32(rec[14:18], 0xffffffff)
	if _, err := rec.Growth(); err == nil {
		t.Fatal("Growth accepted card 0xffffffff")
	}
	if err := ProjectWornPrefix(rec, make([]byte, 39)); err == nil {
		t.Fatal("short worn prefix accepted")
	}
}

func TestStoredItemRecordWithGrowthOverlaysLiveIdentityAndRandomOptions(t *testing.T) {
	var state ItemRecord
	state[0] = 99 // stale slot in stored blob
	binary.LittleEndian.PutUint32(state[2:6], 100050240)
	binary.LittleEndian.PutUint16(state[11:13], 60)
	state[19] = 3
	binary.LittleEndian.PutUint16(state[20:22], 5)
	item := characters.Item{
		Slot: 12, Template: 100050240, Durability: 55,
		RandomOptionCount:  1,
		RandomOptionTypes:  [3]byte{1, 0, 0},
		RandomOptionValue1: [3]byte{2, 0, 0},
		RandomOptionValue2: [3]byte{3, 0, 0},
	}
	rec, err := StoredItemRecordWithGrowth(item, state[:])
	if err != nil {
		t.Fatalf("StoredItemRecordWithGrowth: %v", err)
	}
	if binary.LittleEndian.Uint16(rec[0:2]) != 12 || binary.LittleEndian.Uint16(rec[11:13]) != 55 {
		t.Fatalf("live identity not overlaid: slot=%d dur=%d", binary.LittleEndian.Uint16(rec[0:2]), binary.LittleEndian.Uint16(rec[11:13]))
	}
	if rec[19] != 3 || binary.LittleEndian.Uint16(rec[20:22]) != 5 {
		t.Fatalf("growth state lost: %x", rec[10:22])
	}
	if rec[0x47] != 1 || rec[0x48] != 1 || rec[0x4b] != 2 || rec[0x4e] != 3 || rec[0x52] != 0xff {
		t.Fatalf("random options not overlaid: %x", rec[0x47:0x53])
	}
	// StoredItemRecord with State set must agree with StoredItemRecordWithGrowth.
	item.State = append([]byte(nil), state[:]...)
	if direct := StoredItemRecord(item); direct != rec {
		t.Fatalf("StoredItemRecord diverged from WithGrowth")
	}
	bad := append([]byte(nil), state[:]...)
	binary.LittleEndian.PutUint32(bad[2:6], 1234)
	if _, err := StoredItemRecordWithGrowth(item, bad); err == nil {
		t.Fatal("template mismatch accepted")
	}
}
