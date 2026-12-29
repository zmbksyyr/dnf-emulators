package tutorial

// StartAfterResult restores the same verified NOTI27 context used by gate
// entry before NOTI28/29. Exact55 14575a707 resets dungeon state through
// 1470e1320, then 14575a722 changes module state through145e65c50.
// This is a candidate for the observed leftover result UI, not visual proof.
func (s *Session) StartAfterResult() ([]Packet, error) {
	packets, e := s.Start()
	if e != nil {
		return nil, e
	}
	return append([]Packet{{"next_dungeon_preparation", 0, 27, make([]byte, 45)}}, packets...), nil
}
