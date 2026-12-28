package modkit

import (
	"bytes"
	"math/rand"
	"os"
	"path/filepath"
	"testing"
)

func TestCompactPVFPreservesReplacedAndWovenEntries(t *testing.T) {
	source := pvfFixture(t)
	updated := filepath.Join(t.TempDir(), "updated.pvf")
	a := mkCells(t, 35000, 0x41)
	b := mkCells(t, 12000, 0x42)
	if _, err := ApplyPVFEdits(source, updated, []PVFEdit{{Path: "dir/a.stk", Cells: a}, {Path: "dir/new.stk", Cells: b}}); err != nil {
		t.Fatal(err)
	}
	again := filepath.Join(t.TempDir(), "again.pvf")
	a2 := mkCells(t, 5000, 0x43)
	if _, err := ApplyPVFEdits(updated, again, []PVFEdit{{Path: "dir/a.stk", Cells: a2}}); err != nil {
		t.Fatal(err)
	}
	compacted := filepath.Join(t.TempDir(), "compacted.pvf")
	r, err := CompactPVF(again, compacted)
	if err != nil {
		t.Fatal(err)
	}
	if r.RemovedPlainBytes < 35000 {
		t.Fatalf("unreachable bytes were retained: %+v", r)
	}
	for name, want := range map[string][]byte{"dir/a.stk": a2, "dir/new.stk": b} {
		got, ok := pvfReadEntryAt(t, compacted, name)
		if !ok || !bytes.Equal(got, want) {
			t.Fatalf("entry changed: %s", name)
		}
	}
	before, err := os.ReadFile(compacted)
	if err != nil {
		t.Fatal(err)
	}
	if _, err = CompactPVF(again, compacted); err == nil {
		t.Fatal("overwrote existing destination")
	}
	after, err := os.ReadFile(compacted)
	if err != nil || !bytes.Equal(before, after) {
		t.Fatal("existing output changed")
	}
}

func TestPrepareForWrapCapacity(t *testing.T) {
	source := pvfFixture(t)
	data := mkCells(t, 25000, 0)
	rand.New(rand.NewSource(31)).Read(data)
	large := filepath.Join(t.TempDir(), "large.pvf")
	if _, err := ApplyPVFEdits(source, large, []PVFEdit{{Path: "dir/a.stk", Cells: data}}); err != nil {
		t.Fatal(err)
	}
	replaced := filepath.Join(t.TempDir(), "replaced.pvf")
	if _, err := ApplyPVFEdits(large, replaced, []PVFEdit{{Path: "dir/a.stk", Cells: mkCells(t, 5, 1)}}); err != nil {
		t.Fatal(err)
	}
	candidate := filepath.Join(t.TempDir(), "fit.pvf")
	got, changed, err := pvfPrepareForWrap(replaced, candidate, 2000)
	if err != nil || !changed || got != candidate {
		t.Fatalf("capacity recovery: %s %v %v", got, changed, err)
	}
	st, err := os.Stat(candidate)
	if err != nil {
		t.Fatal(err)
	}
	same, changed, err := pvfPrepareForWrap(candidate, candidate+".unused", st.Size())
	if err != nil || changed || same != candidate {
		t.Fatal("exact capacity boundary must pass without repack")
	}
	denied := filepath.Join(t.TempDir(), "denied.pvf")
	if _, _, err = pvfPrepareForWrap(replaced, denied, 1); err == nil {
		t.Fatal("accepted archive above key capacity")
	}
	if _, err = os.Stat(denied); !os.IsNotExist(err) {
		t.Fatal("capacity refusal retained a partial archive")
	}
}
