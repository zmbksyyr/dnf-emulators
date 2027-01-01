package dnfbridge

import (
	"errors"

	"longheng.io/server/internal/modules/dnf/alignedcmd"
	"longheng.io/server/internal/platform/eventloop"
)

// Entry-cost admission already owns the exact rows debited by its group
// transaction. Deliver one scoped incremental refresh on each recipient's own
// event loop; a session without a loop runs inline through the same helper.
func (s *Service) postRuntimeRaidEntryCostInventoryChanges(source *gameSession, state runtimeRaidState, changes raidEntryCostChanges) {
	if s == nil || len(changes) == 0 {
		return
	}
	for _, member := range state.Members {
		refreshes := changes[member.CharID]
		if len(refreshes) == 0 {
			continue
		}
		peer, found := s.onlineGameSession(member.CharID)
		if member.CharID == selectedCharacterID(source) {
			peer, found = source, true
		}
		if !found {
			continue
		}
		identity, bound := s.boundGameSessionCharacterSnapshot(peer)
		if !bound || identity.character != member.CharID {
			continue
		}
		var account string
		if state.Battle != nil {
			account = state.Battle.MemberAccounts[member.CharID]
			if account == "" {
				continue
			}
		}
		refreshes = append([]alignedcmd.ItemSlotRefresh(nil), refreshes...)
		s.submitRuntimeRaidEntryCostInventoryChange(peer, identity, refreshes, state.RaidKey, account)
	}
}

func (s *Service) submitRuntimeRaidEntryCostInventoryChange(peer *gameSession, identity boundGameSessionCharacter, refreshes []alignedcmd.ItemSlotRefresh, raidKey uint32, account string) {
	if !s.boundGameSessionCharacterCurrent(identity) {
		return
	}
	run := func() error {
		if !s.boundGameSessionCharacterCurrent(identity) || (account != "" && s.accountIDForSession(peer) != account) {
			return nil
		}
		if err := s.sendSelectedIncrementalItemSlotRefreshes(peer, "raid_entry_cost_after_commit", refreshes); err != nil {
			s.failRuntimeRaidRecipient(peer, "entry_cost_inventory", err)
		}
		return nil
	}
	err := s.tryPostGameSessionCharacterEvent(peer, "raid-entry-cost-inventory", identity.character, identity.generation, run)
	if err == nil {
		return
	}
	if errors.Is(err, eventloop.ErrQueueFull) {
		// The caller must not wait for another player's saturated queue. One
		// waiter per accepted entry-cost delta resumes as soon as capacity is
		// available; the event keeps the captured generation and is discarded by
		// the owner if that character has since been replaced.
		go func() {
			if !s.boundGameSessionCharacterCurrent(identity) || peer.loginRevoked.Load() {
				return
			}
			err := s.postGameSessionCharacterEvent(peer, "raid-entry-cost-inventory", identity.character, identity.generation, run)
			if err != nil && !isClosedGameSessionEventError(err) {
				s.logGameEvent(peer, "game-raid-entry-cost-inventory-refresh-deferred", "raid_key", raidKey, "character_id", identity.character, "error", err)
			}
		}()
		return
	}
	s.logGameEvent(peer, "game-raid-entry-cost-inventory-refresh-deferred", "raid_key", raidKey, "character_id", identity.character, "error", err)
}
