package characters

import (
	"context"
	"testing"
)

func identitySortPermutation() [BagSortSlots]uint16 {
	var p [BagSortSlots]uint16
	for i := range p {
		p[i] = uint16(i)
	}
	return p
}

func stackSlots(t *testing.T, s *Store, role int64) map[uint16][2]uint32 {
	t.Helper()
	rows, err := s.db.Query("SELECT slot,template,quantity FROM stackable_items WHERE character_id=? ORDER BY slot", role)
	if err != nil {
		t.Fatal(err)
	}
	defer rows.Close()
	out := map[uint16][2]uint32{}
	for rows.Next() {
		var slot uint16
		var tmpl, qty uint32
		if err = rows.Scan(&slot, &tmpl, &qty); err != nil {
			t.Fatal(err)
		}
		out[slot] = [2]uint32{tmpl, qty}
	}
	if err = rows.Err(); err != nil {
		t.Fatal(err)
	}
	return out
}

func TestSortStackableRealRequest49Swap122And131(t *testing.T) {
	ctx := context.Background()
	s, err := Open(":memory:")
	if err != nil {
		t.Fatal(err)
	}
	defer s.Close()
	if err = s.OpenGameplay(ctx); err != nil {
		t.Fatal(err)
	}
	role, err := s.Create(ctx, "Sort49", 0, make([]byte, 12))
	if err != nil {
		t.Fatal(err)
	}
	for _, r := range []struct {
		slot uint16
		tmpl uint32
		qty  uint32
	}{{65, 1286, 2}, {131, 10007370, 100}} {
		if _, err = s.db.Exec("INSERT INTO stackable_items VALUES(?,?,?,?)", role.ID, r.slot, r.tmpl, r.qty); err != nil {
			t.Fatal(err)
		}
	}
	p := identitySortPermutation()
	p[122], p[131] = 131, 122
	res, err := s.SortStackableByPermutation(ctx, role.ID, p)
	if err != nil {
		t.Fatalf("sort: %v", err)
	}
	if res.RowsMoved != 1 || len(res.Moved) != 1 || res.Moved[0].OldSlot != 131 || res.Moved[0].NewSlot != 122 {
		t.Fatalf("moved = %+v", res)
	}
	got := stackSlots(t, s, role.ID)
	if len(got) != 2 || got[65] != [2]uint32{1286, 2} || got[122] != [2]uint32{10007370, 100} {
		t.Fatalf("slots after sort = %v", got)
	}
	if _, ok := got[131]; ok {
		t.Fatal("old slot 131 still occupied")
	}
}

func TestSortStackableRealRequest124CycleAndUntouched65(t *testing.T) {
	ctx := context.Background()
	s, err := Open(":memory:")
	if err != nil {
		t.Fatal(err)
	}
	defer s.Close()
	if err = s.OpenGameplay(ctx); err != nil {
		t.Fatal(err)
	}
	role, err := s.Create(ctx, "Sort124", 0, make([]byte, 12))
	if err != nil {
		t.Fatal(err)
	}
	initial := []struct {
		slot uint16
		tmpl uint32
		qty  uint32
	}{
		{65, 1286, 2}, {68, 7275, 99}, {69, 8236, 99}, {70, 10165012, 99},
		{71, 2682843, 100}, {83, 2682844, 99}, {121, 2683432, 100}, {122, 10007370, 100},
	}
	for _, r := range initial {
		if _, err = s.db.Exec("INSERT INTO stackable_items VALUES(?,?,?,?)", role.ID, r.slot, r.tmpl, r.qty); err != nil {
			t.Fatal(err)
		}
	}
	p := identitySortPermutation()
	for old, next := range map[int]uint16{66: 83, 67: 71, 68: 66, 69: 67, 70: 68, 71: 69, 83: 70} {
		p[old] = next
	}
	res, err := s.SortStackableByPermutation(ctx, role.ID, p)
	if err != nil {
		t.Fatalf("sort: %v", err)
	}
	if res.RowsMoved != 5 {
		t.Fatalf("rows_moved = %d, want 5 (%+v)", res.RowsMoved, res.Moved)
	}
	got := stackSlots(t, s, role.ID)
	want := map[uint16][2]uint32{
		65: {1286, 2}, 66: {7275, 99}, 67: {8236, 99}, 68: {10165012, 99},
		69: {2682843, 100}, 70: {2682844, 99}, 121: {2683432, 100}, 122: {10007370, 100},
	}
	if len(got) != len(want) {
		t.Fatalf("slot count = %d, want %d (%v)", len(got), len(want), got)
	}
	for slot, row := range want {
		if got[slot] != row {
			t.Fatalf("slot %d = %v, want %v (all=%v)", slot, got[slot], row, got)
		}
	}
}

func TestSortStackableEmptyAndOnly65Unchanged(t *testing.T) {
	ctx := context.Background()
	s, err := Open(":memory:")
	if err != nil {
		t.Fatal(err)
	}
	defer s.Close()
	if err = s.OpenGameplay(ctx); err != nil {
		t.Fatal(err)
	}
	role, err := s.Create(ctx, "Sort65", 0, make([]byte, 12))
	if err != nil {
		t.Fatal(err)
	}
	p := identitySortPermutation()
	res, err := s.SortStackableByPermutation(ctx, role.ID, p)
	if err != nil || res.RowsMoved != 0 {
		t.Fatalf("empty sort = %+v err=%v", res, err)
	}
	if _, err = s.db.Exec("INSERT INTO stackable_items VALUES(?,65,1286,2)", role.ID); err != nil {
		t.Fatal(err)
	}
	p[122], p[131] = 131, 122
	res, err = s.SortStackableByPermutation(ctx, role.ID, p)
	if err != nil || res.RowsMoved != 0 {
		t.Fatalf("only65 sort = %+v err=%v", res, err)
	}
	got := stackSlots(t, s, role.ID)
	if len(got) != 1 || got[65] != [2]uint32{1286, 2} {
		t.Fatalf("only65 moved: %v", got)
	}
}

func TestSortStackableRejectsInvalidPermutationAndLeavesDB(t *testing.T) {
	ctx := context.Background()
	s, err := Open(":memory:")
	if err != nil {
		t.Fatal(err)
	}
	defer s.Close()
	if err = s.OpenGameplay(ctx); err != nil {
		t.Fatal(err)
	}
	role, err := s.Create(ctx, "SortBad", 0, make([]byte, 12))
	if err != nil {
		t.Fatal(err)
	}
	if _, err = s.db.Exec("INSERT INTO stackable_items VALUES(?,68,7275,99)", role.ID); err != nil {
		t.Fatal(err)
	}
	before := stackSlots(t, s, role.ID)
	pDup := identitySortPermutation()
	pDup[10] = 20 // duplicate target 20 while p[20]==20
	if _, err = s.SortStackableByPermutation(ctx, role.ID, pDup); err == nil {
		t.Fatal("duplicate permutation accepted")
	}
	pRange := identitySortPermutation()
	pRange[10] = 380
	if _, err = s.SortStackableByPermutation(ctx, role.ID, pRange); err == nil {
		t.Fatal("out-of-range permutation accepted")
	}
	after := stackSlots(t, s, role.ID)
	if len(after) != len(before) || after[68] != before[68] {
		t.Fatalf("DB changed after rejected sorts: before=%v after=%v", before, after)
	}
}
