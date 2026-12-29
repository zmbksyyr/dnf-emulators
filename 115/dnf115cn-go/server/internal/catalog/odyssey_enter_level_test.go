package catalog

import (
	"dnflocal/internal/pvf"
	"testing"
)

func tag(text string) pvf.Token { return pvf.Token{Type: 3, Text: text} }
func num(value int32) pvf.Token { return pvf.Token{Type: 0, Value: value} }
func str(text string) pvf.Token { return pvf.Token{Type: 6, Text: text} }

// The source keeps [need level] and [odyssey enter level] as two separate
// permission fields with different values. Projecting one into the other would
// silently mis-gate content, so both are locked here.
func TestPermissionKeepsNeedLevelAndOdysseyEnterLevelSeparate(t *testing.T) {
	areas, err := parseWorldAreas(14, []pvf.Token{
		tag("[area]"), num(0), str("map\\town\\westcoast.map"),
		tag("[permission]"), tag("[need level]"), num(74),
		tag("[odyssey enter level]"), num(56), tag("[/permission]"),
		tag("[/area]"),
	})
	if err != nil {
		t.Fatal(err)
	}
	if len(areas) != 1 {
		t.Fatalf("areas: %+v", areas)
	}
	if areas[0].MinimumLevel != 74 {
		t.Fatalf("need level must stay 74, got %d", areas[0].MinimumLevel)
	}
	if areas[0].OdysseyEnterLevel != 56 {
		t.Fatalf("odyssey enter level must be 56, got %d", areas[0].OdysseyEnterLevel)
	}
	if len(areas[0].Pending) != 0 {
		t.Fatalf("both fields are readable source numbers, pending=%v", areas[0].Pending)
	}
}

func TestOdysseyEnterLevelAbsentStaysZero(t *testing.T) {
	areas, err := parseWorldAreas(1, []pvf.Token{
		tag("[area]"), num(0), str("map\\town\\plain.map"),
		tag("[permission]"), tag("[need level]"), num(5), tag("[/permission]"),
		tag("[/area]"),
	})
	if err != nil {
		t.Fatal(err)
	}
	if len(areas) != 1 || areas[0].MinimumLevel != 5 || areas[0].OdysseyEnterLevel != 0 {
		t.Fatalf("areas: %+v", areas)
	}
}

func TestOdysseyEnterLevelComesFromCurrentPVF(t *testing.T) {
	w, err := LoadWorld("../../../data/catalog/world.json")
	if err != nil {
		t.Fatal(err)
	}
	// Values read from the retained script above the odyssey entry gate.
	for key, want := range map[string][2]uint32{
		"14/0":  {74, 56},
		"140/0": {108, 85},
	} {
		area, ok := w.Areas[key]
		if !ok {
			t.Fatalf("area %s missing from the current-world projection", key)
		}
		if area.MinimumLevel != want[0] || area.OdysseyEnterLevel != want[1] {
			t.Fatalf("area %s: need=%d odyssey=%d, want %d/%d", key, area.MinimumLevel, area.OdysseyEnterLevel, want[0], want[1])
		}
	}
	declared := 0
	for _, area := range w.Areas {
		if area.OdysseyEnterLevel > 0 {
			declared++
		}
	}
	if declared < 60 {
		t.Fatalf("only %d areas declare [odyssey enter level]; the source projection looks incomplete", declared)
	}
}
