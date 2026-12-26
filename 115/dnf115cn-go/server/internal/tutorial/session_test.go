package tutorial

import (
	"dnflocal/internal/catalog"
	"encoding/hex"
	"testing"
)

func TestObservedArcherRequestsAuthorizeOnlyItsSourceDungeon(t *testing.T) {
	s := &Session{Route: catalog.Tutorial{Dungeon: 100003327}, Dungeon: catalog.Dungeon{ID: 100003327, Boss: [2]byte{4, 0}}, Room: catalog.Room{ID: 100008879, Monsters: []catalog.Monster{{Template: 75099, Level: 1, Team: 100}}}, Actor: 1}
	gate, _ := hex.DecodeString("ffedf50500000000")
	selectBody, _ := hex.DecodeString("ffedf5050000000000ffff000000000000000000000000000000000000000000")
	if _, e := s.Handle(16, selectBody); e == nil {
		t.Fatal("ungated selection accepted")
	}
	if _, e := s.Handle(15, gate); e != nil {
		t.Fatal(e)
	}
	packets, e := s.Handle(16, selectBody)
	if e != nil {
		t.Fatal(e)
	}
	if len(packets) != 3 || packets[1].ID != 28 || len(packets[1].Body) != 49 || packets[2].ID != 29 || len(packets[2].Body) != 63 {
		t.Fatal("CN initial map plan mismatch")
	}
	if _, e = s.Handle(16, selectBody); e == nil {
		t.Fatal("duplicate dungeon creation accepted")
	}
	gate[0]++
	if _, e = s.Handle(15, gate); e == nil {
		t.Fatal("foreign dungeon accepted")
	}
}

func TestGraduatedSessionRefusesTutorialRestart(t *testing.T) {
	gate, _ := hex.DecodeString("ffedf50500000000")
	selectBody := make([]byte, 32)
	selectBody[0] = byte(catalog.Tutorial{Dungeon: 100003327}.Dungeon)
	s := &Session{Graduated: true}
	if _, err := s.Handle(15, gate); err == nil {
		t.Fatal("graduated role re-entered tutorial gate")
	}
	if _, err := s.Handle(16, selectBody); err == nil {
		t.Fatal("graduated role restarted tutorial dungeon")
	}
	if s.Active || s.Gate {
		t.Fatal("graduated session mutated into tutorial startup state")
	}
}

func TestObservedAirshipStoryAndSourceEntityRetirement(t *testing.T) {
	s := &Session{Actor: 1, Active: true, Loaded: true, Room: catalog.Room{ID: 100008879, Monsters: []catalog.Monster{{Template: 75099, Level: 1, Team: 100}}}}
	for _, v := range []byte{0, 1} {
		p := make([]byte, 16)
		p[0] = v
		p[1] = 3
		out, e := s.Handle(191, p)
		if e != nil {
			t.Fatal(e)
		}
		wantCount := 2
		if len(out) != wantCount || out[0].ID != 170 || hex.EncodeToString(out[0].Body) != []string{"01000003", "01000103"}[v] {
			t.Fatal("story pause owner/state layout")
		}
	}
	death := make([]byte, 88)
	death[1] = 16
	out, e := s.Handle(39, death)
	if e != nil {
		t.Fatal(e)
	}
	if len(out) != 2 || out[0].ID != 39 || out[1].ID != 38 || hex.EncodeToString(out[1].Body) != "001000000000ff0000" {
		t.Fatal("CN death notification tail")
	}
	death[0] = 1
	if _, e = s.Handle(39, death); e == nil {
		t.Fatal("unknown scene entity accepted")
	}
}

func TestLayeredStoryResumeTypeThreeSendsActorState(t *testing.T) {
	s := &Session{Actor: 10, Active: true, Loaded: true}
	b := make([]byte, 16)
	b[0], b[1] = 1, 3
	packets, err := s.Handle(191, b)
	if err != nil || len(packets) != 2 || packets[0].ID != 170 || packets[1].ID != 3 {
		t.Fatalf("resume packets=%+v err=%v", packets, err)
	}
	if got := hex.EncodeToString(packets[1].Body); got != "010a0001" {
		t.Fatalf("actor state=%s", got)
	}
}

func TestCNAirshipTransitionUsesCaptured128ByteEnvelope(t *testing.T) {
	b, e := hex.DecodeString("0100db030000860000000055bb0000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000009f0100000000000000000000000000000000000000000800c904000000000000f0040000000000000000000105ffffffffffff00000000000000ffedf5050000000000")
	if e != nil || len(b) != 128 {
		t.Fatal("invalid captured fixture")
	}
	s := &Session{Actor: 1, Active: true, Loaded: true, Room: catalog.Room{ID: 100008879}, Dungeon: catalog.Dungeon{Rooms: []catalog.Room{{ID: 100008879}, {ID: 100008880, X: 1}}}}
	packets, e := s.Handle(45, b)
	if e != nil {
		t.Fatal(e)
	}
	if s.Room.ID != 100008880 || s.Loaded || len(packets) != 2 || packets[0].ID != 45 || packets[1].ID != 29 {
		t.Fatal("transition did not use source next room")
	}
	s.Loaded = true
	b[0] = 4
	if _, e = s.Handle(45, b); e == nil {
		t.Fatal("nonadjacent room accepted")
	}
}
