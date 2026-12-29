package tutorial

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
	"path/filepath"
	"testing"
)

// CMD72 may arrive after layout but before CMD71/the auto-selection timer.
// The reveal and inventory notification must survive the action acknowledgement.
func TestResultActionBeforeAutoCardPreservesRevealAndCredit(t *testing.T) {
	for _, action := range []byte{0, 1, 2} {
		t.Run(string(rune('0'+action)), func(t *testing.T) {
			ctx := context.Background()
			store, err := characters.Open(filepath.Join(t.TempDir(), "result.db"))
			if err != nil {
				t.Fatal(err)
			}
			defer store.Close()
			if err = store.OpenGameplay(ctx); err != nil {
				t.Fatal(err)
			}
			if err = store.OpenQuests(ctx); err != nil {
				t.Fatal(err)
			}
			role, err := store.Create(ctx, "ResultAction", 0, make([]byte, 12))
			if err != nil {
				t.Fatal(err)
			}
			s := Session{Active: true, Normal: true, Completed: true, Loaded: true,
				Role: role.ID, Store: store, Gameplay: &catalog.Gameplay{}, Run: "early-action",
				CardPhase: 2, CardGold: 47, ResultPackets: []Packet{{ID: 35}}}
			packets, err := s.Settlement(72, []byte{1, action, 1})
			if err != nil {
				t.Fatal(err)
			}
			if len(packets) != 3 || packets[0].ID != 71 || packets[1].ID != 14 || packets[2].ID != 72 {
				t.Fatalf("early result action lost reveal/credit: %+v", packets)
			}
			if string(packets[0].Body) != string(gamewire.TutorialSelectedCard(0, 47, 0)) {
				t.Fatal("revealed reward differs from committed plan")
			}
			for i := 0; i < 3; i++ {
				if _, err = s.Settlement(72, []byte{1, action, 1}); err != nil {
					t.Fatal(err)
				}
			}
			balance, err := store.Gold(ctx, role.ID)
			if err != nil || balance != 47 {
				t.Fatalf("repeated action credited twice: %d %v", balance, err)
			}
		})
	}
}
