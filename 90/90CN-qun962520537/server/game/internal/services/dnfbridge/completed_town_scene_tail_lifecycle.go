package dnfbridge

// Server-tail retirement only; never callback, actor or reward authorization.
// Access holds townMu. Pointer identity separates consecutive return routes.
const currentTownEnterSelectReasonCompletedReturnTailPending = "completed_dungeon_return_town_scene_tail_pending"

type currentCompletedTownSceneTailOwner struct {
	characterID   uint16
	channelID     int
	serverID      int
	ownerContext  byte
	connectionID  string
	clientSettled bool
}

func currentCompletedTownSceneTailOwnerMatchesLocked(s *gameSession, o *currentCompletedTownSceneTailOwner) bool {
	return s != nil && o != nil && s.completedTownSceneTailOwner == o && o.characterID != 0 &&
		s.selectedCharacterID == o.characterID && s.channel.ID == o.channelID &&
		s.channel.ServerID == o.serverID && s.connID == o.connectionID && currentTownActorOwnerContext(s) == o.ownerContext
}
func armCurrentCompletedTownSceneTailOwnerLocked(s *gameSession, characterID uint16) {
	if s == nil || characterID == 0 || s.selectedCharacterID != characterID ||
		s.initialTownRouteCharacterID != characterID || s.initialTownRouteStage < currentInitialTownRoutePlayerStateSent ||
		!s.sceneBootstrapTailDeferred || s.sceneBootstrapTailSent || s.initialTownLegacySceneReadyAccepted {
		return
	}
	s.completedTownSceneTailOwner = &currentCompletedTownSceneTailOwner{characterID: characterID,
		channelID: s.channel.ID, serverID: s.channel.ServerID, connectionID: s.connID, ownerContext: currentTownActorOwnerContext(s)}
}
func captureCurrentCompletedTownSceneTailOwnerLocked(s *gameSession) *currentCompletedTownSceneTailOwner {
	if s == nil {
		return nil
	}
	o := s.completedTownSceneTailOwner
	if !currentCompletedTownSceneTailOwnerMatchesLocked(s, o) || s.initialTownRouteCharacterID != o.characterID ||
		s.initialTownRouteStage < currentInitialTownRoutePlayerStateSent || !s.sceneBootstrapTailDeferred ||
		s.sceneBootstrapTailSent || s.initialTownLegacySceneReadyAccepted {
		return nil
	}
	return o
}
func finishCurrentCompletedTownSceneTailAfterAreaCommitLocked(s *gameSession, o *currentCompletedTownSceneTailOwner) bool {
	if !currentCompletedTownSceneTailOwnerMatchesLocked(s, o) || s.townSceneReadyCharacterID != o.characterID ||
		s.initialTownRouteCharacterID != 0 || s.initialTownRouteStage != currentInitialTownRouteIdle ||
		!s.sceneBootstrapTailDeferred || s.sceneBootstrapTailSent || s.initialTownLegacySceneReadyAccepted {
		return false
	}
	s.sceneBootstrapTailDeferred = false
	resetCurrentDeferredSelectSceneTailProgress(s)
	s.completedTownSceneTailOwner = nil
	return true
}

// currentCompletedTownReturnPendingSettlementLocked reports whether a
// completed-dungeon return has emitted op24 + town actor rebuild, but the
// client has not yet proven town landing via op35, town op37, SET_USER_AREA,
// or deferred select-scene tail completion. Caller holds townMu.
func currentCompletedTownReturnPendingSettlementLocked(s *gameSession) bool {
	if s == nil {
		return false
	}
	o := s.completedTownSceneTailOwner
	return o != nil && !o.clientSettled && currentCompletedTownSceneTailOwnerMatchesLocked(s, o)
}

func currentCompletedTownReturnPendingSettlement(s *gameSession) bool {
	if s == nil {
		return false
	}
	s.townMu.Lock()
	defer s.townMu.Unlock()
	return currentCompletedTownReturnPendingSettlementLocked(s)
}

func markCurrentCompletedTownReturnSettledLocked(s *Service, session *gameSession) {
	if s == nil || session == nil {
		return
	}
	o := session.completedTownSceneTailOwner
	if o == nil || o.clientSettled || !currentCompletedTownSceneTailOwnerMatchesLocked(session, o) {
		return
	}
	o.clientSettled = true
	// op24 后客户端重建角色，首次确认落地时恢复换装。
	s.reapplyCompletedTownReturnBuff(session, "completed_dungeon_return_town_landing_settled")
}

// 配对模式按两组重发。普通国服仅恢复已有登记，避免空快照重置技能页。
// sendBuffSwapReapplyOwned 与登录回放同样不获取 townMu。
func (s *Service) reapplyCompletedTownReturnBuff(session *gameSession, source string) {
	if !s.currentClientLoadoutOwnsBuffSwap1428() {
		return
	}
	if err := s.sendBuffSwapReapplyOwned(session, source, !buffGroupSyncEnabled(), false, false); err != nil {
		s.logGameEvent(session, "game-buff-swap-completed-return-reapply-failed", "source", source, "error", err)
	}
}

func markCurrentCompletedTownReturnSettled(s *Service, session *gameSession) {
	if s == nil || session == nil {
		return
	}
	session.townMu.Lock()
	markCurrentCompletedTownReturnSettledLocked(s, session)
	session.townMu.Unlock()
}
