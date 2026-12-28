// [115US-NEW:town-party] 真人组队副本协调器。
package main

import (
	"context"
	"dfolan/internal/catalog"
	"dfolan/internal/dungeon"
	"dfolan/internal/game/protocol"
	"fmt"
	"sync"
	"time"
)

type realPartyMember struct {
	peer           *lanPeer
	transport      *townRobotTransport
	info, addition []byte
}

// Lock order: fleet -> coordinator -> transport. Snapshots are immutable;
// worldSession is touched only by its own connection.
type realPartyDungeon struct {
	mu        sync.Mutex
	fleet     *townPartyFleet
	party     *townParty // identity only; mutable fields require fleet.mu
	id        uint16
	identity  [2]byte
	leader    *lanPeer
	members   []realPartyMember
	sync      *dungeon.PartySync
	leaderSel protocol.DungeonSelection
	maze      catalog.DungeonMaze
	runID     string
	admitted  map[*lanPeer]bool
	pending   map[*lanPeer]bool
	rooms     map[*lanPeer]catalog.DungeonRoom
	started   bool
	forward   *partyUDPForward
}

// Caller holds fleet.mu and hub.mu while taking this snapshot.
func newRealPartyDungeon(party *townParty, sel protocol.DungeonSelection, maze catalog.DungeonMaze, runID string) *realPartyDungeon {
	c := &realPartyDungeon{party: party, id: party.id, identity: party.identity, leader: party.owner,
		sync: dungeon.NewPartySync(), leaderSel: sel, maze: maze, runID: runID,
		admitted: map[*lanPeer]bool{}, pending: map[*lanPeer]bool{}, rooms: map[*lanPeer]catalog.DungeonRoom{}}
	for _, p := range party.members {
		c.members = append(c.members, realPartyMember{p, party.transports[p], append([]byte(nil), p.info...), append([]byte(nil), p.addition...)})
		c.pending[p] = true
	}
	c.forward = &partyUDPForward{lookup: c.transportForActor}
	return c
}

func (c *realPartyDungeon) active() bool {
	c.mu.Lock()
	defer c.mu.Unlock()
	return len(c.pending) != 0 || len(c.admitted) != 0
}
func (c *realPartyDungeon) member(peer *lanPeer) *realPartyMember {
	for i := range c.members {
		if c.members[i].peer == peer {
			return &c.members[i]
		}
	}
	return nil
}
func (c *realPartyDungeon) transportForActor(actor uint16) *townRobotTransport {
	c.mu.Lock()
	defer c.mu.Unlock()
	for _, m := range c.members {
		if m.peer.actorID == actor && c.admitted[m.peer] {
			return m.transport
		}
	}
	return nil
}

func (w *worldSession) reserveRealPartyDungeon(party *townParty, sel protocol.DungeonSelection, s *dungeon.Session) error {
	f := w.hub.townParties
	f.mu.Lock()
	defer f.mu.Unlock()
	if f.parties[w.peer] != party || f.membership[w.peer] != party {
		return fmt.Errorf("party changed before entry")
	}
	if party.run != nil && party.run.active() {
		return fmt.Errorf("party already has an active dungeon")
	}
	if !party.connectionsReadyLocked() {
		return fmt.Errorf("party members have not completed their connections")
	}
	f.hub.mu.Lock()
	defer f.hub.mu.Unlock()
	for _, p := range party.members {
		if _, ok := f.hub.peers[p]; !ok || !p.placed || p.private || p.partyTasks == nil {
			return fmt.Errorf("party member is not ready in town")
		}
	}
	c := newRealPartyDungeon(party, sel, s.Maze, s.RunID)
	c.fleet = f
	party.run = c
	w.realPartyDungeon = c
	s.BindPartySync(c.sync)
	return nil
}

