package characters

import (
	"bytes"
	"testing"
	"time"
)

func TestSelectSuccess565CompletedUnionsPersistedTutorialFlags(t *testing.T) {
	base := Role{ID: 2, CreatedAt: time.Unix(0x6B292CE3, 0).UTC().Format(time.RFC3339Nano), Fatigue: 156}
	want, err := SelectSuccess565Completed(base, true)
	if err != nil {
		t.Fatal(err)
	}
	if len(want) != 319 || want[227] != 78 {
		t.Fatalf("completed baseline len=%d count=%d, want 319/78", len(want), want[227])
	}

	// Character 2 (理塘王) persists {1,30,31,36,38}; all are already in the
	// configured completed baseline 0..77, so the union must be byte-identical.
	char2 := base
	char2.TutorialFlags = []byte{1, 30, 31, 36, 38}
	got, err := SelectSuccess565Completed(char2, true)
	if err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(got, want) {
		t.Fatalf("stored flags inside baseline changed selection bytes: got=%d want=%d", len(got), len(want))
	}

	// Persisted flags outside 0..77 must be appended to the completed baseline.
	extra := base
	extra.TutorialFlags = []byte{38, 1, 78, 100, 1}
	got, err = SelectSuccess565Completed(extra, true)
	if err != nil {
		t.Fatal(err)
	}
	if len(got) != 321 || got[227] != 80 {
		t.Fatalf("completed union len=%d count=%d, want 321/80", len(got), got[227])
	}
	for i := 0; i < 79; i++ {
		if got[228+i] != byte(i) {
			t.Fatalf("completed union flag[%d]=%d, want %d", i, got[228+i], i)
		}
	}
	if got[307] != 100 {
		t.Fatalf("completed union extra flag=%d, want 100", got[307])
	}
	if !bytes.Equal(got[308:], make([]byte, 13)) {
		t.Fatal("completed union changed the preserved zero tail")
	}
}

func TestSelectSuccess565IncompleteUnionsPersistedTutorialFlags(t *testing.T) {
	role := Role{
		ID:            3,
		CreatedAt:     time.Unix(0x6B292CE3, 0).UTC().Format(time.RFC3339Nano),
		Fatigue:       156,
		TutorialFlags: []byte{38, 1, 38},
	}
	got, err := SelectSuccess565Completed(role, false)
	if err != nil {
		t.Fatal(err)
	}
	if len(got) != 243 || got[226] != 0 || got[227] != 2 {
		t.Fatalf("incomplete union len=%d prefix=%d count=%d, want 243/0/2", len(got), got[226], got[227])
	}
	if got[228] != 1 || got[229] != 38 {
		t.Fatalf("incomplete union flags=%v, want [1 38]", got[228:230])
	}
	if !bytes.Equal(got[230:], make([]byte, 13)) {
		t.Fatal("incomplete union changed the preserved zero tail")
	}
	legacy, err := SelectSuccess565(role)
	if err != nil || !bytes.Equal(got, legacy) {
		t.Fatalf("SelectSuccess565 and incomplete union diverged: err=%v", err)
	}

	empty := role
	empty.TutorialFlags = nil
	fresh, err := SelectSuccess565Completed(empty, false)
	if err != nil {
		t.Fatal(err)
	}
	if len(fresh) != 241 || fresh[227] != 0 {
		t.Fatalf("empty incomplete selection len=%d count=%d, want 241/0", len(fresh), fresh[227])
	}
}

func TestSelectSuccess565TutorialFlagLimitMatchesBlueprint(t *testing.T) {
	role := Role{ID: 4, CreatedAt: time.Unix(0x6B292CE3, 0).UTC().Format(time.RFC3339Nano), Fatigue: 156}
	for flag := 78; flag <= 100; flag++ {
		role.TutorialFlags = append(role.TutorialFlags, byte(flag))
	}
	got, err := SelectSuccess565Completed(role, true)
	if err != nil {
		t.Fatal(err)
	}
	if len(got) != 342 || got[227] != 101 {
		t.Fatalf("101-flag selection len=%d count=%d, want 342/101", len(got), got[227])
	}
	if got[328] != 100 {
		t.Fatalf("101-flag selection last flag=%d, want 100", got[328])
	}
	if !bytes.Equal(got[329:], make([]byte, 13)) {
		t.Fatal("101-flag selection changed the preserved zero tail")
	}

	role.TutorialFlags = append(role.TutorialFlags, 101)
	if _, err := SelectSuccess565Completed(role, true); err == nil {
		t.Fatal("selection accepted more than 101 tutorial flags")
	}
}
