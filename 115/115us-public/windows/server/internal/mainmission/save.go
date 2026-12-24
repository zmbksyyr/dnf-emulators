package mainmission

import (
	"bytes"
	"encoding/json"
	"fmt"
)

// Progress is a namespaced save record. The caller supplies the verified
// daily/weekly period and selected slots; this layer never invents a reset
// calendar or replacement selection policy. No database migration is required.
type Progress struct {
	Version     int               `json:"version"`
	Source      string            `json:"source"`
	Period      string            `json:"period"`
	Points      int32             `json:"points"`
	Slots       [4]Slot           `json:"slots"`
	PointReward *PointRewardState `json:"point_reward,omitempty"`
}

func (p Progress) Validate(source string, track Track) error {
	if p.Version != 1 || p.Source == "" || p.Source != source || p.Period == "" {
		return fmt.Errorf("incompatible main mission save")
	}
	if p.Points < 0 || p.Points > track.MaxPoints {
		return fmt.Errorf("invalid saved mission points")
	}
	if p.PointReward != nil {
		if err := p.PointReward.Validate(track, p.Points); err != nil {
			return err
		}
	}
	seen := map[int32]bool{}
	for _, s := range p.Slots {
		if s.MissionID == -1 {
			if s.Claimed || s.Counters != ([8]int32{}) {
				return fmt.Errorf("nonempty unassigned mission slot")
			}
			continue
		}
		m, ok := track.Mission(s.MissionID)
		if !ok {
			return fmt.Errorf("saved mission %d is missing from source", s.MissionID)
		}
		if seen[m.ID] {
			return fmt.Errorf("duplicate saved mission %d", m.ID)
		}
		seen[m.ID] = true
		if err := s.Validate(m); err != nil {
			return err
		}
	}
	return nil
}

// Advance and Claim return values, so failed transactions can discard them
// without mutating a shared session snapshot. Persist them under a server event
// identity; these functions alone do not provide transaction/replay guarantees.
func (p Progress) Advance(source string, track Track, slot, condition int, amount int32) (Progress, error) {
	if err := p.Validate(source, track); err != nil {
		return p, err
	}
	if slot < 0 || slot >= len(p.Slots) {
		return p, fmt.Errorf("mission slot out of range")
	}
	m, ok := track.Mission(p.Slots[slot].MissionID)
	if !ok {
		return p, fmt.Errorf("unassigned mission slot")
	}
	next, err := p.Slots[slot].Advance(m, condition, amount)
	if err != nil {
		return p, err
	}
	p.Slots[slot] = next
	return p, nil
}

func (p Progress) Claim(source string, track Track, slot int) (Progress, []Reward, error) {
	if err := p.Validate(source, track); err != nil {
		return p, nil, err
	}
	if slot < 0 || slot >= len(p.Slots) {
		return p, nil, fmt.Errorf("mission slot out of range")
	}
	m, ok := track.Mission(p.Slots[slot].MissionID)
	if !ok {
		return p, nil, fmt.Errorf("unassigned mission slot")
	}
	next, rewards, points, err := p.Slots[slot].Claim(m)
	if err != nil {
		return p, nil, err
	}
	if points > track.MaxPoints-p.Points {
		points = track.MaxPoints - p.Points
	}
	p.Points += points
	p.Slots[slot] = next
	return p, rewards, nil
}

