package characters

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/pvf"
	"path/filepath"
	"testing"
)

func TestInitialSkillsSurviveReconnectAndRejectDifferentSource(t *testing.T) {
	ctx := context.Background()
	path := filepath.Join(t.TempDir(), "roles.db")
	s, e := Open(path)
	if e != nil {
		t.Fatal(e)
	}
	r, e := s.Create(ctx, "StarterTest", 16, make([]byte, 12))
	if e != nil {
		t.Fatal(e)
	}
	c := catalog.Starter{Source: pvf.ArchiveSnapshot{Checksum: "source-one"}, Professions: []catalog.Profession{{ID: 16, Skills: []catalog.Skill{{ID: 3, Level: 1, Condition: 1}}, Attributes: map[string]float32{"[hp max]": 490}}}}
	first, e := s.EnsureInitial(ctx, r, c)
	if e != nil {
		t.Fatal(e)
	}
	s.Close()
	s, e = Open(path)
	if e != nil {
		t.Fatal(e)
	}
	defer s.Close()
	c.Professions[0].Skills[0].Level = 9
	restored, e := s.EnsureInitial(ctx, r, c)
	if e != nil {
		t.Fatal(e)
	}
	if restored.Skills[0].Level != first.Skills[0].Level || restored.Skills[0].Level != 1 {
		t.Fatal("re-entry reset stored skills")
	}
	c.Source.Checksum = "different-source"
	if _, e = s.EnsureInitial(ctx, r, c); e == nil {
		t.Fatal("cross-version state accepted")
	}
}

func TestApplySourcePresetBackfillsReachedGrowthGrantsWithoutDuplicating(t *testing.T) {
	c := catalog.Starter{Professions: []catalog.Profession{{
		ID:     16,
		Skills: []catalog.Skill{{ID: 3, Level: 1, Condition: 1}},
		Branches: []catalog.InitialBranch{
			{Index: 0},
			{Index: 1, Skills: []catalog.Skill{
				{ID: 36, Level: 1, Condition: 1},
				{ID: 37, Level: 1, Condition: 1},
				{ID: 79, Level: 1, Condition: 15},
			}},
		},
	}}}
	options := []byte{0, 0, 0, 0, 255, 0, 1, 0, 0, 0, 0, 0}
	role := Role{Profession: 16, Growth: 1, Level: 1, Options: options}
	// Simulate a save written by the old under-granting rule: it already has
	// the base skill and a player-learned skill, but no recorded preset grant.
	state := InitialState{Profession: 16, Preset: 1, PresetApplied: true, Skills: []catalog.Skill{{ID: 3, Level: 1, Condition: 1}, {ID: 77, Level: 2, Condition: 1}}}
	if err := applySourcePreset(&state, role, c); err != nil {
		t.Fatal(err)
	}
	if len(state.Skills) != 4 || len(state.PresetSkillIDs) != 2 {
		t.Fatalf("backfill skills=%+v preset=%v", state.Skills, state.PresetSkillIDs)
	}
	got := map[uint16]byte{}
	for _, skill := range state.Skills {
		got[skill.ID] = skill.Level
	}
	for _, id := range []uint16{3, 36, 37} {
		if got[id] != 1 {
			t.Fatalf("missing source grant %d: %+v", id, state.Skills)
		}
	}
	if got[77] != 2 || got[79] != 0 {
		t.Fatalf("learned skill lost or future-level grant added: %+v", state.Skills)
	}
	// Reloading the migrated state must not duplicate grants or erase the
	// player's existing learned skill.
	if err := applySourcePreset(&state, role, c); err != nil {
		t.Fatal(err)
	}
	if len(state.Skills) != 4 || len(state.PresetSkillIDs) != 2 {
		t.Fatalf("second load duplicated grants: skills=%+v preset=%v", state.Skills, state.PresetSkillIDs)
	}
	// Once the character reaches the source condition, the same growth block
	// grants the additional skill without rewriting prior learned levels.
	role.Level = 15
	if err := applySourcePreset(&state, role, c); err != nil {
		t.Fatal(err)
	}
	if len(state.Skills) != 5 || len(state.PresetSkillIDs) != 3 {
		t.Fatalf("level-up grant missing or duplicated: skills=%+v preset=%v", state.Skills, state.PresetSkillIDs)
	}
}
