package catalog

import "testing"

func TestCurrentPVFBackStepCutterUsesSelectedGrowthMaximum(t *testing.T) {
	starter, err := LoadStarter("../../../data/catalog/starter.json", "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07")
	if err != nil {
		t.Fatal(err)
	}
	profession, err := starter.Profession(0)
	if err != nil {
		t.Fatal(err)
	}
	levels := map[uint16]byte{}
	cost, err := profession.SkillLearningCost(49, 0, 1, 0, 15, 1, levels)
	if err != nil || cost != 10 {
		t.Fatalf("growth1 BackStepCutter cost=%d err=%v", cost, err)
	}
	if _, err = profession.SkillLearningCost(49, 0, 1, 0, 15, 0, levels); err == nil {
		t.Fatal("growth0 incorrectly accepted growth1-only BackStepCutter")
	}
}
