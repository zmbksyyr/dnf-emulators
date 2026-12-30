package dnfbridge

import (
	"longheng.io/server/internal/modules/dnf/raid"
	"longheng.io/server/internal/modules/dnf/worldmap"
)

const currentRaidTableReturnSource = "current_exe_raid_battle_table_op72_active_giveup"

// Caller holds dungeon.mu. v153's Anton 018774EF and Luke 0110DC13 standby
// buttons both emit 72/{1,2}. Keep completed runs on their result/reward route; an active
// return is neither completion nor permission to retry or enter another map.
func (s *Service) currentRaidTableActiveReturnReady(session *gameSession, runtime *runtimeDungeonState) bool {
	return s.currentRaidTableActiveReturnFor(session, runtime, nil)
}

func (s *Service) currentRaidTableActiveReturnFor(session *gameSession, runtime *runtimeDungeonState, closed *currentAntonClosedMapReturn) bool {
	if s.options.currentClientVersion != "official-24.9" || session == nil ||
		runtime == nil || runtime.Session == nil || runtime.raidEntry == nil ||
		session.dungeon.runtime != runtime || session.loginRevoked.Load() || !s.currentRaidAuthenticated(session) ||
		!dungeonRuntimeOwnsCharacter(runtime, session.selectedCharacterID) ||
		runtime.Session.Snapshot().Run.Status != worldmap.DungeonRunActive ||
		runtime.Session.Snapshot().Run.DungeonID != runtime.Dungeon.ID {
		return false
	}
	identity, ok := s.boundGameSessionCharacterSnapshot(session)
	if !ok {
		return false
	}
	s.raidMu.Lock()
	defer s.raidMu.Unlock()
	// raidMu -> s.mu matches existing presence ownership. Snapshot acquisition
	// above releases s.mu before raidMu, so no inverse nesting is introduced.
	if !s.boundGameSessionCharacterCurrent(identity) {
		return false
	}
	state := s.runtimeRaidByMemberLocked(session.selectedCharacterID)
	if state == nil || state.Battle == nil {
		return false
	}
	b := state.Battle
	if closed != nil && (identity != closed.identity || state != closed.raid || b != closed.battle || !currentAntonMapClosedForRetreat(b, uint32(runtime.Dungeon.ID))) {
		return false
	}
	if b.Mode == 2 {
		if b.Single || b.ChannelType != 32 || b.Anton == nil || !b.Anton.IsLuke() ||
			s.validateCurrentRaidDungeonBindingLocked(session, runtime, true) != nil ||
			!(&raid.LukeProgression{AntonProgression: b.Anton}).HasEnteredRun(runtime.raidEntry.RunID, uint32(runtime.Dungeon.ID)) {
			return false
		}
	} else if b.Mode != 1 || s.validateCurrentRaidDungeonOwnerLocked(session, runtime, false, true) != nil ||
		!antonTableReturnMapMatches(b, session, runtime) {
		return false
	}
	e := runtime.raidEntry
	p, exists := b.Participation[session.selectedCharacterID]
	if !exists || p.Session != session || p.Runtime != runtime || p.Generation != identity.generation ||
		p.RunID != e.RunID || p.DungeonID != uint32(runtime.Dungeon.ID) || p.Phase != e.Phase || p.Attempt != e.Attempt {
		return false
	}
	if _, accepted := b.ClearedRuns[e.RunID]; accepted {
		return false
	}
	return true
}

// Only the battle-table withdrawal uses this check. Another party may close
// the map after this party entered. Keep the phase, generation, participation
// and uncleared-run checks at both request and town confirmation, without
// granting a new entry, a clear or a reward on the closed map.
func antonTableReturnMapMatches(b *runtimeRaidBattle, session *gameSession, r *runtimeDungeonState) bool {
	if !b.PhaseCompleted {
		for _, d := range b.Dungeons {
			if int64(d.ID) == r.Dungeon.ID && d.State == 0 {
				return true
			}
		}
	}
	return currentAntonMapClosedForRetreat(b, uint32(r.Dungeon.ID)) && r.raidEntry.teamMode &&
		currentAntonMapReturnOwnerMatches(session, r) && !r.antonMapReturnOwner.Completed
}

func currentAntonMapClosedForRetreat(b *runtimeRaidBattle, dungeonID uint32) bool {
	if b == nil || b.Mode != 1 || b.Single || b.TimedOut || b.FiendWar != nil || b.Anton == nil || b.Anton.IsLuke() ||
		b.Anton.Phase() != int(b.Phase) || dungeonID == 0 {
		return false
	}
	if b.PhaseCompleted {
		return b.Anton.PhaseCleared()
	}
	// Unknown or not-yet-loaded maps must not trigger an unsolicited return.
	for _, d := range b.Dungeons {
		if d.ID == dungeonID {
			return d.State != 0
		}
	}
	return false
}
