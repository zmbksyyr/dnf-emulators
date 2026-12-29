package characters

import (
	"context"
	"encoding/binary"
	"path/filepath"
	"reflect"
	"testing"
)

func tutorialFlagPacket(flag uint32, enabled byte) []byte {
	p := make([]byte, 16)
	binary.LittleEndian.PutUint32(p[1:5], flag)
	p[5] = enabled
	return p
}

func TestTutorialFlagsPersistPerRoleAndRestoreSorted(t *testing.T) {
	ctx := context.Background()
	path := filepath.Join(t.TempDir(), "flags.sqlite")
	s, err := Open(path)
	if err != nil {
		t.Fatal(err)
	}
	r, err := s.Create(ctx, "GuideState", 0, make([]byte, 12))
	if err != nil {
		t.Fatal(err)
	}
	for _, flag := range []byte{38, 1, 36, 31, 30, 36} {
		if err = s.SetTutorialFlag(ctx, r.ID, "current-pvf", flag, true); err != nil {
			t.Fatal(err)
		}
	}
	if err = s.SetTutorialFlag(ctx, r.ID, "current-pvf", 36, false); err != nil {
		t.Fatal(err)
	}
	if err = s.SetTutorialFlag(ctx, r.ID, "current-pvf", 36, true); err != nil {
		t.Fatal(err)
	}
	want := []byte{1, 30, 31, 36, 38}
	got, err := s.TutorialFlags(ctx, r.ID, "current-pvf")
	if err != nil || !reflect.DeepEqual(got, want) {
		t.Fatalf("flags=%v err=%v", got, err)
	}
	s.Close()
	s, err = Open(path)
	if err != nil {
		t.Fatal(err)
	}
	defer s.Close()
	got, err = s.TutorialFlags(ctx, r.ID, "current-pvf")
	if err != nil || !reflect.DeepEqual(got, want) {
		t.Fatalf("reopen flags=%v err=%v", got, err)
	}
	other, err := s.TutorialFlags(ctx, r.ID, "other-pvf")
	if err != nil || len(other) != 0 {
		t.Fatalf("source leak=%v err=%v", other, err)
	}
}

func TestDecodeTutorialFlagRejectsMalformedAndSupportsRemoval(t *testing.T) {
	flag, enabled, err := DecodeTutorialFlag(tutorialFlagPacket(36, 0))
	if err != nil || flag != 36 || enabled {
		t.Fatalf("flag=%d enabled=%v err=%v", flag, enabled, err)
	}
	for _, p := range [][]byte{tutorialFlagPacket(101, 1), tutorialFlagPacket(36, 2), make([]byte, 15)} {
		if _, _, err = DecodeTutorialFlag(p); err == nil {
			t.Fatalf("accepted %x", p)
		}
	}
	p := tutorialFlagPacket(36, 1)
	p[15] = 1
	if _, _, err = DecodeTutorialFlag(p); err == nil {
		t.Fatal("accepted nonzero padding")
	}
}

func TestTutorialFlagBatchRejectsAtomically(t *testing.T) {
	ctx := context.Background()
	s, err := Open(filepath.Join(t.TempDir(), "atomic.sqlite"))
	if err != nil {
		t.Fatal(err)
	}
	defer s.Close()
	r, err := s.Create(ctx, "AtomicGuide", 0, make([]byte, 12))
	if err != nil {
		t.Fatal(err)
	}
	err = s.SetTutorialFlags(ctx, r.ID, "current-pvf", []TutorialFlagChange{{Flag: 1, Enabled: true}, {Flag: 101, Enabled: true}})
	if err == nil {
		t.Fatal("invalid batch accepted")
	}
	flags, err := s.TutorialFlags(ctx, r.ID, "current-pvf")
	if err != nil || len(flags) != 0 {
		t.Fatalf("invalid batch partially committed: %v %v", flags, err)
	}
}
