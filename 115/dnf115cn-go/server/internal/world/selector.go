package world

import (
	"dnflocal/internal/catalog"
	"fmt"
)

// The captured selector cancel is bodyless CMD132. It returns through
// current AREA_USERS, rather than a fabricated command acknowledgement.
// Scope is the town-side selector; active dungeon exit has a different owner.
func (s *Session) ReturnFromSelector(request []byte) ([]Packet, error) {
	if len(request) != 0 || s.Role.ID <= 0 || s.Catalog == nil {
		return nil, fmt.Errorf("invalid selector return")
	}
	a, ok := s.Catalog.Areas[catalog.AreaKey(s.Position.Town, s.Position.Area)]
	if !ok || a.Kind != "[dungeon gate]" {
		return nil, fmt.Errorf("selector origin is not a source dungeon gate")
	}
	if e := s.Validate(s.Position); e != nil {
		return nil, e
	}
	// Refresh the owned actor position as well as the scene, just as the
	// current town portal path does. A scene list alone can keep a stale
	// actor coordinate and immediately reopen the selector.
	return s.Placement(), nil
}
