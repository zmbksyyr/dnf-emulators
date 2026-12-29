package characters

import (
	"context"
	"database/sql"
	"dnflocal/internal/catalog"
	"encoding/json"
	"fmt"
)

type InitialState struct {
	Learned        [2][]LearnedSkill  `json:"-"`
	RemainingSP    [2]uint16          `json:"-"`
	Source         string             `json:"source"`
	Profession     byte               `json:"profession"`
	Attributes     map[string]float32 `json:"attributes"`
	Skills         []catalog.Skill    `json:"skills"`
	BirthStage     string             `json:"birth_stage"`
	PresetApplied  bool               `json:"preset_applied,omitempty"`
	Preset         byte               `json:"preset,omitempty"`
	PresetSkillIDs []uint16           `json:"preset_skill_ids,omitempty"`
}

// EnsureInitial seeds existing stage-one characters once. Re-entry restores
// persisted skills; a reconnect must never grant again or reset later changes.
func (s *Store) EnsureInitial(ctx context.Context, r Role, c catalog.Starter) (InitialState, error) {
	var state InitialState
	if _, e := s.db.ExecContext(ctx, `CREATE TABLE IF NOT EXISTS character_initial_state(character_id INTEGER PRIMARY KEY REFERENCES characters(id),source_sha256 TEXT NOT NULL,state_json TEXT NOT NULL)`); e != nil {
		return state, e
	}
	tx, e := s.db.BeginTx(ctx, nil)
	if e != nil {
		return state, e
	}
	defer tx.Rollback()
	var raw []byte
	e = tx.QueryRowContext(ctx, "SELECT state_json FROM character_initial_state WHERE character_id=?", r.ID).Scan(&raw)
	if e == nil {
		if e = json.Unmarshal(raw, &state); e != nil {
			return state, e
		}
		if state.Source != c.Source.Checksum || state.Profession != r.Profession {
			return state, fmt.Errorf("persisted initial state source mismatch")
		}
		before := string(raw)
		if e = applySourcePreset(&state, r, c); e != nil {
			return state, e
		}
		raw, e = json.Marshal(state)
		if e != nil {
			return state, e
		}
		if string(raw) != before {
			if _, e = tx.ExecContext(ctx, "UPDATE character_initial_state SET state_json=? WHERE character_id=?", string(raw), r.ID); e != nil {
				return state, e
			}
		}
		return state, tx.Commit()
	}
	if e != sql.ErrNoRows {
		return state, e
	}
	p, e := c.Profession(r.Profession)
	if e != nil {
		return state, e
	}
	if r.Level != 1 {
		return state, fmt.Errorf("refuse to seed a progressed character as new")
	}
	attributes := make(map[string]float32, len(p.Attributes))
	for k, v := range p.Attributes {
		attributes[k] = v
	}
	state = InitialState{Source: c.Source.Checksum, Profession: r.Profession, Attributes: attributes, Skills: append([]catalog.Skill(nil), p.Skills...), BirthStage: "pending"}
	if e = applySourcePreset(&state, r, c); e != nil {
		return state, e
	}
	raw, e = json.Marshal(state)
	if e != nil {
		return state, e
	}
	if _, e = tx.ExecContext(ctx, "INSERT INTO character_initial_state(character_id,source_sha256,state_json) VALUES(?,?,?)", r.ID, state.Source, string(raw)); e != nil {
		return state, e
	}
	return state, tx.Commit()
}

func applySourcePreset(s *InitialState, r Role, c catalog.Starter) error {
	p, e := c.Profession(r.Profession)
	if e != nil {
		return e
	}
	preset, e := p.CreationPreset(r.Options, r.Level)
	if e != nil {
		return e
	}
	base := map[uint16]bool{}
	for _, skill := range p.Skills {
		base[skill.ID] = true
	}
	oldPreset := map[uint16]bool{}
	for _, id := range s.PresetSkillIDs {
		oldPreset[id] = true
	}
	kept := s.Skills[:0]
	seen := map[uint16]bool{}
	for _, skill := range s.Skills {
		if oldPreset[skill.ID] && !base[skill.ID] {
			continue
		}
		kept = append(kept, skill)
		seen[skill.ID] = true
	}
	s.Skills = kept
	s.PresetSkillIDs = nil
	for _, skill := range preset.Skills {
		s.PresetSkillIDs = append(s.PresetSkillIDs, skill.ID)
		if !seen[skill.ID] {
			s.Skills = append(s.Skills, skill)
			seen[skill.ID] = true
		}
	}
	s.Preset, s.PresetApplied = preset.Index, true
	return nil
}
