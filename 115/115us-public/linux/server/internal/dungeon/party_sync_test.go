package dungeon

import (
	"dfolan/internal/catalog"
	"dfolan/internal/catalog/pvf"
	"dfolan/internal/game/protocol"
	"sync"
	"sync/atomic"
	"testing"
)

func partyTestSession() *Session {
	return &Session{Loaded: true, Room: catalog.DungeonRoom{Map: 100},
		Monsters: []protocol.DungeonMonster{{Entity: 4096, Template: 109013403, Team: 100}},
		Dead:     map[uint16]bool{}, Visited: map[uint32][]protocol.DungeonMonster{}, NextEntity: 4104}
}

func TestPartySyncInitialRoomAndLeaderDeath(t *testing.T) {
	ps := NewPartySync()
	leader, member := partyTestSession(), partyTestSession()
	leader.BindPartySync(ps)
	member.Monsters[0].Entity = 5000
	member.BindPartySync(ps)
	if member.Monsters[0].Entity != 4096 || ps.NextEntity() != 4104 {
		t.Fatal("entry did not reuse leader room and allocator")
	}
	ps.SetActorRoom(10, [2]byte{}, 100)
	ps.SetActorRoom(11, [2]byte{}, 100)
	fresh, err := leader.ConfirmDeath(4096, 10, 10)
	if err != nil || !fresh {
		t.Fatalf("leader death: %v %v", fresh, err)
	}
	fresh, err = member.ConfirmDeath(4096, 10, 11)
	if err != nil || fresh || !member.RoomCleared() {
		t.Fatalf("teammate death not shared/deduplicated: %v %v", fresh, err)
	}
	if _, err = member.ConfirmDeath(4096, 99, 11); err == nil {
		t.Fatal("unrelated killer accepted")
	}
}

func TestPartySyncConcurrentDeathHasOneClaim(t *testing.T) {
	ps := NewPartySync()
	var sessions []*Session
	for i := 0; i < 4; i++ {
		s := partyTestSession()
		s.BindPartySync(ps)
		sessions = append(sessions, s)
		ps.SetActorRoom(uint16(i+1), [2]byte{}, 100)
	}
	var wg sync.WaitGroup
	var claims atomic.Int32
	for i, s := range sessions {
		wg.Add(1)
		go func(actor uint16, s *Session) {
			defer wg.Done()
			fresh, err := s.ConfirmDeath(4096, actor, actor)
			if err != nil {
				t.Error(err)
			}
			if fresh {
				claims.Add(1)
			}
		}(uint16(i+1), s)
	}
	wg.Wait()
	if claims.Load() != 1 {
		t.Fatalf("death claims=%d", claims.Load())
	}
}

func TestPartySyncDeathDeliveryAndRoomAuthority(t *testing.T) {
	ps := NewPartySync()
	a, b := partyTestSession(), partyTestSession()
	a.BindPartySync(ps)
	b.BindPartySync(ps)
	ps.SetActorRoom(10, [2]byte{}, 100)
	ps.SetActorRoom(11, [2]byte{1, 0}, 101)
	if _, err := a.ConfirmDeath(4096, 11, 10); err == nil {
		t.Fatal("killer in another room accepted")
	}
	ps.SetActorRoom(11, [2]byte{}, 100)
	if _, err := a.ConfirmDeath(4096, 11, 10); err != nil {
		t.Fatal(err)
	}
	if changed := b.SyncPartyDeaths(); len(changed) != 1 || changed[0] != 4096 || !b.RoomCleared() {
		t.Fatalf("shared delivery=%v", changed)
	}
	if changed := b.SyncPartyDeaths(); len(changed) != 0 {
		t.Fatal("death delivered twice")
	}
	ps.RemoveActor(11)
	if a.partyKillerAllowed(11, 10) {
		t.Fatal("departed killer remained authorized")
	}
}

func TestPartySyncConcurrentRoomsAndLayerMapIdentity(t *testing.T) {
	num := func(n int32) pvf.Token { return pvf.Token{Type: 0, Value: n} }
	rows := []pvf.Token{{Type: 3, Text: "[monster]"}, num(109013403), num(1), num(0), num(982), num(287), num(0), num(1), num(1), {Type: 6, Text: "[fixed]"}}
	c := catalog.DungeonCatalog{Maps: map[uint32]catalog.ScriptRecord{101: {Cells: rows}, 102: {Cells: rows}}}
	ps := NewPartySync()
	sessions := []*Session{partyTestSession(), partyTestSession(), partyTestSession()}
	for _, s := range sessions {
		s.BindPartySync(ps)
	}
	rooms := []catalog.DungeonRoom{{X: 1, Map: 101}, {X: 1, Map: 101}, {X: 1, Map: 102}}
	results := make([]*Session, len(sessions))
	var wg sync.WaitGroup
	for i, s := range sessions {
		wg.Add(1)
		go func(i int, s *Session) {
			defer wg.Done()
			next, err := s.enterRoom(c, rooms[i])
			if err != nil {
				t.Error(err)
				return
			}
			results[i] = next
		}(i, s)
	}
	wg.Wait()
	for _, s := range results {
		if s == nil || len(s.Monsters) != 1 {
			t.Fatal("room not generated")
		}
	}
	a, b, layer := results[0].Monsters[0].Entity, results[1].Monsters[0].Entity, results[2].Monsters[0].Entity
	if a != b || a == layer || a < 4104 || layer < 4104 {
		t.Fatalf("room identities %d %d %d", a, b, layer)
	}
	other, err := results[0].enterRoom(c, catalog.DungeonRoom{X: 2, Map: 101})
	if err != nil || len(other.Monsters) != 1 || other.Monsters[0].Entity == a {
		t.Fatalf("same-map rooms reused a local map-only cache: %v", err)
	}
}
