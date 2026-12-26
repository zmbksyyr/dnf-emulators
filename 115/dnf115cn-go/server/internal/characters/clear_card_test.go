package characters

import (
	"context"
	"testing"
)

func TestClearCardGoldPlanFreezesAndCreditsOnce(t *testing.T) {
	ctx := context.Background()
	s, err := Open(a01TestDBPath(t, "card.db"), Policy{InitialFatigue: 156})
	if err != nil {
		t.Fatal(err)
	}
	defer s.Close()
	if err = s.OpenGameplay(ctx); err != nil {
		t.Fatal(err)
	}
	if err = s.OpenQuests(ctx); err != nil {
		t.Fatal(err)
	}
	r, err := s.Create(ctx, "CardGold", 0, make([]byte, 12))
	if err != nil {
		t.Fatal(err)
	}
	first, err := s.FreezeClearCardGold(ctx, r.ID, "run-1", "source", 47)
	if err != nil || first != 47 {
		t.Fatal(first, err)
	}
	second, err := s.FreezeClearCardGold(ctx, r.ID, "run-1", "source", 49)
	if err != nil || second != 47 {
		t.Fatal(second, err)
	}
	for i := 0; i < 2; i++ {
		balance, err := s.CollectGold(ctx, r.ID, "clear-card-gold:run-1", first)
		if err != nil || balance != 47 {
			t.Fatal(balance, err)
		}
	}
}

func TestClearCardItemPlanFreezesEmptyAndEquipmentResult(t *testing.T) {
	ctx := context.Background()
	s, err := Open(a01TestDBPath(t, "card-item.db"), Policy{InitialFatigue: 156})
	if err != nil {
		t.Fatal(err)
	}
	defer s.Close()
	if err = s.OpenGameplay(ctx); err != nil {
		t.Fatal(err)
	}
	r, err := s.Create(ctx, "CardItem", 0, make([]byte, 12))
	if err != nil {
		t.Fatal(err)
	}
	for _, tc := range []struct {
		run      string
		proposed uint32
		later    uint32
	}{
		{"empty", 0, 10444},
		{"equipment", 10444, 10843},
	} {
		got, err := s.FreezeClearCard(ctx, r.ID, tc.run, "source", tc.proposed)
		if err != nil || got != tc.proposed {
			t.Fatalf("first frozen plan %s=%d: %v", tc.run, got, err)
		}
		got, err = s.FreezeClearCard(ctx, r.ID, tc.run, "source", tc.later)
		if err != nil || got != tc.proposed {
			t.Fatalf("plan changed after retry %s=%d: %v", tc.run, got, err)
		}
	}
}
