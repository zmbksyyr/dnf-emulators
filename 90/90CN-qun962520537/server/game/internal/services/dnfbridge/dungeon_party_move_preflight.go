package dnfbridge

import (
	"fmt"

	"longheng.io/server/internal/modules/dnf/dungeoncmd"
	"longheng.io/server/internal/modules/dnf/raid"
	"longheng.io/server/internal/modules/dnf/worldmap"
)

// Check resident room ownership before sending the leader's op29. This is not
// a door-position quorum: internal follower movement carries no client arrival
// evidence. No dungeon lock is held while acquiring another member's lock.
// Members may still disconnect after this check; socket writes are not atomic.
func (s *Service) preflightRuntimePartyRoomOwners(leader *gameSession, request dungeoncmd.MoveMapRequest) error {
	_, err := s.prepareRuntimePartyRoomMoveTargets(leader, request)
	return err
}

func (s *Service) prepareRuntimePartyRoomMoveTargets(leader *gameSession, request dungeoncmd.MoveMapRequest) (map[uint16]partyRoomMoveTarget, error) {
	if leader == nil || leader.selectedCharacterID == 0 {
		return nil, nil
	}
	state := s.runtimePartyStateForSession(leader)
	if state.PartyID <= 0 {
		return nil, nil
	}
	leader.dungeon.mu.Lock()
	runtime := leader.dungeon.runtime
	if runtime == nil || runtime.Session == nil || runtime.Room == nil {
		leader.dungeon.mu.Unlock()
		return nil, nil // The established local move handler owns this refusal.
	}
	scene, ok := runtime.Session.RuntimeScene()
	if !ok || (scene.Coordinate.X == int64(request.NextX) && scene.Coordinate.Y == int64(request.NextY)) {
		leader.dungeon.mu.Unlock()
		return nil, nil // Keep the existing same-coordinate layer/ACK path unchanged.
	}
	source := runtimeDungeonRoomKeyFromScene(scene)
	dungeonID, mazeIndex, seed := runtime.Dungeon.ID, runtime.MazeIndex, runtime.Seed
	instance := runtime.partyInstance
	if err := s.checkPartyMoveSourceLocked(leader, runtime, scene, uint16(state.PartyID)); err != nil {
		leader.dungeon.mu.Unlock()
		return nil, err
	}
	if state.UserID != leader.selectedCharacterID {
		leader.dungeon.mu.Unlock()
		return nil, nil
	}
	// A member can reach this exact adjacent room before the leader's op45.
	// Preview only: the normal planner still checks source combat and topology.
	preview, previewErr := runtime.Session.PreviewMoveByteTransition(request.NextX, request.NextY)
	target := runtimeDungeonRoomKeyFromScene(preview.Scene)
	leader.dungeon.mu.Unlock()

	targets := make(map[uint16]partyRoomMoveTarget)
	for _, member := range runtimePartyMembers(state) {
		if member.UserID == 0 || member.UserID == leader.selectedCharacterID {
			continue
		}
		identity, found := s.onlineGameSessionCharacterSnapshot(member.UserID)
		follower := identity.session
		if !found || follower == leader {
			return nil, fmt.Errorf("party member %d has no resident game session before room transition", member.UserID)
		}
		followerState := s.runtimePartyStateForSession(follower)
		if followerState.PartyID != state.PartyID || followerState.UserID != state.UserID {
			return nil, fmt.Errorf("party member %d changed party before room transition", member.UserID)
		}
		follower.dungeon.mu.Lock()
		err := s.validateRuntimePartyRoomOwner(follower, uint16(state.PartyID), source, dungeonID, mazeIndex, seed, instance)
		if err != nil && instance != nil && previewErr == nil {
			fr := follower.dungeon.runtime
			if fr != nil && fr.Dungeon.ID == dungeonID && fr.MazeIndex == mazeIndex &&
				runtimePartyMovePlanCommitted(fr, runtimePartyDungeonMovePlan{target: target, seed: fr.Seed, instance: instance, room: fr.Room}) {
				err = nil
			}
		}
		if err == nil && !s.boundGameSessionCharacterCurrent(identity) {
			err = fmt.Errorf("party member binding changed during room preflight")
		}
		if err == nil {
			targets[member.UserID] = snapshotPartyRoomMoveTargetLocked(identity)
		}
		follower.dungeon.mu.Unlock()
		if err != nil {
			return nil, fmt.Errorf("party member %d cannot follow room transition: %w", member.UserID, err)
		}
	}
	return targets, nil
}

// Caller holds this member's dungeon lock. Validate both the session scene and
// its cached room/seed; matching coordinates alone can name a previous run.
func (s *Service) validateRuntimePartyRoomOwner(session *gameSession, partyID uint16, source runtimeDungeonRoomKey, dungeonID int64, mazeIndex int, seed uint32, instance *dungeonPartyInstance) error {
	runtime := session.dungeon.runtime
	if runtime == nil || runtime.Session == nil || runtime.Room == nil {
		return errDungeonWorldMapUnavailable
	}
	scene, ok := runtime.Session.RuntimeScene()
	if !ok || runtimeDungeonRoomKeyFromScene(scene) != source ||
		runtime.Dungeon.ID != dungeonID || runtime.MazeIndex != mazeIndex || runtime.Seed != seed ||
		(instance != nil && runtime.partyInstance != instance) {
		return fmt.Errorf("%w: party member source room/run differs from leader", errDungeonMoveRuntimeOwnerMismatch)
	}
	if err := s.checkPartyMoveSourceLocked(session, runtime, scene, partyID); err != nil {
		return err
	}
	_, err := runtime.currentDungeonRoomVisit(scene)
	return err
}

