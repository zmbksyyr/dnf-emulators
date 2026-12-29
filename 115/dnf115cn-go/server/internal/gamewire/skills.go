package gamewire

import (
	"encoding/binary"
	"fmt"
)

type Skill struct {
	ID    uint16 `json:"id"`
	Level byte   `json:"level"`
	Slot  uint16 `json:"slot"`
}

// Current CN NOTI19 -> 14573ce80 consumes length-prefixed protobuf.
// Generated serializers: 1401fdde0 (level/trees), 1401fe150 (SP,TP,
// skills and optional advanced records), 1401fdf00 (slot,ID,rank).
// No advanced-skill records are supplied for an unadvanced level-one role.
func SkillInfo(level byte, trees [2][]Skill, pointsets ...[2]uint16) ([]byte, error) {
	if level == 0 {
		return nil, fmt.Errorf("zero character level")
	}
	field := func(p []byte, tag byte, v uint64) []byte { return binary.AppendUvarint(append(p, tag), v) }
	body := field(nil, 8, uint64(level))
	var points [2]uint16
	if len(pointsets) > 0 {
		points = pointsets[0]
	}
	for index, skills := range trees {
		if len(skills) > 255 {
			return nil, fmt.Errorf("too many skills")
		}
		tree := field(nil, 8, uint64(points[index]))
		tree = field(tree, 16, 0)
		tree = field(tree, 32, 0)
		ids := map[uint16]bool{}
		slots := map[uint16]bool{}
		for _, s := range skills {
			if s.ID == 0 || s.Level == 0 || s.Slot > 254 || ids[s.ID] || slots[s.Slot] {
				return nil, fmt.Errorf("invalid/duplicate learned skill")
			}
			ids[s.ID] = true
			slots[s.Slot] = true
			row := SkillRow(s)
			tree = field(tree, 26, uint64(len(row)))
			tree = append(tree, row...)
		}
		body = field(body, 18, uint64(len(tree)))
		body = append(body, tree...)
	}
	return append(binary.LittleEndian.AppendUint32(nil, uint32(len(body))), body...), nil
}
func SkillRow(s Skill) []byte {
	b := binary.AppendUvarint([]byte{8}, uint64(s.Slot))
	b = binary.AppendUvarint(append(b, 16), uint64(s.ID))
	return binary.AppendUvarint(append(b, 24), uint64(s.Level))
}