// ReadProgress distinguishes absent records from corrupt/future records.
// Corrupt saves must never be converted into new claimable missions.
func ReadProgress(raw json.RawMessage, source string, track Track) (Progress, bool, error) {
	var p Progress
	if len(raw) == 0 {
		return p, false, nil
	}
	var fields map[string]json.RawMessage
	if err := json.Unmarshal(raw, &fields); err != nil || fields == nil {
		return p, true, fmt.Errorf("main mission save is not an object")
	}
	for _, key := range []string{"version", "source", "period", "points", "slots"} {
		if v, ok := fields[key]; !ok || string(v) == "null" {
			return p, true, fmt.Errorf("main mission save missing %s", key)
		}
	}
	// encoding/json accepts too few/many array elements into a fixed array.
	// Check cardinality first rather than silently padding/truncating a save.
	var slots []json.RawMessage
	if err := json.Unmarshal(fields["slots"], &slots); err != nil || len(slots) != 4 {
		return p, true, fmt.Errorf("main mission save requires four slots")
	}
	for _, rawSlot := range slots {
		var s map[string]json.RawMessage
		if err := json.Unmarshal(rawSlot, &s); err != nil || s == nil {
			return p, true, fmt.Errorf("invalid mission slot object")
		}
		for _, key := range []string{"mission_id", "counters", "claimed"} {
			if v, ok := s[key]; !ok || string(v) == "null" {
				return p, true, fmt.Errorf("mission slot missing %s", key)
			}
		}
		var counters []json.RawMessage
		if err := json.Unmarshal(s["counters"], &counters); err != nil || len(counters) != 8 {
			return p, true, fmt.Errorf("mission slot requires eight counters")
		}
		for _, counter := range counters {
			var n int32
			if bytes.Equal(bytes.TrimSpace(counter), []byte("null")) || json.Unmarshal(counter, &n) != nil {
				return p, true, fmt.Errorf("mission counter must be an integer")
			}
		}
	}
	if reward, ok := fields["point_reward"]; ok {
		if err := validatePointRewardJSON(reward); err != nil {
			return p, true, err
		}
	}
	if err := json.Unmarshal(raw, &p); err != nil {
		return p, true, err
	}
	return p, true, p.Validate(source, track)
}

// WriteProgress merges owned fields at both levels. Unknown top-level and slot
// fields from a compatible newer save survive; caller-owned JSON is unchanged.
func WriteProgress(previous json.RawMessage, p Progress, source string, track Track) (json.RawMessage, error) {
	if err := p.Validate(source, track); err != nil {
		return nil, err
	}
	var old Progress
	if len(previous) != 0 {
		var err error
		if old, _, err = ReadProgress(previous, source, track); err != nil {
			return nil, err
		}
	}
	fields := map[string]json.RawMessage{}
	if len(previous) > 0 {
		if err := json.Unmarshal(previous, &fields); err != nil {
			return nil, err
		}
	}
	// Unknown fields may own per-period or per-mission state. Copying them into
	// a new period/assignment would silently transfer old claims or counters;
	// dropping them would destroy newer data. Require an explicit migration.
	if len(previous) > 0 && old.Period != p.Period {
		return nil, fmt.Errorf("period change requires explicit main mission rollover")
	}
	var oldSlots []json.RawMessage
	if len(fields["slots"]) > 0 {
		if err := json.Unmarshal(fields["slots"], &oldSlots); err != nil {
			return nil, err
		}
	}
	encoded, err := json.Marshal(p)
	if err != nil {
		return nil, err
	}
	var known map[string]json.RawMessage
	if err = json.Unmarshal(encoded, &known); err != nil {
		return nil, err
	}
	mergedSlots := make([]json.RawMessage, 4)
	for i, slot := range p.Slots {
		slotFields := map[string]json.RawMessage{}
		if len(oldSlots) != 0 {
			if err = json.Unmarshal(oldSlots[i], &slotFields); err != nil {
				return nil, err
			}
			if old.Slots[i].MissionID != slot.MissionID && len(slotFields) > 3 {
				return nil, fmt.Errorf("mission replacement requires migration of unknown slot fields")
			}
		}
		raw, e := json.Marshal(slot)
		if e != nil {
			return nil, e
		}
		var slotKnown map[string]json.RawMessage
		if e = json.Unmarshal(raw, &slotKnown); e != nil {
			return nil, e
		}
		for key, value := range slotKnown {
			slotFields[key] = value
		}
		if mergedSlots[i], err = json.Marshal(slotFields); err != nil {
			return nil, err
		}
	}
	if raw, ok := fields["point_reward"]; ok {
		if p.PointReward == nil || old.PointReward.RewardID != p.PointReward.RewardID {
			return nil, fmt.Errorf("point reward reassignment requires explicit migration")
		}
		var rewardFields, rewardKnown map[string]json.RawMessage
		if err = json.Unmarshal(raw, &rewardFields); err != nil {
			return nil, err
		}
		if err = json.Unmarshal(known["point_reward"], &rewardKnown); err != nil {
			return nil, err
		}
		for key, value := range rewardKnown {
			rewardFields[key] = value
		}
		if known["point_reward"], err = json.Marshal(rewardFields); err != nil {
			return nil, err
		}
	}
	if known["slots"], err = json.Marshal(mergedSlots); err != nil {
		return nil, err
	}
	for key, value := range known {
		fields[key] = value
	}
	return json.Marshal(fields)
}
