package gamewire

import (
	"encoding/binary"
	"fmt"
)

const UpgradeTicketFailureCode uint16 = 1

// EncodeUpgradeTicketFailure is op80's 4-byte failure receipt:
// 00 <code u16 LE> 00.
func EncodeUpgradeTicketFailure(code uint16) []byte {
	return []byte{0, byte(code), byte(code >> 8), 0}
}

// destructionNoticeGBK is GBK("装备因强化或增幅失败而破碎。"), 28 bytes.
var destructionNoticeGBK = [...]byte{
	0xd7, 0xb0, 0xb1, 0xb8, 0xd2, 0xf2, 0xc7, 0xbf,
	0xbb, 0xaf, 0xbb, 0xf2, 0xd4, 0xf6, 0xb7, 0xf9,
	0xca, 0xa7, 0xb0, 0xdc, 0xb6, 0xf8, 0xc6, 0xc6,
	0xcb, 0xe9, 0xa1, 0xa3,
}

// EncodeDestructionNotice mirrors Cn110EquipmentWave2.DestructionNotice's
// plaintext body for command 488: [0]=0, [1:5]=LE32(28), [5:33]=GBK text.
func EncodeDestructionNotice() []byte {
	out := make([]byte, 5+len(destructionNoticeGBK))
	out[0] = 0
	binary.LittleEndian.PutUint32(out[1:5], uint32(len(destructionNoticeGBK)))
	copy(out[5:], destructionNoticeGBK[:])
	return out
}

type UpgradeTicketReward struct {
	Slot  int16
	Item  uint32
	Count uint32
}

type UpgradeTicketResultInput struct {
	Mode                   byte
	SourceSlot             int16
	Remaining              uint32
	ConsumedProtectionSlot int16 // -1 when none consumed
	Method                 byte  // 1 fixed, 0 portable/paid
	PreviousLevel          byte
	Won                    bool
	FailureResult          byte // must be 1..3 even when Won=true; output[12]=0 if Won
	NewLevel               byte
	TargetSpace            byte
	TargetSlot             int16
	Gold                   uint32
	StateExtension         [12]byte
	Trailer                [5]byte
	Rewards                []UpgradeTicketReward // only written when !Won && FailureResult==3
}

// EncodeUpgradeTicketSuccess builds UpgradeTicketCn115.Success's receipt.
func EncodeUpgradeTicketSuccess(in UpgradeTicketResultInput) ([]byte, error) {
	if in.FailureResult < 1 || in.FailureResult > 3 {
		return nil, fmt.Errorf("upgrade ticket failure result %d out of range", in.FailureResult)
	}
	if in.SourceSlot < 0 || in.TargetSlot < 0 {
		return nil, fmt.Errorf("upgrade ticket negative slot")
	}
	if in.ConsumedProtectionSlot < -1 {
		return nil, fmt.Errorf("upgrade ticket invalid protection slot")
	}
	extra := 0
	destroyed := !in.Won && in.FailureResult == 3
	if destroyed {
		if len(in.Rewards) > 255 {
			return nil, fmt.Errorf("upgrade ticket rewards overflow")
		}
		extra = 1 + 10*len(in.Rewards)
	}
	total := align4(42 + extra)
	if total > 2596 {
		return nil, fmt.Errorf("upgrade ticket receipt too large: %d", total)
	}
	out := make([]byte, total)
	out[0] = 1
	out[1] = in.Mode
	binary.LittleEndian.PutUint16(out[2:4], uint16(in.SourceSlot))
	binary.LittleEndian.PutUint32(out[4:8], in.Remaining)
	binary.LittleEndian.PutUint16(out[8:10], uint16(in.ConsumedProtectionSlot))
	out[10] = in.Method
	out[11] = in.PreviousLevel
	if !in.Won {
		out[12] = in.FailureResult
	}
	out[13] = in.NewLevel
	out[14] = in.TargetSpace
	binary.LittleEndian.PutUint16(out[15:17], uint16(in.TargetSlot))
	binary.LittleEndian.PutUint16(out[17:19], 0xffff)
	num2 := 19
	if destroyed {
		out[19] = byte(len(in.Rewards))
		p := 20
		for _, r := range in.Rewards {
			if r.Slot < 0 || r.Item == 0 || r.Count == 0 {
				return nil, fmt.Errorf("invalid upgrade ticket reward")
			}
			binary.LittleEndian.PutUint16(out[p:p+2], uint16(r.Slot))
			binary.LittleEndian.PutUint32(out[p+2:p+6], r.Item)
			binary.LittleEndian.PutUint32(out[p+6:p+10], r.Count)
			p += 10
		}
		num2 = 19 + extra
	}
	tailA := int16(0)
	if in.Method == 0 {
		tailA = -1
	}
	binary.LittleEndian.PutUint16(out[num2:num2+2], uint16(tailA))
	if in.Method != 0 {
		binary.LittleEndian.PutUint32(out[num2+2:num2+6], in.Gold)
	}
	copy(out[num2+6:num2+18], in.StateExtension[:])
	copy(out[num2+18:num2+23], in.Trailer[:])
	return out, nil
}

