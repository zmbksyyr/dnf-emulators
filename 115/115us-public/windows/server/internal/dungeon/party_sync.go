package dungeon

import (
	"dfolan/internal/game/protocol"
	"sync"
)

type partyRoomKey struct {
	position [2]byte
	mapID    uint32
}

// roomsMu serializes room construction, mu protects published state. Never
// acquire roomsMu while holding mu. Sessions remain owned by their connections.
type PartySync struct {
	roomsMu    sync.Mutex
	mu         sync.Mutex
	dead       map[uint16]bool
	entities   map[partyRoomKey][]protocol.DungeonMonster
	actors     map[uint16]partyRoomKey
	nextEntity uint16
}

func NewPartySync() *PartySync {
	return &PartySync{dead: map[uint16]bool{}, entities: map[partyRoomKey][]protocol.DungeonMonster{}, actors: map[uint16]partyRoomKey{}, nextEntity: 4096}
}

func (ps *PartySync) claimDeath(entity uint16) bool {
	ps.mu.Lock()
	defer ps.mu.Unlock()
	if ps.dead[entity] {
		return false
	}
	ps.dead[entity] = true
	return true
}

func (ps *PartySync) IsDead(entity uint16) bool {
	ps.mu.Lock()
	defer ps.mu.Unlock()
	return ps.dead[entity]
}

func (ps *PartySync) recordRoom(key partyRoomKey, monsters []protocol.DungeonMonster, next uint16) {
	ps.mu.Lock()
	defer ps.mu.Unlock()
	if _, exists := ps.entities[key]; !exists {
		ps.entities[key] = append([]protocol.DungeonMonster(nil), monsters...)
	}
	if next > ps.nextEntity {
		ps.nextEntity = next
	}
}

func (ps *PartySync) roomEntities(key partyRoomKey) ([]protocol.DungeonMonster, bool) {
	ps.mu.Lock()
	defer ps.mu.Unlock()
	rows, ok := ps.entities[key]
	return append([]protocol.DungeonMonster(nil), rows...), ok
}

func (ps *PartySync) NextEntity() uint16 {
	ps.mu.Lock()
	defer ps.mu.Unlock()
	return ps.nextEntity
}

func (ps *PartySync) SetActorRoom(actor uint16, position [2]byte, mapID uint32) {
	ps.mu.Lock()
	defer ps.mu.Unlock()
	ps.actors[actor] = partyRoomKey{position, mapID}
}

func (ps *PartySync) RemoveActor(actor uint16) {
	ps.mu.Lock()
	defer ps.mu.Unlock()
	delete(ps.actors, actor)
}

func (s *Session) partyKillerAllowed(killer, actor uint16) bool {
	if s.PartySync == nil {
		return false
	}
	ps := s.PartySync
	ps.mu.Lock()
	defer ps.mu.Unlock()
	a, aOK := ps.actors[actor]
	k, kOK := ps.actors[killer]
	return aOK && kOK && a == k && a == (partyRoomKey{[2]byte{s.Room.X, s.Room.Y}, s.Room.Map})
}

// SyncPartyDeaths applies shared deaths on this session's own connection. It
// never awards loot/experience again, but still advances room/boss completion.
func (s *Session) SyncPartyDeaths() []uint16 {
	if s == nil || s.PartySync == nil || !s.Loaded {
		return nil
	}
	var changed []uint16
	for _, monster := range s.Monsters {
		if !s.Dead[monster.Entity] && s.PartySync.IsDead(monster.Entity) {
			if s.Dead == nil {
				s.Dead = map[uint16]bool{}
			}
			s.Dead[monster.Entity] = true
			s.recordHellDeath(monster.Entity)
			changed = append(changed, monster.Entity)
		}
	}
	s.tryComplete()
	return changed
}
