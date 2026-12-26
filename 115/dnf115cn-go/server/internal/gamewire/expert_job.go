package gamewire

import (
	"dnflocal/internal/catalog"
	"encoding/binary"
	"fmt"
)

// Exact55 basic reader145a939ca/d4 stores expert type/XP at charinfo+58c/+590.
// Empty-equipment offsets249+nameLen /250+nameLen; appearance rows inserted
// earlier shift both equally, leaving a fixed193-byte suffix.
func WithExpertJob(body []byte, state catalog.ExpertInitial) ([]byte, error) {
	if IsEntry565ActorBasic(body) {
		return nil, fmt.Errorf("legacy 55.9 expert-job patcher refused 56.5 actor_basic")
	}
	if len(body) < 443 || body[0] != 0 || binary.LittleEndian.Uint16(body[1:3]) != 1 || state.Type > 4 {
		return nil, fmt.Errorf("invalid expert basic envelope")
	}
	out := append([]byte(nil), body...)
	at := len(out) - 193
	out[at] = state.Type
	binary.LittleEndian.PutUint32(out[at+1:], state.Experience)
	return out, nil
}

// Native NOTI20514575d080: giveups8, mode8, recipeCount8+recipe32*.
// Mode3 instead reads machineLevel32/endurance32; mode1 adds qualifications
// count8+bytes then machineLevel32/endurance32. Never borrow foreign lengths.
func ExpertJobInfo(state catalog.ExpertInitial) ([]byte, error) {
	if state.Type > 4 || len(state.Recipes) > 255 || len(state.Qualifications) > 255 {
		return nil, fmt.Errorf("invalid expert state")
	}
	b := []byte{0, state.Type}
	if state.Type == 0 {
		return b, nil
	}
	if state.Type == 3 {
		b = binary.LittleEndian.AppendUint32(b, state.Level)
		return binary.LittleEndian.AppendUint32(b, state.Endurance), nil
	}
	b = append(b, byte(len(state.Recipes)))
	for _, id := range state.Recipes {
		b = binary.LittleEndian.AppendUint32(b, id)
	}
	if state.Type == 1 {
		b = append(b, byte(len(state.Qualifications)))
		b = append(b, state.Qualifications...)
		b = binary.LittleEndian.AppendUint32(b, state.Level)
		b = binary.LittleEndian.AppendUint32(b, state.Endurance)
	}
	return b, nil
}

// CMD34 chain20:1456cb274 reads a flag;1456cb2e8 reads each of two
// skill-list counts followed by slot8/id16/level8. This branch returns before
// the ordinary inserted-item count (1456cb44a ->1456cbe6f).
func ExpertQuestFinished(q uint16, xp uint32, trees [2][]Skill) ([]byte, error) {
	b := QuestFinished(q, xp)[:9]
	b = append(b, 20, 0)
	for _, tree := range trees {
		if len(tree) > 255 {
			return nil, fmt.Errorf("expert skill list too large")
		}
		b = append(b, byte(len(tree)))
		for _, sk := range tree {
			if sk.Slot > 254 || sk.ID == 0 || sk.Level == 0 {
				return nil, fmt.Errorf("invalid expert skill row")
			}
			b = append(b, byte(sk.Slot))
			b = binary.LittleEndian.AppendUint16(b, sk.ID)
			b = append(b, sk.Level)
		}
	}
	return b, nil
}
