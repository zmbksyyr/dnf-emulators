package characters

import (
	"context"
	"path/filepath"
	"testing"
)

func TestSpendFatigueIsRoomIdempotentAndPersistsUsedSeparately(t *testing.T) {
	ctx := context.Background()
	s, err := Open(filepath.Join(t.TempDir(), "fatigue.sqlite"), Policy{InitialFatigue: 156})
	if err != nil {
		t.Fatal(err)
	}
	defer s.Close()
	r, err := s.Create(ctx, "FatigueRole", 0, make([]byte, 10))
	if err != nil {
		t.Fatal(err)
	}
	used, limit, charged, err := s.SpendFatigue(ctx, r.ID, "run:room:1", 1)
	if err != nil || !charged || used != 1 || limit != 156 {
		t.Fatalf("first charge used=%d limit=%d charged=%t err=%v", used, limit, charged, err)
	}
	used, limit, charged, err = s.SpendFatigue(ctx, r.ID, "run:room:1", 1)
	if err != nil || charged || used != 1 || limit != 156 {
		t.Fatalf("replay used=%d limit=%d charged=%t err=%v", used, limit, charged, err)
	}
	roles, err := s.List(ctx)
	if err != nil || roles[0].Fatigue != 156 || roles[0].FatigueUsed != 1 {
		t.Fatalf("persisted role=%+v err=%v", roles, err)
	}
}