func (c *realPartyDungeon) startEntry(w *worldSession, client *gameConnection, s *dungeon.Session) {
	c.mu.Lock()
	if c.started || !c.pending[w.peer] {
		c.mu.Unlock()
		return
	}
	c.started = true
	delete(c.pending, w.peer)
	c.admitted[w.peer] = true
	c.rooms[w.peer] = s.Room
	if m := c.member(w.peer); m != nil && m.transport != nil {
		m.transport.setForwarder(c.forward)
	}
	c.mu.Unlock()
	for _, m := range c.members {
		if m.peer == w.peer {
			continue
		}
		peer := m.peer
		select {
		case peer.partyTasks <- func(target *gameConnection) { c.admitMember(target.worldState, target, peer) }:
		default:
			c.memberLeft(peer)
			client.event(map[string]any{"kind": "real_party_member_task_dropped", "actor": peer.actorID, "run": c.runID})
		}
	}
	client.event(map[string]any{"kind": "real_party_dungeon_started", "party": c.id, "run": c.runID})
}

// Caller holds fleet.mu. Final validation and commit serialize with removal.
func (c *realPartyDungeon) memberCurrent(w *worldSession, client *gameConnection, p *lanPeer) bool {
	return w != nil && client != nil && p != nil && client.bootstrapped && w.peer == p &&
		w.role.ID == p.roleID && w.role.ID == client.selectedCharacterID && w.role.AccountID == w.account &&
		w.activeDungeon == nil && w.dungeons != nil && c.fleet.membership[p] == c.party && c.party.run == c
}

func (c *realPartyDungeon) admitMember(w *worldSession, client *gameConnection, member *lanPeer) {
	if client == nil || c.fleet == nil {
		return
	}
	if c.isAdmitted(member) {
		return
	}
	success := false
	defer func() {
		if !success {
			c.memberLeft(member)
		}
	}()
	c.fleet.mu.Lock()
	c.mu.Lock()
	valid := c.memberCurrent(w, client, member) && c.pending[member] && c.admitted[c.leader]
	c.mu.Unlock()
	c.fleet.mu.Unlock()
	if !valid {
		client.event(map[string]any{"kind": "real_party_member_stale", "run": c.runID})
		return
	}
	fail := func(err error) {
		client.event(map[string]any{"kind": "real_party_member_entry_failed", "actor": member.actorID, "run": c.runID, "error": err.Error()})
	}
	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()
	accepted, err := w.acceptedQuestIDs(ctx)
	if err != nil {
		fail(err)
		return
	}
	s, err := dungeon.SelectWithMaze(*w.dungeons, c.leaderSel, w.level, accepted, c.maze, false)
	if err != nil {
		fail(err)
		return
	}
	// 先判次数（只读），再判疲劳：次数不足被拒时不会白扣一次疲劳。
	if err := w.checkDungeonEntryLimit(ctx, s.Definition); err != nil {
		fail(err)
		return
	}
	if w.fatigue != nil && !s.Definition.NoFatigue && w.fatigue.EnterCostFor(s.Definition.ID) > 0 {
		fp, err := w.fatigue.State(ctx, w.account, w.role.ID, time.Now())
		if err != nil {
			fail(err)
			return
		}
		if fp.Used >= fp.Limit {
			fail(fmt.Errorf("member fatigue exhausted"))
			return
		}
	}
	if err := w.checkDungeonTickets(ctx, s); err != nil {
		fail(err)
		return
	}
	s.BindPartySync(c.sync)
	base, err := w.dungeonEntryPlanPreservingParty(ctx, "real_party_member_entry", 16, c.leaderSel, s, &c.identity, true)
	if err != nil {
		fail(err)
		return
	}
	plan := append([]outboundPacket(nil), dungeonSelectionHead()...)
	for _, pkt := range base {
		if pkt.Kind == 1 && pkt.ID == 16 {
			continue
		}
		if pkt.Kind == 0 && pkt.ID == 28 {
			plan = append(plan, c.appearancePlan(member)...)
		}
		plan = append(plan, pkt)
	}
	if err := w.claimDungeonEntry(ctx, s.Definition); err != nil {
		fail(err)
		return
	}
	c.fleet.mu.Lock()
	defer c.fleet.mu.Unlock()
	c.mu.Lock()
	defer c.mu.Unlock()
	if !c.memberCurrent(w, client, member) || !c.pending[member] || !c.admitted[c.leader] {
		return
	}
	tickets, err := w.chargeDungeonTickets(ctx, s)
	if err != nil {
		fail(err)
		return
	}
	plan = append(plan, tickets...)
	if err := client.sendPlan(plan, nil); err != nil {
		fail(err)
		client.output.conn.Close() // Partial scene output requires reconnect.
		return
	}
	w.deathSent = map[uint16]bool{}
	w.drops = nil
	w.resetCards()
	w.completionSent, w.resultSent = false, false
	w.completionErr = nil
	w.realPartyDungeon, w.activeDungeon = c, s
	w.soloPartyReady = false
	w.ordinarySoloParty = nil
	w.selectingDungeon = false
	w.approvedDungeonGate = 0
	delete(c.pending, member)
	c.admitted[member] = true
	c.rooms[member] = s.Room
	if m := c.member(member); m != nil && m.transport != nil {
		m.transport.setForwarder(c.forward)
	}
	w.leaveScene()
	success = true
	client.event(map[string]any{"kind": "real_party_dungeon_member_admitted", "actor": member.actorID, "dungeon": s.Definition.ID, "run": c.runID})
}

