package dnfbridge

import "time"

// A leader can skip the remaining break. A local card animation finishing, or
// PhaseCompleted alone, cannot replace settlement for the other groups. Keep
// the existing clock-marked stall exception without duplicating phase setup.
func (s *Service) beginManualCurrentRaidNextPhaseLocked(state *runtimeRaidState, now time.Time) (bool, error) {
	return s.beginCurrentRaidNextPhaseLocked(state, now, true)
}