// Called under this session's dungeon lock. A local room and its cached visit
// can agree with each other while both point outside the instance. Only a live
// Luke participant may reattach an uncommitted copy of the very same actors.
func (s *Service) checkPartyMoveSourceLocked(session *gameSession, r *runtimeDungeonState, scene worldmap.DungeonRoomScene, partyID uint16) error {
	inst := r.partyInstance
	if inst == nil {
		return nil
	}
	key := runtimeDungeonRoomKeyFromScene(scene)
	visit := r.Rooms[key]
	inst.mu.Lock()
	shared := inst.rooms[key]
	inst.mu.Unlock()
	if shared.Room == r.Room && (visit == nil || visit.Room == r.Room) {
		return nil
	}
	mismatch := errDungeonMoveRuntimeOwnerMismatch
	e := r.raidEntry
	if shared.Room == nil || visit == nil || visit.Room == nil || visit.Seed != r.Seed || runtimeDungeonRoomKeyFromScene(visit.Scene) != key || e == nil || !e.teamMode || r.townReturnPending || r.Session.Snapshot().Run.Status != worldmap.DungeonRunActive || !s.currentRaidAuthenticated(session) {
		return mismatch
	}
	if shared.MoveSeedKnown {
		if shared.MoveSeed != r.Seed {
			return mismatch
		}
	} else if key.X != inst.key.RoomX || key.Y != inst.key.RoomY || key.MapID != inst.key.MapID || r.Seed != inst.key.Seed {
		return mismatch
	}
	if inst.key.PartyID != partyID || inst.key.DungeonID != r.Dungeon.ID || inst.key.MazeIndex != r.MazeIndex || inst.key.RaidKey != e.RaidKey || inst.key.RaidRunID != e.RunID || inst.key.RaidInstanceID != e.InstanceID {
		return mismatch
	}
	s.raidMu.Lock()
	valid := s.validateCurrentRaidDungeonEntryBindingLocked(session, r) == nil
	if valid {
		b := s.runtimeRaidByMemberLocked(session.selectedCharacterID).Battle
		_, cleared := b.ClearedRuns[e.RunID]
		valid = !cleared && b.Mode == 2 && !b.Single && b.Anton != nil && b.Anton.IsLuke() && (&raid.LukeProgression{AntonProgression: b.Anton}).HasEnteredRun(e.RunID, uint32(r.Dungeon.ID))
	}
	s.raidMu.Unlock()
	if !valid {
		return mismatch
	}
	local := r.Room
	if local == shared.Room {
		local = visit.Room
	} else if visit.Room != shared.Room && visit.Room != local {
		return mismatch
	}
	if !canRestoreLukeSource(local, shared.Room, r.Session, scene) {
		return mismatch
	}
	id := session.selectedCharacterID
	inst.mu.Lock()
	if inst.rooms[key].Room != shared.Room || inst.sessions[id] != session || inst.memberRuntimes[id] != r || inst.scenes[id] != r.Session || inst.dropOwner != r.DropOwner {
		inst.mu.Unlock()
		return mismatch
	}
	// Keep the cache's drop RNG, object-key allocator, awards and the original
	// ledger. No new START_MAP, placement, monster creation or reward delivery.
	r.Room = shared.Room
	visit.Room = shared.Room
	inst.mu.Unlock()
	shared.Room.ReconcileDefeatedHostiles(r.Session)
	return nil
}

func canRestoreLukeSource(local, shared *runtimeDungeonRoom, session *worldmap.DungeonSession, scene worldmap.DungeonRoomScene) bool {
	local.mu.RLock()
	pristine := len(local.deathBodies) == 0 && len(local.raidDeathVisuals) == 0 && len(local.combatDeaths) == 0 && len(local.materialRecipients) == 0 && local.cardGoldKills == (currentDungeonCardKillCounts{})
	local.mu.RUnlock()
	if !pristine {
		return false
	}
	shared.mu.RLock()
	_, announced := shared.announcedSessions[session]
	shared.mu.RUnlock()
	if !announced {
		return false
	}
	a, b := local.Snapshot(), shared.Snapshot()
	if a.Coordinate != scene.Coordinate || a.MapID != scene.Map.Map.ID || a.Coordinate != b.Coordinate || a.MapID != b.MapID || len(a.Monsters) != len(b.Monsters) || len(a.ExtendedActors) != len(b.ExtendedActors) || len(a.OpaqueHostiles) != 0 || len(b.OpaqueHostiles) != 0 {
		return false
	}
	for i, m := range a.Monsters {
		peer := b.Monsters[i]
		if m.State == runtimeDungeonMonsterDefeated || m.ObjectKey != peer.ObjectKey || m.Reference != peer.Reference || m.Spawn != peer.Spawn || m.RoomClearSkipByte != peer.RoomClearSkipByte || scene.RuntimeObjects[m.ObjectKey] != m.Reference {
			return false
		}
	}
	for i, m := range a.ExtendedActors {
		peer := b.ExtendedActors[i]
		if m.State == runtimeDungeonMonsterDefeated || m.ObjectKey != peer.ObjectKey || m.Kind != peer.Kind || m.Packet != peer.Packet || (m.HostileReference == nil) != (peer.HostileReference == nil) {
			return false
		}
		if m.HostileReference != nil && (*m.HostileReference != *peer.HostileReference || scene.RuntimeObjects[m.ObjectKey] != *m.HostileReference) {
			return false
		}
	}
	return true
}
