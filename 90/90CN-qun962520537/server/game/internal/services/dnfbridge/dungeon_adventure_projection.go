package dnfbridge

// Team raids keep their original per-kill transactions. Only the UI roster
// can share the ordinary room-clear boundary. Use the frozen team entry so
// a channel, a placeholder binding or a solo raid cannot opt in by accident.
func (s *Service) defersTeamRaidAdventureInfo(r *runtimeDungeonState) bool {
	return s.options.currentClientVersion == "official-24.9" && r != nil && r.Room != nil && r.Session != nil &&
		r.raidEntry != nil && r.raidEntry.teamMode && r.raidEntry.InstanceID != "" && r.raidEntry.RunID != "" &&
		r.Tournament == nil && r.guildPractice == nil && !currentFriendlyGuildPractice(r)
}

// Only the UI projection is deferred. The ordinary EXP transaction has already
// persisted the account's adventure/capsule balances before this is called.
// Keep the large roster out of the TCP stream while this room is still fighting.
func (s *Service) sendCurrentMonsterAdventureInfo(session *gameSession, runtime *runtimeDungeonState, source string) error {
	if session == nil {
		return nil
	}
	if runtime != nil && runtime == session.dungeon.runtime &&
		(s.currentDungeonDeathBurstEnabled(session) || s.defersTeamRaidAdventureInfo(runtime)) {
		runtime.monsterAdventureInfoPending = true
		return nil
	}
	return s.sendCurrentAdventureInfoPushFromAccount(session, session.selectedCharacterID, source)
}

// Called after the complete death command/burst, including boss-forced visual
// deaths. Calling this from the EXP flush would put the roster ahead of those
// remaining death notifications again. The caller owns the dungeon lock or the
// session event; no timer or background goroutine reads this projection flag.
func (s *Service) flushCurrentMonsterAdventureInfo(session *gameSession, runtime *runtimeDungeonState) error {
	if session == nil || session.dungeonDeathBurst != nil || runtime == nil || runtime != session.dungeon.runtime || !runtime.monsterAdventureInfoPending ||
		!dungeonRuntimeOwnsCharacter(runtime, session.selectedCharacterID) || session.loginRevoked.Load() || runtime.Session == nil {
		return nil
	}
	scene, ok := runtime.Session.RuntimeScene()
	if !ok || !scene.Cleared {
		return nil
	}
	if err := s.sendCurrentAdventureInfoPushFromAccount(session, session.selectedCharacterID, "monster_experience_room_complete"); err != nil {
		return err
	}
	runtime.monsterAdventureInfoPending = false
	return nil
}

// The player left a live room before the normal clear projection. Wait for
// the returning client's loading ACK, then re-read its own committed account.
// No old runtime, snapshot or character data crosses the scene boundary.
func (s *Service) flushRaidAdventureOnTownReady(p *gameSession) error {
	p.dungeon.mu.Lock()
	owner := p.raidAdventureReturn
	ready := owner.session == p && p.dungeon.runtime == nil && !p.confirmedDungeonReturnStatePending
	p.dungeon.mu.Unlock()
	if !ready || p.loginRevoked.Load() || !s.boundGameSessionCharacterCurrent(owner) {
		return nil
	}
	if err := s.sendCurrentAdventureInfoPushFromAccount(p, owner.character, "raid_monster_experience_town_ready"); err != nil {
		return err
	}
	p.dungeon.mu.Lock()
	if p.raidAdventureReturn == owner {
		p.raidAdventureReturn = boundGameSessionCharacter{}
	}
	p.dungeon.mu.Unlock()
	return nil
}
