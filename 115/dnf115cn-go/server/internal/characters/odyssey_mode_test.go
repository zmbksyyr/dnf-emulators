package characters

import (
	"context"
	"path/filepath"
	"testing"
)

// Recorded normal creation on this build is 00 00 00 00 ff 00 <growth> ...
// with the dialog mode answer at index 8 (the create sender reads the
// AradOdysseySelectModeWindow global there). The odyssey row answers 2.
func TestCharacterModeComesFromCreateDialogOption(t *testing.T) {
	ordinary := []byte{0, 0, 0, 0, 0xff, 0, 1, 0, 0, 0, 0, 0}
	if got := CharacterMode(ordinary); got != CharacterModeOrdinary {
		t.Fatalf("ordinary creation mapped to %d", got)
	}
	if got := CreationGrowth(ordinary); got != 1 {
		t.Fatalf("ordinary growth regressed to %d", got)
	}
	odyssey := append([]byte(nil), ordinary...)
	odyssey[creationModeIndex] = odysseyDialogMode
	if got := CharacterMode(odyssey); got != CharacterModeOdyssey {
		t.Fatalf("odyssey creation mapped to %d", got)
	}
	if got := CreationGrowth(odyssey); got != 1 {
		t.Fatalf("odyssey creation lost its growth branch: %d", got)
	}
	// A short name makes the client emit the bare ten-byte option block.
	if got := CharacterMode(odyssey[:10]); got != CharacterModeOdyssey {
		t.Fatalf("ten-byte odyssey block mapped to %d", got)
	}
	if got := CharacterMode(ordinary[:8]); got != CharacterModeOrdinary {
		t.Fatalf("truncated options fabricated a mode: %d", got)
	}
	if got := CharacterMode(nil); got != CharacterModeOrdinary {
		t.Fatalf("empty options fabricated a mode: %d", got)
	}
}

// An unmodelled dialog answer must not silently become a character type.
func TestCharacterModeRejectsUnmodelledDialogAnswer(t *testing.T) {
	options := []byte{0, 0, 0, 0, 0xff, 0, 1, 0, 3, 0, 0, 0}
	if got := CharacterMode(options); got != CharacterModeOrdinary {
		t.Fatalf("dialog answer 3 produced mode %d", got)
	}
}

func TestStoreRosterCarriesPersistedMode(t *testing.T) {
	ctx := context.Background()
	store, err := Open(filepath.Join(t.TempDir(), "odyssey.sqlite"), Policy{InitialFatigue: 156})
	if err != nil {
		t.Fatal(err)
	}
	defer store.Close()
	ordinary := []byte{0, 0, 0, 0, 0xff, 0, 1, 0, 0, 0, 0, 0}
	odyssey := append([]byte(nil), ordinary...)
	odyssey[creationModeIndex] = odysseyDialogMode
	if _, err = store.Create(ctx, "Ordinary1", 16, ordinary); err != nil {
		t.Fatal(err)
	}
	if _, err = store.Create(ctx, "Odyssey1", 16, odyssey); err != nil {
		t.Fatal(err)
	}
	roles, err := store.List(ctx)
	if err != nil || len(roles) != 2 {
		t.Fatal(len(roles), err)
	}
	if roles[0].Name != "Ordinary1" || roles[0].Mode != CharacterModeOrdinary {
		t.Fatalf("ordinary role mode: %+v", roles[0])
	}
	if roles[1].Name != "Odyssey1" || roles[1].Mode != CharacterModeOdyssey {
		t.Fatalf("odyssey role mode: %+v", roles[1])
	}
	if roles[1].Growth != 1 {
		t.Fatalf("odyssey role growth: %d", roles[1].Growth)
	}
}
