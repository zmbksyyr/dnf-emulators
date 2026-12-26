package gamewire

import (
	"encoding/binary"
	"testing"
)

func TestQuestResultPreviewDoesNotChangeOtherRewards(t *testing.T) {
	for _, card := range []uint32{0, 47} {
		old := ClearRewardWithMonsterExperience(14608, card, 0, 21390)
		b := ClearRewardWithQuestExperience(14608, card, 0, 21390, 155600)
		off := 181
		if card != 0 {
			off += 29
		}
		if binary.LittleEndian.Uint32(b[off:]) != 155600 || binary.LittleEndian.Uint32(b[off+4:]) != 155600 {
			t.Fatal("quest preview missing")
		}
		for i := range b {
			if (i < off || i >= off+8) && b[i] != old[i] {
				t.Fatal("changed existing reward")
			}
		}
	}
}

func TestMonsterExperienceMovesWithCardRows(t *testing.T) {
	for _, gold := range []uint32{0, 47} {
		b := ClearRewardWithMonsterExperience(500, gold, 0, 1234)
		offset := 177
		if gold != 0 {
			offset += 29
		}
		if binary.LittleEndian.Uint32(b[offset:]) != 1234 || binary.LittleEndian.Uint32(b) != 500 {
			t.Fatal("XP field misaligned")
		}
	}
}

func TestCurrentClearRewardDynamicGoldCardShape(t *testing.T) {
	zero := TutorialZeroClearReward()
	if len(zero) != 281 || zero[175] != 1 {
		t.Fatalf("empty clear reward len=%d show=%d", len(zero), zero[175])
	}
	b := TutorialClearReward(129, 47, 0)
	if len(b) != 310 || binary.LittleEndian.Uint32(b) != 129 || b[139] != 1 || binary.LittleEndian.Uint32(b[140:]) != 0 || binary.LittleEndian.Uint32(b[144:]) != 47 || b[204] != 1 {
		t.Fatalf("gold card clear reward len=%d body=%x", len(b), b)
	}
}

func TestCurrentSelectedCardCarriesFrozenGoldTuple(t *testing.T) {
	b := TutorialSelectedCard(0, 66, 0)
	if len(b) != 41 || b[0] != 1 || b[1] != 0 || b[2] != 0 || b[3] != 1 || binary.LittleEndian.Uint32(b[4:]) != 0 || binary.LittleEndian.Uint32(b[8:]) != 66 || b[12] != 0 {
		t.Fatalf("selected gold card=%x", b)
	}
	for offset := 13; offset < len(b); offset += 4 {
		if b[offset] != 255 || b[offset+1] != 255 || b[offset+2] != 0 || b[offset+3] != 0 {
			t.Fatalf("unexpected absent player row at %d: %x", offset, b[offset:offset+4])
		}
	}
}

func TestPlayResultCarriesCharacterAndAccountRecordTime(t *testing.T) {
	b := TutorialPlayResult(9, 114054)
	if len(b) != 31 || binary.LittleEndian.Uint32(b[1:]) != 114054 || binary.LittleEndian.Uint32(b[11:]) != 114054 || binary.LittleEndian.Uint32(b[19:]) != 114054 {
		t.Fatalf("play result time fields=%x", b)
	}
}

func TestCardLayoutCarriesActualRemainingFatigue(t *testing.T) {
	b := TutorialCardLayout(149)
	if len(b) != 17 || binary.LittleEndian.Uint16(b[1:3]) != 149 {
		t.Fatalf("card layout=%x", b)
	}
	for off := 3; off < len(b); off += 2 {
		if binary.LittleEndian.Uint16(b[off:]) != 0xffff {
			t.Fatalf("absent party fatigue at %d: %x", off, b)
		}
	}
}
