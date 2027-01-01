package dnfbridge

import "longheng.io/server/internal/modules/dnf/dnfenum"

// currentRaidSelectorOpenAdmission decides whether an upper op15 (town/raid
// "select dungeon" window) may open in an Anton/Luke raid channel.
//
// Native op15 carries two different intents on channel types 23/32:
//
//   - Before the raid has started it opens the raid recruiting UI (create /
//     search / invite / application window). That window is the only native
//     entry point for forming a raid, so it must open when the player has no
//     raid object yet and while their raid is still recruiting.
//   - After the raid has started it opens the in-raid map/phase selector. That
//     projection is owned by the committed battle instance, so the previous
//     start/owner checks stay: a started raid without a matching battle
//     instance must not receive another raid's map projection.
//
// The map-entry guard (phase, deadline, dungeon availability) remains the
// authority for actually entering a dungeon; this predicate only gates the UI
// page and the self battle projection that follows the acknowledgement.
func (s *Service) currentRaidSelectorOpenAdmission(session *gameSession) (bool, string) {
	if s == nil || s.options.currentClientVersion != "official-24.9" || session == nil ||
		(session.channel.Type != dnfenum.RaidChannelType && session.channel.Type != dnfenum.HiddenRaidType) {
		return true, "outside_anton_luke_selector_scope"
	}
	if !s.currentRaidAuthenticated(session) {
		return false, "raid_selector_owner_unavailable"
	}
	s.raidMu.Lock()
	defer s.raidMu.Unlock()
	state := s.runtimeRaidByMemberLocked(session.selectedCharacterID)
	if state == nil {
		// No raid object yet: this is the creation/search window. Admission is
		// the authenticated account above; creating the raid itself still goes
		// through op664's own name/route/channel validation.
		return true, "raid_selector_recruiting_ui"
	}
	if !state.Started {
		// Recruiting layout: the waiting window owns metadata/roster and this
		// op15 only opens the recruiting UI. No battle projection exists yet,
		// so the post-start owner checks below would have nothing to verify.
		return true, "raid_selector_recruiting_ui"
	}
	if state.Battle == nil {
		return false, "raid_selector_battle_missing"
	}
	b := state.Battle
	if b.ChannelID != session.channel.ID || b.ChannelType != session.channel.Type ||
		b.MemberAccounts[session.selectedCharacterID] != s.accountIDForSession(session) {
		return false, "raid_selector_admission_owner_mismatch"
	}
	return true, "raid_selector_started_owner"
}
