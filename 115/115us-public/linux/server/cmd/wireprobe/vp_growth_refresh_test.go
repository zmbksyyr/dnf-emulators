package main

import (
	"dfolan/internal/catalog"
	"dfolan/internal/character"
	"dfolan/internal/database"
	"dfolan/internal/testfixture"
	"encoding/binary"
	"encoding/json"
	"testing"
)

func TestAutomaticSkillVPRefreshWithoutGrantRows(t *testing.T) {
	c, err := catalog.LoadCharacters("../../configs/characters.skycastle-release.json")
	if err != nil {
		t.Fatal(err)
	}
	l, err := character.LoadLearningCatalog(testfixture.SkillCatalogPath(t, "next27"), c.Source.Checksum)
	if err != nil {
		t.Fatal(err)
	}
	p := c.Professions[0]
	p.AdvancementSkills, p.AwakeningSkills = nil, nil
	c.Professions[0] = p
	policy := &character.VariationGrowthPolicy{UnlockLevel: 1, FullLevel: 100, InitialPoints: 1, FinalPoints: 5}
	s := &character.Service{Catalog: c, Learning: l, Rules: character.Rules{VariationGrowth: policy}}
	for _, sample := range []struct {
		level  byte
		points uint16
	}{{1, 1}, {26, 2}, {51, 3}, {76, 4}, {100, 5}} {
		raw, _ := json.Marshal(character.State{Level: sample.level, SourcePath: p.Path, SourceSHA256: p.RawSHA256})
		w := worldSession{characters: s, role: database.Character{Profession: 0, ConfigVersion: c.Source.SaveIdentity(), State: raw}}
		plan, err := w.automaticSkillRefresh()
		if err != nil || len(plan) != 1 {
			t.Fatalf("level %d: plan=%v err=%v", sample.level, plan, err)
		}
		// This notification must be the independent VP restoration, even when
		// the profession has no ordinary automatic skill grants to resend.
		if plan[0].Name != "level_vp_growth_updated" || plan[0].Kind != 1 || plan[0].ID != 29 {
			t.Fatalf("unexpected notification: %+v", plan[0])
		}
		var saved character.State
		if err = json.Unmarshal(w.role.State, &saved); err != nil || saved.Awakening != 0 {
			t.Fatal("refresh changed awakening", err)
		}
		frame, err := s.VariationRestore(w.role)
		if err != nil || len(frame) < 6 || binary.LittleEndian.Uint16(frame[4:6]) != sample.points {
			t.Fatalf("level %d balance: %x %v", sample.level, frame, err)
		}
	}
}
