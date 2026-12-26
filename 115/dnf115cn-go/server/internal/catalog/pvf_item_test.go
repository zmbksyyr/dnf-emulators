package catalog

import (
	"dnflocal/internal/pvf"
	"os"
	"testing"
)

func loadStage3PVFArchive(t *testing.T) *pvf.Archive {
	t.Helper()
	path := os.Getenv("DNF_AMPLIFY_PVF")
	if path == "" {
		t.Skip("DNF_AMPLIFY_PVF not set")
	}
	archive, err := pvf.LoadArchive(pvf.Options{Path: path, MaxBytes: 2 << 30})
	if err != nil {
		t.Fatalf("load PVF: %v", err)
	}
	return archive
}

func TestPVFEquipmentLookupReadsTaiChuWeapons(t *testing.T) {
	lookup, err := NewPVFEquipmentLookup(loadStage3PVFArchive(t))
	if err != nil {
		t.Fatal(err)
	}
	for _, id := range []uint32{401040130, 401040140} {
		item, ok := lookup.Item(id)
		if !ok {
			t.Fatalf("template %d missing from PVF equipment lookup", id)
		}
		if item.ID != id {
			t.Fatalf("template %d item ID = %d", id, item.ID)
		}
		if item.Kind != "[weapon]" {
			t.Fatalf("template %d kind = %q, want [weapon]", id, item.Kind)
		}
		if item.Durability == 0 {
			t.Fatalf("template %d durability = 0, want source durability", id)
		}
		if item.MinimumLevel != 110 {
			t.Fatalf("template %d minimum level = %d, want 110", id, item.MinimumLevel)
		}
		if item.Stackable || item.StackLimit != 0 {
			t.Fatalf("template %d must not be stackable: %+v", id, item)
		}
		if item.Source.Path == "" {
			t.Fatalf("template %d source script path missing", id)
		}
	}
	if _, ok := lookup.Item(999999991); ok {
		t.Fatal("unknown template must stay a miss")
	}
}

func TestPVFEquipmentLookupPreservesKnownCatalogStyleFields(t *testing.T) {
	lookup, err := NewPVFEquipmentLookup(loadStage3PVFArchive(t))
	if err != nil {
		t.Fatal(err)
	}
	item, ok := lookup.Item(401040095)
	if !ok {
		t.Fatal("known 401040095 missing from PVF equipment fallback")
	}
	if item.Kind != "[weapon]" || item.Durability == 0 || item.Stackable {
		t.Fatalf("401040095 fallback fields = %+v", item)
	}
}
