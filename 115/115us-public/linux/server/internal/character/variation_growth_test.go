package character

import (
	"context"
	"dfolan/internal/game/protocol"
	"encoding/binary"
	"encoding/json"
	"strings"
	"testing"
)

func ownerVPGrowth() *VariationGrowthPolicy {
	return &VariationGrowthPolicy{UnlockLevel: 1, FullLevel: 100, InitialPoints: 1, FinalPoints: 5}
}

func TestVariationGrowthBoundariesAndPolicySource(t *testing.T) {
	p := ownerVPGrowth()
	if err := p.Validate(); err != nil {
		t.Fatal(err)
	}
	for level := 1; level <= 115; level++ {
		want := uint16(1 + (level-1)*4/99)
		if want > 5 {
			want = 5
		}
		st := State{Level: byte(level)}
		if got := p.total(&st); got != want {
			t.Fatalf("level%d got%d want%d", level, got, want)
		}
	}
	custom := &VariationGrowthPolicy{UnlockLevel: 10, FullLevel: 50, InitialPoints: 1, FinalPoints: 3}
	for _, v := range []struct {
		level byte
		want  uint16
	}{{9, 0}, {10, 1}, {29, 1}, {30, 2}, {49, 2}, {50, 3}} {
		if got := custom.total(&State{Level: v.level}); got != v.want {
			t.Fatalf("changed policy level%d=%d", v.level, got)
		}
	}
	if p.total(&State{Level: 1, Awakening: 3}) != 5 {
		t.Fatal("existing third awakening lost final pool")
	}
	bad := *p
	bad.FinalPoints = 6
	if bad.Validate() == nil {
		t.Fatal("accepted beyond wire capacity")
	}
}

func TestVariationGrowthBalancesResetAndBudget(t *testing.T) {
	s := &Service{Rules: Rules{VariationGrowth: ownerVPGrowth()}}
	st := State{Level: 51, SkillTreeType: 2}
	st.SkillVariations[0].Options = []protocol.SkillVariation{{ID: 1, Choice: 1}}
	st.SkillVariations[1].Options = []protocol.SkillVariation{{ID: 2, Choice: 1}, {ID: 3, Choice: 2}}
	s.syncVariationGrowth(&st)
	if st.TechniquePoints != [2]uint16{2, 1} || st.Awakening != 0 {
		t.Fatalf("balance/awakening: %+v", st)
	}
	if err := s.applySkillReset(context.Background(), Character{}, &st, 1, ResetEvolve); err != nil {
		t.Fatal(err)
	}
	if st.TechniquePoints != [2]uint16{2, 3} || activeEvolutions(st.SkillVariations[0].Options) != 1 {
		t.Fatal("reset altered other page or gave five points early")
	}
	st.SkillTreeType = 0
	st.TechniquePoints[1] = 17
	s.syncVariationGrowth(&st)
	if st.TechniquePoints[1] != 17 {
		t.Fatal("locked second page changed")
	}
	low := State{Level: 1}
	req := protocol.SkillPurchase{Options: []protocol.SkillVariation{{ID: 1, Choice: 1}, {ID: 2, Choice: 2}}}
	if err := s.applyVariations(0, &low, nil, req); err == nil || !strings.Contains(err.Error(), "earned VP budget") {
		t.Fatalf("over-allocation not refused: %v", err)
	}
	if activeEvolutions(low.SkillVariations[0].Options) != 0 {
		t.Fatal("rejected allocation mutated save")
	}
}

func TestVariationGrowthLevelOneRestoreWireAndAwakeningNoDoubleGrant(t *testing.T) {
	s := &Service{Rules: Rules{VariationGrowth: ownerVPGrowth()}}
	raw, _ := json.Marshal(State{Level: 1})
	frame, err := s.VariationRestore(Character{State: raw})
	if err != nil {
		t.Fatal(err)
	}
	if len(frame) < 35 || binary.LittleEndian.Uint16(frame[4:6]) != 1 || binary.LittleEndian.Uint32(frame[31:35]) != 1 {
		t.Fatalf("level1 budget was not serialized independently of five slots: %x", frame)
	}
	legacy := &Service{}
	frame, err = legacy.VariationRestore(Character{State: raw})
	if err != nil || frame != nil {
		t.Fatal("legacy below-awakening behavior changed")
	}
	fixture, c := loadAwakeningGrantFixture(t)
	fixture.Rules.VariationGrowth = ownerVPGrowth()
	job, adv, prof := findThirdAwakeningSample(t, c)
	st := State{Level: 100, Advancement: adv, Awakening: 2, SourcePath: prof.Path, SourceSHA256: prof.RawSHA256, SkillTreeType: 1}
	st.SkillVariations[0].Options = []protocol.SkillVariation{{ID: 1, Choice: 1}, {ID: 2, Choice: 2}}
	st.SkillVariations[1].Options = []protocol.SkillVariation{{ID: 3, Choice: 1}}
	fixture.syncVariationGrowth(&st)
	raw, _ = json.Marshal(st)
	out, err := fixture.ApplyAwakening(Character{Profession: job, ConfigVersion: c.Source.SaveIdentity(), State: raw}, 3)
	if err != nil {
		t.Fatal(err)
	}
	var got State
	if err = json.Unmarshal(out, &got); err != nil {
		t.Fatal(err)
	}
	if got.TechniquePoints != [2]uint16{3, 4} || activeEvolutions(got.SkillVariations[0].Options) != 2 || got.Awakening != 3 {
		t.Fatal("awakening duplicated points or erased choices")
	}
}
