package gamewire

import (
	"dnflocal/internal/catalog"
	"encoding/binary"
	"fmt"
)

// Native CN 1456ff850: 41-byte base plus the current 8-byte room identity.
func DungeonInfo(d catalog.Dungeon, roomIdentity uint64) []byte {
	b := make([]byte, 49)
	binary.LittleEndian.PutUint32(b, d.ID)
	b[7] = d.MazeIndex
	b[8] = d.Boss[0]
	b[9] = d.Boss[1]
	b[10] = 255
	b[11] = 255
	binary.LittleEndian.PutUint32(b[19:], 0xffffffff)
	binary.LittleEndian.PutUint64(b[41:], roomIdentity)
	return b
}

// Native CN 14570a8a0. Monster source-row indices preserve map script links.
func StartMap(r catalog.Room, seed uint32) ([]byte, error) {
	return StartMapState(r, seed, 0, 1)
}

// StartMapState carries the current EXE's room-operation matrix. Ordinary
// rooms use operation=0/payload=1. A PVF layered stage uses operation=1; its
// first stage payload is 1 and later refreshed stages use 2. The old writer
// always emitted 0/1, so the client treated a same-cell cinematic layer as a
// fresh ordinary room and later crashed while constructing the scene.
func StartMapState(r catalog.Room, seed uint32, operation, payload byte) ([]byte, error) {
	if r.ID == 0 || len(r.Monsters)+len(r.AICharacters) > 255 {
		return nil, fmt.Errorf("invalid source room")
	}
	b := make([]byte, 37)
	b[0] = r.X
	b[1] = r.Y
	binary.LittleEndian.PutUint32(b[3:], seed)
	binary.LittleEndian.PutUint32(b[9:], 0xffffffff)
	for i := 17; i < 25; i++ {
		b[i] = 255
	}
	b[2] = operation
	b[31] = payload
	binary.LittleEndian.PutUint32(b[32:], r.ID)
	b[36] = byte(len(r.Monsters) + len(r.AICharacters))
	for _, m := range r.Monsters {
		if m.Template == 0 || m.Level == 0 || m.Rank > 3 {
			return nil, fmt.Errorf("invalid source monster")
		}
		b = binary.LittleEndian.AppendUint16(b, 0)
		b = binary.LittleEndian.AppendUint32(b, m.Row)
		b = binary.LittleEndian.AppendUint16(b, uint16(4096+m.Row))
		b = binary.LittleEndian.AppendUint32(b, m.Template)
		b = append(b, m.Level, m.Rank, 0, 0, 255)
		b = binary.LittleEndian.AppendUint32(b, m.Team)
		b = append(b, 0)
	}
	for _, a := range r.AICharacters {
		if a.Template == 0 || a.Level == 0 || a.Rank > 3 || a.Row >= 4096 {
			return nil, fmt.Errorf("invalid source AI character")
		}
		b = binary.LittleEndian.AppendUint16(b, 0)
		b = binary.LittleEndian.AppendUint32(b, a.Row)
		b = binary.LittleEndian.AppendUint16(b, uint16(12288+a.Row))
		b = binary.LittleEndian.AppendUint32(b, a.Template)
		b = append(b, a.Level, 5+a.Rank, 0, 0, 255)
		team := uint32(100)
		if a.Friendly {
			team = 0
		}
		b = binary.LittleEndian.AppendUint32(b, team)
		b = append(b, 0)
	}
	return append(b, 0, 0, 0, 255), nil
}
