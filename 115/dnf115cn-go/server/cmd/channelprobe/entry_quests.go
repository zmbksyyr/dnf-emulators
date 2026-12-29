package main

import "dnflocal/internal/gamewire"

// shouldRestoreEntryQuests decides whether the town-entry path must publish
// the persisted quest state (NOTI291/342/21) to the client.
//
// Legacy bodies keep their existing behaviour. A 565 character still in the
// first tutorial stays on the minimal bootstrap. Once its persisted birth
// stage is complete and it re-enters directly in town, the same refresh that
// already runs after the tutorial landing must restore its main quests.
func shouldRestoreEntryQuests(deferredBirthCount int, actorDetailEntryBody []byte, birthStage string) bool {
	if deferredBirthCount != 0 {
		return false
	}
	return !gamewire.IsEntry565ActorDetail(actorDetailEntryBody) || birthStage == "complete"
}
