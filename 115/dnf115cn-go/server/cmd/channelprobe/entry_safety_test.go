package main

import (
	"bytes"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"encoding/binary"
	"encoding/json"
	"os"
	"testing"
)

func TestEntryPlanHasOnlyProvenNotifications(t *testing.T) {
	var fixture struct {
		Starter catalog.Starter
		State   characters.InitialState
		Role    characters.Role
		Hotbar  catalog.Hotbar
	}
	raw, err := os.ReadFile("testdata/birth-v21/source.json")
	if err != nil {
		t.Fatal(err)
	}
	if err = json.Unmarshal(raw, &fixture); err != nil {
		t.Fatal(err)
	}
	fixture.Role.Growth = fixture.State.Preset
	plan, err := prepareEntry(fixture.Role, fixture.State, fixture.Starter, fixture.Hotbar)
	if err != nil {
		t.Fatal(err)
	}
	want := []uint16{2435, 4, 2, 23, 24, 2, 19, 124}
	if len(plan) != len(want) {
		t.Fatalf("entry notification count=%d want=%d", len(plan), len(want))
	}
	for i := range want {
		if plan[i].ID != want[i] {
			t.Fatalf("entry notification[%d]=%d want=%d", i, plan[i].ID, want[i])
		}
	}
	if plan[0].Kind != 0 || plan[0].Name != "namespace_identity" || len(plan[0].Body) != 16 {
		t.Fatalf("namespace identity prefix malformed: %+v", plan[0])
	}
	for i, value := range []uint32{1, 10, 0, 0} {
		if got := binary.LittleEndian.Uint32(plan[0].Body[i*4:]); got != value {
			t.Fatalf("namespace u32[%d]=%d want%d", i, got, value)
		}
	}
}

func TestDisprovedGlobalNotificationsCannotReturnToSession(t *testing.T) {
	source, err := os.ReadFile("main.go")
	if err != nil {
		t.Fatal(err)
	}
	for _, forbidden := range [][]byte{[]byte("send(0, 173")} {
		if bytes.Contains(source, forbidden) {
			t.Fatalf("disproved global notification restored: %s", forbidden)
		}
	}
}
