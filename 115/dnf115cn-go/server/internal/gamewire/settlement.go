package gamewire

import "encoding/binary"

// TutorialClearReward follows current NOTI35 (1456f9c60). This client build's
// empty dynamic form is281 bytes. Card slot0 starts at139: u8 count followed
// by u32 key/u32 value/21-byte option rows. Key0 is currency.
func TutorialClearReward(experience, cardGold, cardTemplate uint32) []byte {
	return ClearRewardWithMonsterExperience(experience, cardGold, cardTemplate, 0)
}

// 55 NOTI35 at1456fab81 reads monster XP (empty form+177), then
// 146e43bb0 stores result+81c;146e4512f adds it into the displayed total.
func ClearRewardWithMonsterExperience(experience, cardGold, cardTemplate, monsterXP uint32) []byte {
	return ClearRewardWithQuestExperience(experience, cardGold, cardTemplate, monsterXP, 0)
}

// Exact55 1456fab95/9e reads base/total quest XP at empty-form181/185.
// 146e43ca0 ->140dba200 writes UI/Result quest exp and bonusExp labels.
// This is a preview, not an extra grant: CMD34 remains the sole quest award.
func ClearRewardWithQuestExperience(experience, cardGold, cardTemplate, monsterXP, questXP uint32) []byte {
	base := make([]byte, 281)
	binary.LittleEndian.PutUint32(base, experience)
	binary.LittleEndian.PutUint32(base[177:], monsterXP)
	binary.LittleEndian.PutUint32(base[181:], questXP)
	binary.LittleEndian.PutUint32(base[185:], questXP)
	base[175] = 1
	count := byte(0)
	if cardGold != 0 {
		count++
	}
	if cardTemplate != 0 {
		count++
	}
	if count == 0 {
		return base
	}
	b := append([]byte(nil), base[:139]...)
	b = append(b, count)
	if cardGold != 0 {
		b = binary.LittleEndian.AppendUint32(b, 0)
		b = binary.LittleEndian.AppendUint32(b, cardGold)
		b = append(b, make([]byte, 21)...)
	}
	if cardTemplate != 0 {
		b = binary.LittleEndian.AppendUint32(b, cardTemplate)
		b = binary.LittleEndian.AppendUint32(b, 1)
		b = append(b, make([]byte, 21)...)
	}
	return append(b, base[140:]...)
}

// Exact CN NOTI34 145705230: 9-byte header and 22-byte participant rows.
func TutorialPlayResult(actor uint16, milliseconds uint32) []byte {
	b := make([]byte, 31)
	binary.LittleEndian.PutUint32(b[1:], milliseconds)
	b[8] = 1
	binary.LittleEndian.PutUint16(b[9:], actor)
	binary.LittleEndian.PutUint32(b[11:], milliseconds)
	// The participant row contains separate character and account record pairs.
	// 145705230 uses fieldA for the character record and fieldC for the account
	// record/chat fastest-time update. Leaving fieldC zero produced a correct
	// result panel beside a false account record of 00秒00.
	binary.LittleEndian.PutUint32(b[19:], milliseconds)
	return b
}

func TutorialZeroClearReward() []byte {
	b := make([]byte, 281)
	b[175] = 1
	return b
}

func TutorialCardLayout(fatigue uint16) []byte {
	b := []byte{1}
	for i := 0; i < 8; i++ {
		v := uint16(65535)
		if i == 0 {
			v = fatigue
		}
		b = binary.LittleEndian.AppendUint16(b, v)
	}
	return b
}

func TutorialEmptyCards() []byte {
	b := []byte{1}
	for i := 0; i < 8; i++ {
		a := byte(255)
		if i == 0 {
			a = 0
		}
		b = append(b, a, 255, 0, 0)
	}
	return b
}

// TutorialSelectedCard follows the current CMD71 success reader1456907f0.
// Each of eight player rows is: player state, selected card, pair count,
// repeated u32 key/u32 value, and a final flag. Currency uses key zero in the
// same current-client card tuple consumed by NOTI35.
func TutorialSelectedCard(card byte, gold, template uint32) []byte {
	b := []byte{1}
	for player := 0; player < 8; player++ {
		if player != 0 {
			b = append(b, 255, 255, 0, 0)
			continue
		}
		count := byte(0)
		if gold != 0 {
			count++
		}
		if template != 0 {
			count++
		}
		b = append(b, 0, card, count)
		if gold != 0 {
			b = binary.LittleEndian.AppendUint32(b, 0)
			b = binary.LittleEndian.AppendUint32(b, gold)
		}
		if template != 0 {
			b = binary.LittleEndian.AppendUint32(b, template)
			b = binary.LittleEndian.AppendUint32(b, 1)
		}
		b = append(b, 0)
	}
	return b
}
