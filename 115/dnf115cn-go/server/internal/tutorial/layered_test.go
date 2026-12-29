package tutorial

import (
	"dnflocal/internal/catalog"
	"encoding/binary"
	"os"
	"testing"
)

func TestBakalRelicCinematicDummyCannotClearBeforeLayer(t *testing.T) {
	d, e := catalog.LoadDungeons("../../../data/catalog/quest-dungeons-v113.json", "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07")
	if e != nil {
		t.Fatal(e)
	}
	var maze catalog.Dungeon
	for _, one := range d.Dungeons {
		if one.QuestID == 3185 {
			maze = one
		}
	}
	if maze.ClearMap != 57962 {
		t.Fatal("source objective lost")
	}
	room := maze.Rooms[len(maze.Rooms)-1]
	s := Session{Dungeon: maze, Room: room, Active: true, Loaded: true, Normal: true, Dead: map[uint16]bool{}, RoomDead: map[uint32]map[uint16]bool{}}
	for _, m := range room.Monsters {
		if m.Rank == 3 {
			s.BossTarget = uint16(4096 + m.Row)
			s.Dead[s.BossTarget] = true
		}
	}
	called := uint32(0)
	s.OnClear = func(id uint32) error { called = id; return nil }
	packets, e := s.completeBoss()
	if e != nil || s.Completed || called != 0 || len(packets) != 0 {
		t.Fatalf("dummy cleared %+v %v", packets, e)
	}
	req, e := os.ReadFile("../../../runtime/play-v85-20260918-081243/game-1789737267058911600-request-954-id-45.bin.decrypted")
	if e != nil {
		t.Fatal(e)
	}
	packets, e = s.Handle(45, req)
	if e != nil || s.Room.ID != 57962 || s.Loaded || s.Completed {
		t.Fatalf("layer enter %d %v", s.Room.ID, e)
	}
	if len(packets) != 2 || packets[1].ID != 29 || binary.LittleEndian.Uint32(packets[1].Body[32:]) != 57962 {
		t.Fatalf("bad layer packets %+v", packets)
	}
	if _, e = s.Handle(45, req); e == nil {
		t.Fatal("replay before load accepted")
	}
	s.Loaded = true
	s.Dead = map[uint16]bool{}
	for _, m := range s.Room.Monsters {
		s.Dead[uint16(4096+m.Row)] = true
		if m.Rank == 3 {
			s.BossTarget = uint16(4096 + m.Row)
		}
	}
	packets, e = s.completeBoss()
	if e != nil || !s.Completed || called != 57962 {
		t.Fatalf("real boss did not clear target %v %v %d", e, s.Completed, called)
	}
}