func (c *realPartyDungeon) appearancePlan(self *lanPeer) []outboundPacket {
	var out []outboundPacket
	for _, m := range c.members {
		if m.peer == self {
			continue
		}
		out = append(out, outboundPacket{"real_party_dungeon_appearance", 0, 2, append([]byte(nil), m.info...)})
		if len(m.addition) > 0 {
			out = append(out, outboundPacket{"real_party_dungeon_addition", 0, 2, append([]byte(nil), m.addition...)})
		}
	}
	return out
}
func (c *realPartyDungeon) removeLocked(peer *lanPeer) {
	delete(c.pending, peer)
	delete(c.admitted, peer)
	delete(c.rooms, peer)
	if peer != nil {
		c.sync.RemoveActor(peer.actorID)
	}
	if m := c.member(peer); m != nil && m.transport != nil {
		t := m.transport
		t.mu.Lock()
		if t.forward == c.forward {
			t.forward = nil
			t.room = nil
			t.roomLoading = false
			for _, p := range t.peers {
				p.pendingReliable = nil
				p.roomSync = nil
				p.history = nil
			}
		}
		t.mu.Unlock()
	}
}
func (c *realPartyDungeon) memberLeft(peer *lanPeer) {
	c.mu.Lock()
	defer c.mu.Unlock()
	c.removeLocked(peer)
	if peer == c.leader {
		for p := range c.pending {
			c.removeLocked(p)
		}
	}
}
func (c *realPartyDungeon) cancel() {
	c.mu.Lock()
	defer c.mu.Unlock()
	for _, m := range c.members {
		c.removeLocked(m.peer)
	}
}

