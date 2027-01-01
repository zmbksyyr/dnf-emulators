package dnfbridge

import (
	"os"
	"strings"

	"longheng.io/server/internal/modules/dnf/alignedcmd"
)

// Requires the paired current-EXE native same-area visual creator. Default
// remains off; public deployment must first deliver that client capability.
const townDisplayOnlyEnv = "DNFBRIDGE_TOWN_DISPLAY_ONLY"

func townDisplayOnlyEnabled() bool {
	switch strings.ToLower(strings.TrimSpace(os.Getenv(townDisplayOnlyEnv))) {
	case "on", "true", "1", "yes":
		return true
	}
	return false
}

func (s *Service) currentTownDisplayOnlyProjection(target *gameSession, actor onlinePlayerInfo, source string) bool {
	if !townDisplayOnlyEnabled() || s.options.currentClientVersion != "official-24.9" || s.onlinePlayers == nil ||
		target == nil || actor.Session == nil || actor.CharacterID == target.selectedCharacterID {
		return false
	}
	switch source {
	case "town_copresence_actor_state_newcomer_to_existing", "town_copresence_actor_state_existing_to_newcomer",
		"town_copresence_actor_state_after_finish_loading", townVisualInstallSource:
	default:
		return false
	}
	observerIdentity, observerCurrent := s.boundGameSessionCharacterSnapshot(target)
	actorIdentity, actorCurrent := s.boundGameSessionCharacterSnapshot(actor.Session)
	if !observerCurrent || !actorCurrent || observerIdentity.character != target.selectedCharacterID ||
		actorIdentity.character != actor.CharacterID {
		return false
	}
	observer, found := s.onlinePlayers.PlayerForCharacter(target.selectedCharacterID)
	currentActor, present := s.onlinePlayers.PlayerForCharacter(actor.CharacterID)
	// Presence can retain a same-character auxiliary transport. The loader has
	// already selected the current directory owner; compare that owner's full
	// channel with the area record, not the cached transport pointer.
	if !found || !present || observer.Session == nil || currentActor.Session == nil ||
		observer.ChannelID == 0 || observer.ChannelID != currentActor.ChannelID ||
		currentTownPresenceChannelID(target) != observer.ChannelID ||
		currentTownPresenceChannelID(actor.Session) != currentActor.ChannelID ||
		!s.onlinePlayers.PeerInSameArea(actor.CharacterID, target.selectedCharacterID) {
		return false
	}
	if observer.Instance != 0 || currentActor.Instance != 0 ||
		observer.RaidBattleInstance != "" || currentActor.RaidBattleInstance != "" {
		// Allow lightweight display-only projection inside the same raid
		// waiting/battle area (Fiend War town=98 area>=2, Anton/Luke waiting
		// areas) where peers share the exact raid and battle instance.
		// Private rooms and guild halls remain excluded.
		if observer.Instance == 0 || observer.Instance != currentActor.Instance ||
			observer.RaidBattleInstance != currentActor.RaidBattleInstance ||
			!s.currentAntonWaitingArea(observer.TownID, observer.AreaID) ||
			!s.currentAntonWaitingArea(currentActor.TownID, currentActor.AreaID) {
			return false
		}
	}
	// A real retained singleton lobby is not a multiplayer actor. Keep its
	// authoritative op9 row and invitation/join semantics while avoiding the
	// full equipment/skill initialization for this ordinary town projection.
	// 只有双方都是"单人/无队伍"状态才走精简投影；同一支多人队伍或其它队伍一律走
	// 完整 mode1（town_display_only_test.go 与 town_display_singleton_test.go 同口径）。
	observerState := s.townCopresenceActorPartyState(target)
	actorState := s.townCopresenceActorPartyState(actor.Session)
	return townDisplayOnlySoloState(observerState, target.selectedCharacterID) &&
		townDisplayOnlySoloState(actorState, actor.CharacterID) &&
		s.boundGameSessionCharacterCurrent(observerIdentity) && s.boundGameSessionCharacterCurrent(actorIdentity)
}

