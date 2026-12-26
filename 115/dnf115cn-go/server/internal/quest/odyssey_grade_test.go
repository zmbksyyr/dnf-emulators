package quest

import (
	"dnflocal/internal/characters"
	"testing"
)

// n_quest 23116/23118/23119/23121 declare grade [arad odyssey] with job
// [all], so the grade alone cannot separate odyssey content from ordinary
// characters: the character mode has to gate it.
func TestOdysseyGradeFollowsCharacterMode(t *testing.T) {
	if supportedQuestGrade("[arad odyssey]", characters.CharacterModeOrdinary) {
		t.Fatal("ordinary character was offered an odyssey-grade quest")
	}
	if !supportedQuestGrade("[arad odyssey]", characters.CharacterModeOdyssey) {
		t.Fatal("odyssey character was denied its own grade")
	}
	if !supportedQuestGrade(" [ARAD ODYSSEY] ", characters.CharacterModeOdyssey) {
		t.Fatal("grade normalisation regressed")
	}
}

// Every grade the build already delivered keeps its previous answer.
func TestOtherGradesIgnoreCharacterMode(t *testing.T) {
	for _, grade := range []string{"[normal]", "[side]", "[sub]", "[epic]", "[guide]", "[daily]", "[special daily]", ""} {
		if !supportedQuestGrade(grade, characters.CharacterModeOrdinary) || !supportedQuestGrade(grade, characters.CharacterModeOdyssey) {
			t.Fatalf("grade %q became mode dependent", grade)
		}
	}
	if supportedQuestGrade("[unknown grade]", characters.CharacterModeOdyssey) {
		t.Fatal("unmodelled grade became supported")
	}
}