func (c *realPartyDungeon) roomPlan(w *worldSession) ([]outboundPacket, error) {
	c.mu.Lock()
	defer c.mu.Unlock()
	if w == nil || w.activeDungeon == nil || !c.admitted[w.peer] {
		return nil, nil
	}
	room := w.activeDungeon.Room
	c.rooms[w.peer] = room
	var plan []outboundPacket
	for _, m := range c.members {
		peer := m.peer
		r, ok := c.rooms[peer]
		if peer == w.peer || !c.admitted[peer] || !ok || r.X != room.X || r.Y != room.Y || r.Map != room.Map {
			continue
		}
		own := c.member(w.peer)
		if own == nil || own.transport == nil {
			continue
		}
		var slot byte = 255
		own.transport.mu.Lock()
		for i, p := range own.transport.peers {
			if p.actor == peer.actorID {
				slot = own.transport.wireSlotLocked(p, byte(i+1))
				break
			}
		}
		own.transport.mu.Unlock()
		if slot >= 4 {
			continue
		}
		state, err := protocol.UserState(peer.actorID, protocol.UserStateDungeon)
		if err != nil {
			return nil, err
		}
		start, err := protocol.StartMap(protocol.StartMapState{ReuseRoom: true, Position: [2]byte{room.X, room.Y}, Map: room.Map, PartyActorSlot: &slot})
		if err != nil {
			return nil, err
		}
		plan = append(plan, outboundPacket{"real_party_dungeon_actor_state", 0, 3, state}, outboundPacket{"real_party_dungeon_actor_room", 0, 29, start})
	}
	return plan, nil
}
func (c *realPartyDungeon) commitRoom(w *worldSession) {
	if w == nil || w.activeDungeon == nil {
		return
	}
	c.mu.Lock()
	defer c.mu.Unlock()
	if !c.admitted[w.peer] {
		return
	}
	r := w.activeDungeon.Room
	c.rooms[w.peer] = r
	c.sync.SetActorRoom(w.peer.actorID, [2]byte{r.X, r.Y}, r.Map)
	if m := c.member(w.peer); m != nil && m.transport != nil {
		m.transport.setRoom(&[2]uint16{uint16(r.X), uint16(r.Y)})
		m.transport.mu.Lock()
		m.transport.partyMap = r.Map
		m.transport.mu.Unlock()
	}
}
func (c *realPartyDungeon) isAdmitted(peer *lanPeer) bool {
	c.mu.Lock()
	defer c.mu.Unlock()
	return c.admitted[peer]
}
func (w *worldSession) ownsRealParty(id uint16) *townParty {
	if w == nil || w.hub == nil || w.hub.townParties == nil || w.peer == nil {
		return nil
	}
	f := w.hub.townParties
	f.mu.Lock()
	defer f.mu.Unlock()
	p := f.parties[w.peer]
	// Live CMD16 from the authenticated captain uses the native no-party
	// sentinel even after N9 installed the roster (2026-10-22 23:15:56).
	// Resolve that sentinel only through the server's current owner/membership;
	// never admit a member, stale owner, or a different explicit party ID.
	if p == nil || p.owner != w.peer || f.membership[w.peer] != p || (p.id != id && id != 65535) {
		return nil
	}
	return p
}
func (w *worldSession) realPartyDungeonRoomPlan() ([]outboundPacket, error) {
	if w.realPartyDungeon == nil {
		return nil, nil
	}
	return w.realPartyDungeon.roomPlan(w)
}
func (w *worldSession) commitRealPartyRoom() {
	if w.realPartyDungeon != nil {
		w.realPartyDungeon.commitRoom(w)
	}
}
func (w *worldSession) leaveRealPartyDungeon() {
	if w.realPartyDungeon != nil {
		c := w.realPartyDungeon
		if c.fleet != nil {
			c.fleet.mu.Lock()
		}
		c.memberLeft(w.peer)
		w.realPartyDungeon = nil
		if c.fleet != nil {
			if c.party.run == c && !c.active() && len(c.party.members) == 1 {
				c.fleet.publishRemainingLocked(c.party)
			}
			c.fleet.mu.Unlock()
		}
	}
}
func (w *worldSession) startRealPartyEntry(client *gameConnection, s *dungeon.Session) {
	if w.realPartyDungeon != nil {
		w.realPartyDungeon.startEntry(w, client, s)
	}
}

// The connection timer coalesces death delivery without filling partyTasks.
func (client *gameConnection) syncRealPartyDeaths() error {
	w := client.worldState
	if w == nil || w.realPartyDungeon == nil || w.activeDungeon == nil || !w.realPartyDungeon.isAdmitted(w.peer) {
		return nil
	}
	changed := w.activeDungeon.SyncPartyDeaths()
	var plan []outboundPacket
	for _, id := range changed {
		if !w.deathSent[id] {
			plan = append(plan, outboundPacket{"monster_death_confirmed", 0, 38, protocol.MonsterDeathConfirmed(id)})
		}
	}
	completion, err := w.completeDungeon()
	if err != nil {
		client.event(map[string]any{"kind": "real_party_completion_retry", "error": err.Error()})
		completion = nil
	}
	plan = append(plan, completion...)
	if err = client.sendPlan(plan, func(packet outboundPacket) {
		if packet.Name == "dungeon_clear_enabled" || packet.Name == "赤红铁矿领主通关确认" {
			w.completionSent = true
		}
	}); err != nil {
		return err
	}
	if w.deathSent == nil {
		w.deathSent = map[uint16]bool{}
	}
	for _, id := range changed {
		w.deathSent[id] = true
	}
	return nil
}