func align4(n int) int { return (n + 3) &^ 3 }

type UpgradeSlotAddress struct {
	Space byte  `json:"space"`
	Slot  int16 `json:"slot"`
}

// UpgradeTicketSlots mirrors Cn110EquipmentEditWire.UpgradeSlots(receipt):
// a >=44-byte receipt with marker 1 and non-destruction failureResult returns
// target, material, optional protection, then gold (space0 slot0).
func UpgradeTicketSlots(receipt []byte) ([]UpgradeSlotAddress, bool) {
	if len(receipt) < 44 || receipt[0] != 1 || receipt[12] == 3 {
		return nil, false
	}
	target := UpgradeSlotAddress{Space: receipt[14], Slot: int16(binary.LittleEndian.Uint16(receipt[15:17]))}
	material := UpgradeSlotAddress{Space: 0, Slot: int16(binary.LittleEndian.Uint16(receipt[2:4]))}
	protection := int16(binary.LittleEndian.Uint16(receipt[8:10]))
	out := []UpgradeSlotAddress{target, material}
	if protection >= 0 {
		out = append(out, UpgradeSlotAddress{Space: 0, Slot: protection})
	}
	out = append(out, UpgradeSlotAddress{Space: 0, Slot: 0})
	return out, true
}

// UpgradeTicketResultExtension returns target.state[121:123] + [175:185].
func UpgradeTicketResultExtension(state212 []byte) ([12]byte, error) {
	var out [12]byte
	if len(state212) != 212 {
		return out, fmt.Errorf("equipment state must be 212 bytes, got %d", len(state212))
	}
	copy(out[0:2], state212[121:123])
	copy(out[2:12], state212[175:185])
	return out, nil
}

// EncodeEquipmentEditSlot mirrors Cn110EquipmentEditWire.Slot: a 216-byte
// op14 body (space, count=1, 212-byte record, trailing zero byte). Slot is
// overlaid at [3:5]; when state is nil the template placeholder is 0xffffffff.
func EncodeEquipmentEditSlot(space byte, slot int16, state212 []byte) ([]byte, error) {
	if slot < 0 {
		return nil, fmt.Errorf("negative equipment edit slot")
	}
	if state212 != nil && len(state212) != 212 {
		return nil, fmt.Errorf("equipment edit state must be 212 bytes or nil, got %d", len(state212))
	}
	if space != 0 && space != 3 && space != 7 {
		return nil, fmt.Errorf("unsupported equipment edit space %d", space)
	}
	body := make([]byte, 216)
	body[0] = space
	binary.LittleEndian.PutUint16(body[1:3], 1)
	if state212 == nil {
		binary.LittleEndian.PutUint16(body[3:5], uint16(slot))
		binary.LittleEndian.PutUint32(body[5:9], 0xffffffff)
		return body, nil
	}
	copy(body[3:215], state212)
	binary.LittleEndian.PutUint16(body[3:5], uint16(slot))
	return body, nil
}

// EncodeEquipmentEditGold builds the special (space0, slot0) gold row.
func EncodeEquipmentEditGold(amount uint32) ([]byte, error) {
	state := make([]byte, 212)
	binary.LittleEndian.PutUint32(state[6:10], amount)
	return EncodeEquipmentEditSlot(0, 0, state)
}

// EncodeEquipmentEditSharedMaterial builds a slot363+i shared-material row.
func EncodeEquipmentEditSharedMaterial(slot int16, template, balance uint32) ([]byte, error) {
	state := make([]byte, 212)
	binary.LittleEndian.PutUint32(state[2:6], template)
	binary.LittleEndian.PutUint32(state[6:10], balance)
	return EncodeEquipmentEditSlot(0, slot, state)
}
