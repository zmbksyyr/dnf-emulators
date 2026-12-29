package characters

import (
	"bytes"
	"context"
	"testing"
)

func TestSelectionStatePersistence(t *testing.T) {
	ctx := context.Background()
	s, err := Open(":memory:", Policy{InitialFatigue: 156})
	if err != nil {
		t.Fatal(err)
	}
	defer s.Close()
	if err = s.OpenSelectionState(ctx); err != nil {
		t.Fatal(err)
	}
	role, err := s.Create(ctx, "StateTest", 0, make([]byte, 10))
	if err != nil {
		t.Fatal(err)
	}

	level, err := s.StoryDigestLevel(ctx, role.ID)
	if err != nil || level != 0 {
		t.Fatalf("initial story digest level = %d, %v; want 0", level, err)
	}
	accepted, err := s.AcceptStoryDigest(ctx, role.ID)
	if err != nil || accepted != 1 {
		t.Fatalf("accept story digest at level 1 = %d, %v", accepted, err)
	}
	if _, err = s.db.ExecContext(ctx, "UPDATE characters SET level=115 WHERE id=?", role.ID); err != nil {
		t.Fatal(err)
	}
	accepted, err = s.AcceptStoryDigest(ctx, role.ID)
	if err != nil || accepted != 115 {
		t.Fatalf("accept story digest at level 115 = %d, %v", accepted, err)
	}
	if _, err = s.db.ExecContext(ctx, "UPDATE characters SET level=50 WHERE id=?", role.ID); err != nil {
		t.Fatal(err)
	}
	accepted, err = s.AcceptStoryDigest(ctx, role.ID)
	if err != nil || accepted != 115 {
		t.Fatalf("story digest level regressed to %d, %v; want max 115", accepted, err)
	}
	level, err = s.StoryDigestLevel(ctx, role.ID)
	if err != nil || level != 115 {
		t.Fatalf("stored story digest level = %d, %v; want 115", level, err)
	}

	if ok, err := s.CompleteUIGuide(ctx, role.ID, 16); err != nil || !ok {
		t.Fatalf("complete guide 16 = %v, %v", ok, err)
	}
	if ok, err := s.CompleteUIGuide(ctx, role.ID, 65); err != nil || !ok {
		t.Fatalf("complete guide 65 = %v, %v", ok, err)
	}
	if ok, err := s.CompleteUIGuide(ctx, role.ID, 16); err != nil || !ok {
		t.Fatalf("repeat guide 16 = %v, %v", ok, err)
	}
	if ok, err := s.CompleteUIGuide(ctx, role.ID, 128); err != nil || ok {
		t.Fatalf("out-of-range guide = %v, %v; want false, nil", ok, err)
	}
	guides, err := s.UIGuides(ctx, role.ID)
	if err != nil || !bytes.Equal(guides, []byte{16, 65}) {
		t.Fatalf("ui guides = %v, %v; want [16 65]", guides, err)
	}

	if ok, err := s.MarkSynopsisRead(ctx, role.ID, 2); err != nil || !ok {
		t.Fatalf("mark synopsis 2 = %v, %v", ok, err)
	}
	if ok, err := s.MarkSynopsisRead(ctx, role.ID, 13); err != nil || !ok {
		t.Fatalf("mark synopsis 13 = %v, %v", ok, err)
	}
	if ok, err := s.MarkSynopsisRead(ctx, role.ID, -1); err != nil || ok {
		t.Fatalf("mark negative synopsis = %v, %v", ok, err)
	}
	ids, err := s.ReadSynopses(ctx, role.ID)
	if err != nil || len(ids) != 2 || ids[0] != 2 || ids[1] != 13 {
		t.Fatalf("synopsis ids = %v, %v; want [2 13]", ids, err)
	}
}
