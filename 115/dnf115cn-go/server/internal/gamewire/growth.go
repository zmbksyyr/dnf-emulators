package gamewire

import (
	"encoding/binary"
	"fmt"

	"dnflocal/internal/characters"
)

// GrowthState is the five-field amplification view of the 212-byte equipment
// state core (EquipmentEnhancementCn115.cs / stage-1 spec 3.1).
type GrowthState struct {
	Reinforcement byte   `json:"reinforcement"`
	Card          uint32 `json:"card"`
	CardLevel     byte   `json:"card_level"`
	AmplifyType   byte   `json:"amplify_type"`
	AmplifyValue  uint16 `json:"amplify_value"`
}

// ItemStateMetadata is a read-only view of the other 212-byte state offsets
// that op205 must preserve and later growth operations will consume.
type ItemStateMetadata struct {
	Slot          uint16 `json:"slot"`
	Template      uint32 `json:"template"`
	Quantity      uint32 `json:"quantity"`
	Reinforcement byte   `json:"reinforcement"`
	Card          uint32 `json:"card"`
	CardLevel     byte   `json:"card_level"`
	AmplifyType   byte   `json:"amplify_type"`
	AmplifyValue  uint16 `json:"amplify_value"`
	Expiration    uint32 `json:"expiration"`
	Forge         byte   `json:"forge"`
	StateExt      uint16 `json:"state_ext"`
	TrainingGroup byte   `json:"training_group"`
}

// Growth reads the amplification fields. Card 0xFFFFFFFF is reserved by the
// blueprint as an invalid marker and is rejected.
func (r ItemRecord) Growth() (GrowthState, error) {
	card := binary.LittleEndian.Uint32(r[14:18])
	if card == 0xffffffff {
		return GrowthState{}, fmt.Errorf("invalid equipment state card 0xffffffff at +14")
	}
	return GrowthState{
		Reinforcement: r[10] & 0x1f,
		Card:          card,
		CardLevel:     r[18],
		AmplifyType:   r[19],
		AmplifyValue:  binary.LittleEndian.Uint16(r[20:22]),
	}, nil
}

// ApplyGrowth writes the amplification fields while preserving the high three
// bits of byte 10 (0xE0) as required by the C# wire layout.
func (r *ItemRecord) ApplyGrowth(s GrowthState) error {
	if s.Reinforcement > 31 {
		return fmt.Errorf("reinforcement %d exceeds 0..31", s.Reinforcement)
	}
	if s.Card == 0xffffffff {
		return fmt.Errorf("invalid equipment state card 0xffffffff")
	}
	r[10] = (r[10] & 0xe0) | (s.Reinforcement & 0x1f)
	binary.LittleEndian.PutUint32(r[14:18], s.Card)
	r[18] = s.CardLevel
	r[19] = s.AmplifyType
	binary.LittleEndian.PutUint16(r[20:22], s.AmplifyValue)
	return nil
}

// ReadItemStateMetadata decodes the full read-side view used to verify that
// fields outside op205's write set (expiration, forge, stateExt, training
// group) survive an amplification write untouched.
func ReadItemStateMetadata(state []byte) (ItemStateMetadata, error) {
	if len(state) != 212 {
		return ItemStateMetadata{}, fmt.Errorf("item state length %d (want 212)", len(state))
	}
	var rec ItemRecord
	copy(rec[:], state)
	growth, err := rec.Growth()
	if err != nil {
		return ItemStateMetadata{}, err
	}
	return ItemStateMetadata{
		Slot:          binary.LittleEndian.Uint16(state[0:2]),
		Template:      binary.LittleEndian.Uint32(state[2:6]),
		Quantity:      binary.LittleEndian.Uint32(state[6:10]),
		Reinforcement: growth.Reinforcement,
		Card:          growth.Card,
		CardLevel:     growth.CardLevel,
		AmplifyType:   growth.AmplifyType,
		AmplifyValue:  growth.AmplifyValue,
		Expiration:    binary.LittleEndian.Uint32(state[56:60]),
		Forge:         state[87],
		StateExt:      binary.LittleEndian.Uint16(state[121:123]),
		TrainingGroup: state[148],
	}, nil
}

// StoredItemRecordWithGrowth builds the 212-byte record from a live item and
// an explicit growth state, checking that the state's template matches.
func StoredItemRecordWithGrowth(i characters.Item, state []byte) (ItemRecord, error) {
	if len(state) != 212 {
		return ItemRecord{}, fmt.Errorf("growth state length %d (want 212)", len(state))
	}
	if got := binary.LittleEndian.Uint32(state[2:6]); got != i.Template {
		return ItemRecord{}, fmt.Errorf("growth state template %d does not match item template %d", got, i.Template)
	}
	cp := i
	cp.State = state
	return StoredItemRecord(cp), nil
}

// ProjectWornPrefix writes the worn-equipment 40-byte prefix fields from the
// 212-byte state: card@32, card level@36, amplify type@37, value@38.
// Reinforcement is intentionally not projected by the blueprint.
func ProjectWornPrefix(r ItemRecord, prefix []byte) error {
	if len(prefix) != 40 {
		return fmt.Errorf("worn prefix length %d (want 40)", len(prefix))
	}
	growth, err := r.Growth()
	if err != nil {
		return err
	}
	binary.LittleEndian.PutUint32(prefix[32:36], growth.Card)
	prefix[36] = growth.CardLevel
	prefix[37] = growth.AmplifyType
	binary.LittleEndian.PutUint16(prefix[38:40], growth.AmplifyValue)
	return nil
}
