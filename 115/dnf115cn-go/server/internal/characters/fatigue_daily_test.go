package characters

import (
	"context"
	"fmt"
	"path/filepath"
	"testing"
	"time"
)

func TestDailyFatigueMigrationBoundaryAndClockRollback(t *testing.T) {
	ctx := context.Background()
	s, e := Open(filepath.Join(t.TempDir(), "daily.db"), Policy{InitialFatigue: 156})
	if e != nil {
		t.Fatal(e)
	}
	defer s.Close()
	r, e := s.Create(ctx, "Calendar", 0, make([]byte, 10))
	if e != nil {
		t.Fatal(e)
	}
	p := &FatigueResetPolicy{Hour: 6, UTCOffsetMinutes: 480}
	before := time.Date(2026, 9, 18, 21, 59, 0, 0, time.UTC)
	after := before.Add(time.Minute)
	for j, at := range []time.Time{before.Add(-24 * time.Hour), before} {
		if _, _, _, e = s.SpendFatigue(ctx, r.ID, fmt.Sprintf("fatigue:game-%d-normal-%d:room%d", at.UnixNano(), at.UnixNano(), j), 3); e != nil {
			t.Fatal(e)
		}
	}
	s.policy.DailyFatigueReset = p
	check := func(at time.Time, want uint16) {
		t.Helper()
		if e = s.RefreshDailyFatigue(ctx, at); e != nil {
			t.Fatal(e)
		}
		got, limit, e := s.FatigueState(ctx, r.ID)
		if e != nil || got != want || limit != 156 {
			t.Fatalf("got %d/%d err %v want %d", got, limit, e, want)
		}
	}
	check(before, 3)
	check(before, 3)
	check(after, 0)
	if _, e = s.db.Exec(`UPDATE characters SET fatigue_used=2 WHERE id=?`, r.ID); e != nil {
		t.Fatal(e)
	}
	check(after, 2)
	check(before, 2)
	check(after, 2)
	check(after.Add(72*time.Hour), 0)
}
func TestDailyFatiguePreservesUndatedLegacy(t *testing.T) {
	s, e := Open(filepath.Join(t.TempDir(), "daily.db"), Policy{InitialFatigue: 156})
	if e != nil {
		t.Fatal(e)
	}
	defer s.Close()
	ctx := context.Background()
	r, e := s.Create(ctx, "Legacy", 0, make([]byte, 10))
	if e != nil {
		t.Fatal(e)
	}
	if _, _, _, e = s.SpendFatigue(ctx, r.ID, "legacy-room", 7); e != nil {
		t.Fatal(e)
	}
	s.policy.DailyFatigueReset = &FatigueResetPolicy{Hour: 6, UTCOffsetMinutes: 480}
	if e = s.RefreshDailyFatigue(ctx, time.Now()); e != nil {
		t.Fatal(e)
	}
	used, _, _ := s.FatigueState(ctx, r.ID)
	if used != 7 {
		t.Fatalf("erased undated debit %d", used)
	}
}
