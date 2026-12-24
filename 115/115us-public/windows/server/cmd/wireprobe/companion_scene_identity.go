package main

import (
	"dfolan/internal/database"
	"fmt"
)

// companionSceneRole projects an owned roster role into the owner's tag
// container. The owner is copied from the live actor by NOTI1382, while other
// roles come from storage. If that actor now occupies a companion's roster ID,
// use the owner's vacated roster ID for that companion. This is a permutation
// of the two IDs, not a new global actor allocation. Account slot indices and
// durable character IDs stay unchanged; the projected copy must not be saved.
func companionSceneRole(owner, companion database.Character, actor uint16) (database.Character, error) {
	valid := func(id uint16) bool { return id != 0 && id != 65535 }
	if owner.ID == 0 || owner.AccountID == 0 || companion.ID == 0 ||
		companion.AccountID != owner.AccountID || companion.ID == owner.ID ||
		!valid(actor) || !valid(owner.WireID) || !valid(companion.WireID) || companion.WireID == owner.WireID {
		return database.Character{}, fmt.Errorf("同伴场景投影身份不符：owner=%d actor=%d owner_roster=%d companion=%d companion_roster=%d", owner.ID, actor, owner.WireID, companion.ID, companion.WireID)
	}
	if companion.WireID == actor {
		companion.WireID = owner.WireID
	}
	return companion, nil
}
