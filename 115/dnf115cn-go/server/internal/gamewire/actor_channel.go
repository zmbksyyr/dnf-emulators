package gamewire

import (
	"encoding/binary"
	"fmt"
)

// WithActorChannel stamps the NOTI2 actor namespace, not item data. Native
// 145a8b93c/94d (basic), 145a8bebc/becd (detail), 145a8bad1/bae2
// (roster) read server8 then channel8. 145a93599/a1 compares these against
// Bootstrap fields8/7 before using the local actor registry. Leaving0/0
// with bootstrap1/10 creates a remote actor, then NOTI124 dereferences a
// null own actor at145759fdb (captured v119 crash).
// All current basic/detail messages contain exactly one actor. Refuse unknown
// shapes so future multi-actor support cannot silently stamp only the first.
func WithActorChannel(body []byte, serverID, channelID uint32) ([]byte, error) {
	if len(body) < 3 || serverID > 255 || channelID > 255 {
		return nil, fmt.Errorf("invalid actor channel identity")
	}
	offset := 1
	switch body[0] {
	case 0, 1:
		if len(body) < 5 || binary.LittleEndian.Uint16(body[1:3]) != 1 {
			return nil, fmt.Errorf("unsupported actor namespace envelope")
		}
		offset = 3
	case 2:
		if len(body) < 25 {
			return nil, fmt.Errorf("short roster namespace envelope")
		}
	default:
		return nil, fmt.Errorf("unsupported userinfo mode %d", body[0])
	}
	out := append([]byte(nil), body...)
	out[offset], out[offset+1] = byte(serverID), byte(channelID)
	return out, nil
}

// IsEntry565ActorBasic recognizes the 56.5 mode0 body. The base builder is
// 885 bytes; a populated worn-equipment list grows it by one 35-byte row per
// worn item (see actor_basic565_equipment.go). The legacy 55.9 basic body grew
// with the encoded name (>=443 bytes), so it cannot collide.
func IsEntry565ActorBasic(body []byte) bool {
	return len(body) >= actorBasic565Len &&
		len(body) <= actorBasic565Len+actorBasic565MaxEquipmentRows*actorBasic565EquipmentRowSize &&
		body[0] == 0 && binary.LittleEndian.Uint16(body[1:3]) == 1
}

// IsEntry565ActorDetail recognizes the 56.5 mode1 envelope: mode=1, u16
// actorCount=1, serverID, channelID, then the nested actor stream. The base
// builder is 1029 bytes; a refresh inserts the variable-length worn section at
// wire offset 359, so valid bodies can grow by up to 50 worn rows. The combat
// length at wire offset 267 is 87 in this layout and 91 in the legacy 55.9
// builder, which keeps the two structural detectors disjoint.
func IsEntry565ActorDetail(body []byte) bool {
	if len(body) < actorDetail565Len || len(body) > actorDetail565Len+actorDetail565MaxEquipmentRowCount*WornAvatarRowSize ||
		body[0] != 1 || binary.LittleEndian.Uint16(body[1:3]) != 1 {
		return false
	}
	if binary.LittleEndian.Uint32(body[actorDetail565CombatLengthOffset:]) != 87 {
		return false
	}
	actor := binary.LittleEndian.Uint16(body[257:259])
	return actor != 0 && actor != 65535 && body[ActorDetail565EquipmentOffset] <= actorDetail565MaxEquipmentRowCount
}

// IsEntry565ActorBody reports whether either 56.5 structural actor body is in
// hand. Used by channelprobe to keep legacy offset patchers away from them.
func IsEntry565ActorBody(body []byte) bool {
	return IsEntry565ActorBasic(body) || IsEntry565ActorDetail(body)
}

// WithActorChannel565 stamps the listener's server/channel namespace into the
// two 56.5 actor envelopes. It never mutates the caller's slice. The old
// WithActorChannel is intentionally left untouched for legacy tools and the
// mode2 roster frame.
func WithActorChannel565(body []byte, serverID, channelID uint32) ([]byte, error) {
	if serverID > 255 || channelID > 255 {
		return nil, fmt.Errorf("invalid actor channel identity")
	}
	var offset int
	switch {
	case IsEntry565ActorBasic(body):
		offset = 3
	case IsEntry565ActorDetail(body):
		offset = 3
	default:
		return nil, fmt.Errorf("unsupported actor565 namespace envelope")
	}
	out := append([]byte(nil), body...)
	out[offset], out[offset+1] = byte(serverID), byte(channelID)
	return out, nil
}