// townDisplayOnlySameMultiplayerParty 报告两个角色是否属于同一支多人队伍
// （PartyID 相同，或一方成员表里真的有对方；同角色/未知身份按"同队"保守处理）。
// 本文件的精简投影判定已改用 townDisplayOnlySoloState，但上游
// town_visibility_delivery.go 的"同区裁剪"仍在引用它，故保留这份上游实现。
func townDisplayOnlySameMultiplayerParty(observerState, actorState alignedcmd.PartyState, observerID, actorID uint16) bool {
	if observerID == 0 || actorID == 0 || observerID == actorID {
		return true
	}
	if observerState.PartyID < 0 || actorState.PartyID < 0 {
		return true
	}
	if observerState.PartyID > 0 && observerState.PartyID == actorState.PartyID {
		return true
	}
	if observerState.PartyID > 0 {
		members := runtimePartyMembers(observerState)
		if len(members) >= 2 && containsRuntimePartyMember(members, actorID) {
			return true
		}
	}
	if actorState.PartyID > 0 {
		members := runtimePartyMembers(actorState)
		if len(members) >= 2 && containsRuntimePartyMember(members, observerID) {
			return true
		}
	}
	return false
}

func townDisplayOnlySoloState(state alignedcmd.PartyState, characterID uint16) bool {
	if state.PartyID == 0 {
		return true
	}
	if state.PartyID < 0 || characterID == 0 || state.UserID != characterID {
		return false
	}
	members := runtimePartyMembers(state)
	return len(members) == 1 && members[0].UserID == characterID
}

func (p *gameSession) rememberTownDisplayPeer(identity boundGameSessionCharacter) {
	if identity.session == nil || identity.character == 0 {
		return
	}
	p.townDisplayMu.Lock()
	defer p.townDisplayMu.Unlock()
	if p.townDisplayPeers == nil {
		p.townDisplayPeers = make(map[uint16]boundGameSessionCharacter)
	}
	p.townDisplayPeers[identity.character] = identity
}

func (p *gameSession) forgetTownDisplayPeer(id uint16) {
	p.townDisplayMu.Lock()
	defer p.townDisplayMu.Unlock()
	delete(p.townDisplayPeers, id)
}

func (p *gameSession) clearTownDisplayPeers() {
	p.townDisplayMu.Lock()
	defer p.townDisplayMu.Unlock()
	p.townDisplayPeers = nil
}

// All repository and wire work happens after taking a bounded snapshot of the
// party's own members. It never recursively emits an op9 frame. No promotion
// may bind a display-only actor as a full party actor by accident.
func (s *Service) upgradeTownDisplayPeersForParty(target *gameSession, state alignedcmd.PartyState) error {
	if state.PartyID <= 0 || target == nil || s.onlinePlayers == nil {
		return nil
	}
	members := runtimePartyMembers(state)
	// A singleton's kind0 record is still sent, but must not immediately undo
	// the display-only decision with a recursive full mode1 projection.
	if len(members) < 2 {
		return nil
	}
	targetIsPartyMember := false
	for _, member := range members {
		if member.UserID == target.selectedCharacterID && target.selectedCharacterID != 0 {
			targetIsPartyMember = true
			break
		}
	}
	if !targetIsPartyMember {
		return nil
	}
	var identities []boundGameSessionCharacter
	target.townDisplayMu.Lock()
	for _, member := range members {
		if identity, ok := target.townDisplayPeers[member.UserID]; ok {
			identities = append(identities, identity)
		}
	}
	target.townDisplayMu.Unlock()
	for _, identity := range identities {
		if !s.boundGameSessionCharacterCurrent(identity) ||
			!s.onlinePlayers.PeerInSameArea(identity.character, target.selectedCharacterID) {
			target.forgetTownDisplayPeer(identity.character)
			continue
		}
		actor, found := s.onlinePlayers.PlayerForCharacter(identity.character)
		if !found || actor.ChannelID != currentTownPresenceChannelID(identity.session) {
			continue
		}
		// Use the same canonical actor for promotion even when the area record
		// still belongs to its auxiliary transport.
		actor.Session = identity.session
		if err := s.sendTownRemoteActorStateWithPartyFrame(target, actor, "town_display_only_party_upgrade", false); err != nil {
			return err
		}
	}
	return nil
}
