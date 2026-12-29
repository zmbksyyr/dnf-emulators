package characters

import (
	"context"
	"encoding/hex"
	"path/filepath"
	"testing"
)

func TestCapturedStandingRemovalIntoEmptyNormalList(t *testing.T) {
	ctx := context.Background()
	s, e := Open(filepath.Join(t.TempDir(), "roster.sqlite"))
	if e != nil {
		t.Fatal(e)
	}
	defer s.Close()
	for _, name := range []string{"One", "Two"} {
		if _, e = s.Create(ctx, name, 0, make([]byte, 12)); e != nil {
			t.Fatal(e)
		}
	}
	for _, r := range []OrderRequest{{FromKind: 0, From: 0, ToKind: 1, To: 1}, {FromKind: 0, From: 1, ToKind: 1, To: 2}} {
		if e = s.Reorder(ctx, r); e != nil {
			t.Fatal(e)
		}
	}
	raw, _ := hex.DecodeString("00010102000000000000000000000000")
	r, e := DecodeOrder(raw)
	if e != nil {
		t.Fatal(e)
	}
	if e = s.Reorder(ctx, r); e != nil {
		t.Fatal(e)
	}
	rows, e := s.List(ctx)
	if e != nil || rows[1].StandSlot != 0 || rows[0].StandSlot != 1 || rows[1].ID != 2 {
		t.Fatal(rows, e)
	}
	if e = s.Reorder(ctx, OrderRequest{FromKind: 1, From: 1, ToKind: 0, To: 99}); e == nil {
		t.Fatal("invalid target accepted")
	}
}
