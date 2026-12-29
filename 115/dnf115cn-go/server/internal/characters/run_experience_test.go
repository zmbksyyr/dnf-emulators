package characters

import (
	"context"
	"path/filepath"
	"testing"
)

func TestRunMonsterExperienceOnlyReportsCommittedMatchingDebits(t *testing.T) {
	ctx := context.Background()
	s, e := Open(filepath.Join(t.TempDir(), "xp.db"))
	if e != nil {
		t.Fatal(e)
	}
	defer s.Close()
	if e = s.OpenGameplay(ctx); e != nil {
		t.Fatal(e)
	}
	r, e := s.Create(ctx, "Summary", 0, make([]byte, 10))
	if e != nil {
		t.Fatal(e)
	}
	for key, n := range map[string]uint64{"death:run%_1:map:one": 11, "death:run%_1:map:two": 23, "death:runX11:map:three": 99, "dungeon-clear:run%_1": 200} {
		if _, _, e = s.AddExperience(ctx, r.ID, key, n, nil); e != nil {
			t.Fatal(e)
		}
	}
	n, e := s.RunMonsterExperience(ctx, r.ID, "run%_1")
	if e != nil || n != 34 {
		t.Fatal(n, e)
	}
	total, e := s.TotalExperience(ctx, r.ID)
	if e != nil || total != 333 {
		t.Fatal("summary mutated XP", total, e)
	}
}
