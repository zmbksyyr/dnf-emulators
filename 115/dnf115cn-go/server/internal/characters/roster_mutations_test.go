package characters

import (
	"context"
	"encoding/hex"
	"path/filepath"
	"testing"
)

func TestCapturedStandingPlacementAndListInsertionSurviveReopen(t *testing.T) {
	ctx := context.Background()
	path := filepath.Join(t.TempDir(), "roles.db")
	s, e := Open(path)
	if e != nil {
		t.Fatal(e)
	}
	defer func() { s.Close() }()
	for _, name := range []string{"Zero", "One", "Two", "Three", "Four", "Five", "Six", "Seven"} {
		if _, e = s.Create(ctx, name, 0, make([]byte, 12)); e != nil {
			t.Fatal(e)
		}
	}
	for _, raw := range []string{"00000002000000010100000000000000", "00000000000000000300000000000000"} {
		b, _ := hex.DecodeString(raw)
		r, e := DecodeOrder(b)
		if e != nil {
			t.Fatal(e)
		}
		if e = s.Reorder(ctx, r); e != nil {
			t.Fatal(e)
		}
	}
	s.Close()
	s, e = Open(path)
	if e != nil {
		t.Fatal(e)
	}
	rows, e := s.List(ctx)
	if e != nil {
		t.Fatal(e)
	}
	for i, name := range []string{"One", "Two", "Zero", "Three", "Four", "Five", "Six", "Seven"} {
		if rows[i].Name != name || rows[i].Slot != uint16(i) {
			t.Fatal("wire and persisted positions diverge", i, rows[i])
		}
	}
	if rows[1].StandSlot != 1 || rows[1].ID != 3 {
		t.Fatal("standing placement lost identity", rows[1])
	}
	packet, e := List([]Role{rows[1]})
	if e != nil {
		t.Fatal(e)
	}
	if packet[15+88+len(rows[1].Name)] != 1 {
		t.Fatal("standing slot not written to native charinfo+648")
	}
	if e = s.Delete(ctx, 0, "Zero"); e == nil {
		t.Fatal("stale name must not delete another role")
	}
	if e = s.Delete(ctx, 0, "One"); e != nil {
		t.Fatal(e)
	}
	rows, e = s.List(ctx)
	if e != nil || len(rows) != 7 {
		t.Fatal(e)
	}
	for i, row := range rows {
		if row.Slot != uint16(i) {
			t.Fatal("delete left a slot hole")
		}
	}
	made, e := s.Create(ctx, "One", 0, make([]byte, 12))
	if e != nil || made.Slot != 7 {
		t.Fatal("recreated role slot is not the new global row", made, e)
	}
	var archived int
	if e = s.db.QueryRow("SELECT count(*) FROM characters WHERE account LIKE 'deleted:%'").Scan(&archived); e != nil || archived != 1 {
		t.Fatal("deleted role recovery record missing", archived, e)
	}
}

func TestRealStandingDragBurstKeepsGlobalRowIdentity(t *testing.T) {
	ctx := context.Background()
	s, e := Open(filepath.Join(t.TempDir(), "drag.db"))
	if e != nil {
		t.Fatal(e)
	}
	defer s.Close()
	for _, name := range []string{"LocalTest01", "CS111", "7777", "88888", "99999", "q11", "a22", "qq1111"} {
		if _, e = s.Create(ctx, name, 0, make([]byte, 12)); e != nil {
			t.Fatal(e)
		}
	}
	for _, r := range []OrderRequest{{FromKind: 0, From: 3, ToKind: 1, To: 1}, {FromKind: 1, From: 1, ToKind: 1, To: 2}, {FromKind: 0, From: 4, ToKind: 1, To: 1}, {FromKind: 1, From: 2, ToKind: 1, To: 3}, {FromKind: 0, From: 6, ToKind: 1, To: 2}} {
		if e = s.Reorder(ctx, r); e != nil {
			t.Fatal("captured consecutive standing move rejected", r, e)
		}
	}
	rows, e := s.List(ctx)
	if e != nil {
		t.Fatal(e)
	}
	for i, row := range rows {
		if row.ID != int64(i+1) || row.Slot != uint16(i) {
			t.Fatal("standing move changed global row", row)
		}
	}
	if rows[3].StandSlot != 3 || rows[4].StandSlot != 1 || rows[6].StandSlot != 2 {
		t.Fatal("standing models do not match selected characters", rows)
	}
}
func TestCapturedDeleteEnvelope(t *testing.T) {
	b, _ := hex.DecodeString("06000300000061323200000000000000")
	slot, name, e := DeleteRequest(b)
	if e != nil || slot != 6 || name != "a22" {
		t.Fatal(slot, name, e)
	}
	if got := hex.EncodeToString(DeleteSuccess(slot)); got != "01000600" {
		t.Fatal(got)
	}
}
