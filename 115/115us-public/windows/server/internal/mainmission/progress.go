package mainmission

import "fmt"

// Facts come from persisted server state, never from CMD1982's opaque prefix.
// Unknown appearance predicates fail closed instead of broadening eligibility.
type Facts struct {
	Level, AccountMaximumFame int32
	Guild                     bool
}

func Eligible(fields []Field, facts Facts) (bool, error) {
	for _, f := range fields {
		if len(f.Children) != 0 {
			return false, fmt.Errorf("nested appearance predicate %q", f.Name)
		}
		if f.Name == "join guild" {
			if len(f.Values) != 1 {
				return false, fmt.Errorf("invalid guild predicate")
			}
			n, e := tokenInt(f.Values[0])
			if e != nil {
				return false, e
			}
			if n != 0 && n != 1 {
				return false, fmt.Errorf("invalid guild predicate value")
			}
			if facts.Guild != (n == 1) {
				return false, nil
			}
			continue
		}
		var actual int32
		switch f.Name {
		case "level":
			actual = facts.Level
		case "account maximun fame":
			actual = facts.AccountMaximumFame // native spelling
		default:
			return false, fmt.Errorf("unsupported appearance predicate %q", f.Name)
		}
		if len(f.Values) != 2 {
			return false, fmt.Errorf("invalid comparison predicate %q", f.Name)
		}
		op, e := tokenText(f.Values[0])
		if e != nil {
			return false, e
		}
		n, e := tokenInt(f.Values[1])
		if e != nil {
			return false, e
		}
		var yes bool
		switch op {
		case ">=":
			yes = actual >= n
		case ">":
			yes = actual > n
		case "<=":
			yes = actual <= n
		case "<":
			yes = actual < n
		case "==":
			yes = actual == n
		case "!=":
			yes = actual != n
		default:
			return false, fmt.Errorf("unsupported comparison %q", op)
		}
		if !yes {
			return false, nil
		}
	}
	return true, nil
}

// Resolve follows the source's Base -> Replacement relationship. It does not
// select initial/random slots: that separate native policy is not yet proven.
func (t Track) Resolve(id int32, facts Facts) (Mission, error) {
	if facts.Level < t.MinimumLevel {
		return Mission{}, fmt.Errorf("main mission level requirement")
	}
	m, ok := t.Mission(id)
	if !ok {
		return Mission{}, fmt.Errorf("unknown mission %d", id)
	}
	yes, err := Eligible(m.Appearance, facts)
	if err != nil {
		return Mission{}, err
	}
	if yes {
		return m, nil
	}
	if m.Kind == "Base" && m.Replacement >= 0 {
		r, ok := t.Mission(m.Replacement)
		if !ok || r.Kind != "Replacement" {
			return Mission{}, fmt.Errorf("invalid replacement %d", m.Replacement)
		}
		yes, err = Eligible(r.Appearance, facts)
		if err != nil {
			return Mission{}, err
		}
		if yes {
			return r, nil
		}
	}
	return Mission{}, fmt.Errorf("mission %d is not eligible", id)
}

// Slot uses the eight native progress counters. The extra native fields at
// +40/+44 are intentionally not inferred from mission category names.
type Slot struct {
	MissionID int32    `json:"mission_id"`
	Counters  [8]int32 `json:"counters"`
	Claimed   bool     `json:"claimed"`
}

func (s Slot) Validate(m Mission) error {
	if s.MissionID != m.ID || len(m.Conditions) == 0 || len(m.Conditions) > len(s.Counters) {
		return fmt.Errorf("slot/mission mismatch")
	}
	for i, value := range s.Counters {
		if value < 0 {
			return fmt.Errorf("negative mission counter")
		}
		if i >= len(m.Conditions) {
			if value != 0 {
				return fmt.Errorf("nonzero unused counter")
			}
			continue
		}
		if m.Conditions[i].Target < 1 || value > m.Conditions[i].Target {
			return fmt.Errorf("mission counter exceeds source target")
		}
	}
	if s.Claimed && !s.Complete(m) {
		return fmt.Errorf("claimed incomplete mission")
	}
	return nil
}

// Complete uses equality, as the native client does (0x1427F2980). Advances
// saturate at source targets, so a counter can never overshoot the UI target.
func (s Slot) Complete(m Mission) bool {
	if s.MissionID != m.ID || len(m.Conditions) == 0 || len(m.Conditions) > len(s.Counters) {
		return false
	}
	for i, c := range m.Conditions {
		if c.Target <= 0 || s.Counters[i] != c.Target {
			return false
		}
	}
	return true
}

// Advance must run in the same replay-protected transaction as the verified
// server event. Matching the dungeon/monster/other arguments belongs to the
// event adapter; client counters are never accepted as server evidence.
func (s Slot) Advance(m Mission, condition int, amount int32) (Slot, error) {
	if err := s.Validate(m); err != nil {
		return s, err
	}
	if condition < 0 || condition >= len(m.Conditions) || amount <= 0 {
		return s, fmt.Errorf("invalid mission advance")
	}
	if s.Claimed {
		return s, nil
	}
	remaining := m.Conditions[condition].Target - s.Counters[condition]
	if amount > remaining {
		amount = remaining
	}
	s.Counters[condition] += amount
	return s, nil
}

// Claim returns a reward intent exactly once for a persisted slot. Reward
// delivery and saving the returned slot must be one storage transaction.
func (s Slot) Claim(m Mission) (Slot, []Reward, int32, error) {
	if err := s.Validate(m); err != nil {
		return s, nil, 0, err
	}
	if s.Claimed {
		return s, nil, 0, nil
	}
	if !s.Complete(m) {
		return s, nil, 0, fmt.Errorf("mission is incomplete")
	}
	s.Claimed = true
	return s, append([]Reward(nil), m.Rewards...), m.Points, nil
}
