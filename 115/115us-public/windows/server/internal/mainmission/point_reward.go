package mainmission

import (
	"bytes"
	"encoding/json"
	"fmt"
)

// PointRewardState stores the selected native reward row and claim flags in
// source group order. It is optional in older progress records. Missing state
// is not silently initialized by a claim, which could duplicate prior rewards.
type PointRewardState struct {
	RewardID int32  `json:"reward_id"`
	Claimed  []bool `json:"claimed"`
}

func (t Track) PointReward(id int32) (PointReward, bool) {
	for _, reward := range t.PointRewards {
		if reward.ID == id {
			return reward, true
		}
	}
	return PointReward{}, false
}

// ResolvePointReward requires one eligible row. Source order is not a fallback
// selection policy if multiple rows match. Call only during verified assignment.
func (t Track) ResolvePointReward(facts Facts) (PointRewardState, error) {
	if facts.Level < t.MinimumLevel {
		return PointRewardState{}, fmt.Errorf("main mission level requirement")
	}
	var selected *PointRewardState
	for _, reward := range t.PointRewards {
		eligible, err := Eligible(reward.Appearance, facts)
		if err != nil {
			return PointRewardState{}, err
		}
		if !eligible {
			continue
		}
		if selected != nil {
			return PointRewardState{}, fmt.Errorf("ambiguous main mission point reward")
		}
		selected = &PointRewardState{RewardID: reward.ID, Claimed: make([]bool, len(reward.Groups))}
	}
	if selected == nil {
		return PointRewardState{}, fmt.Errorf("no eligible main mission point reward")
	}
	return *selected, nil
}

func (s PointRewardState) Validate(track Track, points int32) error {
	r, ok := track.PointReward(s.RewardID)
	if !ok || len(r.Groups) == 0 || len(s.Claimed) != len(r.Groups) {
		return fmt.Errorf("point reward does not match source groups")
	}
	if points < 0 || points > track.MaxPoints {
		return fmt.Errorf("invalid accumulated points")
	}
	for i, claimed := range s.Claimed {
		if claimed && points < r.Groups[i].Points {
			return fmt.Errorf("claimed point reward below threshold")
		}
	}
	return nil
}

// ClaimPoints returns an isolated snapshot and reward intent. The caller must
// grant items and save this snapshot atomically, after loading current state
// under the same transaction. No client-supplied points or reward IDs are used.
func (p Progress) ClaimPoints(source string, track Track, group int) (Progress, []Reward, error) {
	if err := p.Validate(source, track); err != nil {
		return p, nil, err
	}
	if p.PointReward == nil {
		return p, nil, fmt.Errorf("point reward assignment is missing")
	}
	if group < 0 || group >= len(p.PointReward.Claimed) {
		return p, nil, fmt.Errorf("point reward group out of range")
	}
	if p.PointReward.Claimed[group] {
		return p, nil, nil
	}
	r, _ := track.PointReward(p.PointReward.RewardID)
	if p.Points < r.Groups[group].Points {
		return p, nil, fmt.Errorf("insufficient accumulated points")
	}
	next := *p.PointReward
	next.Claimed = append([]bool(nil), next.Claimed...)
	next.Claimed[group] = true
	p.PointReward = &next
	return p, append([]Reward(nil), r.Groups[group].Items...), nil
}

func validatePointRewardJSON(raw json.RawMessage) error {
	var fields map[string]json.RawMessage
	if err := json.Unmarshal(raw, &fields); err != nil || fields == nil {
		return fmt.Errorf("invalid saved point reward")
	}
	id, ok := fields["reward_id"]
	var n int32
	if !ok || bytes.Equal(bytes.TrimSpace(id), []byte("null")) || json.Unmarshal(id, &n) != nil {
		return fmt.Errorf("invalid saved point reward ID")
	}
	var flags []json.RawMessage
	if err := json.Unmarshal(fields["claimed"], &flags); err != nil || len(flags) == 0 {
		return fmt.Errorf("missing point reward claim flags")
	}
	for _, rawFlag := range flags {
		flag := bytes.TrimSpace(rawFlag)
		if !bytes.Equal(flag, []byte("true")) && !bytes.Equal(flag, []byte("false")) {
			return fmt.Errorf("invalid point reward claim flag")
		}
	}
	return nil
}
