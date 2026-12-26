package main

import (
	"context"
	"dnflocal/internal/characters"
	"dnflocal/internal/tutorial"
	"fmt"
)

// finishTutorialReturn persists a normal first-tutorial completion reported
// through CMD42. Some professions (for example Gunner) send this return after
// a scripted introduction without the server-side combat completion marker
// ever being set. The shared persistence rule must therefore depend on the
// active first-tutorial return, not on one class's kill sequence. Ordinary
// story dungeons (Normal=true) never use this path.
func finishTutorialReturn(ctx context.Context, store *characters.Store, source string, s *tutorial.Session) (characters.Position, error) {
	if store == nil || s == nil || !s.Active || s.Normal || s.Role == 0 {
		return characters.Position{}, fmt.Errorf("not an active first-tutorial return")
	}
	route := s.Route
	position := characters.Position{Town: route.Town, Area: route.Area, X: route.X, Y: route.Y}
	if err := store.FinishTutorial(ctx, s.Role, source, position); err != nil {
		return characters.Position{}, err
	}
	s.Active = false
	s.Graduated = true
	return position, nil
}
