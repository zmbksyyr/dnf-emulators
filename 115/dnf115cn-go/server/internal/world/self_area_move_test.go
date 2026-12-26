package world

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"encoding/hex"
	"testing"
)

func selfAreaTestSession(t *testing.T, x, y uint16) (*Session, *characters.Store) {
	t.Helper()
	store, err := characters.Open(":memory:")
	if err != nil {
		t.Fatal(err)
	}
	if err = store.OpenWorld(context.Background()); err != nil {
		t.Fatal(err)
	}
	role, err := store.Create(context.Background(), "SelfArea", 0, make([]byte, 12))
	if err != nil {
		t.Fatal(err)
	}
	role.Level = 1
	catalogue := catalog.WorldCatalog{Areas: map[string]catalog.WorldArea{
		catalog.AreaKey(38, 0): {
			Town: 38, Area: 0, MinimumLevel: 1, Kind: "[normal]",
			Walkable: [][4]int32{{199, 193, 700, 150}},
		},
	}}
	return &Session{Catalog: &catalogue, Store: store, Role: role, Position: characters.Position{Town: 38, Area: 0, X: 500, Y: 250}}, store
}

func Test565CurrentAreaSentinelMoveAccepted(t *testing.T) {
	session, store := selfAreaTestSession(t, 557, 210)
	defer store.Close()
	request, _ := hex.DecodeString("ffffffffffffffff2d02d2000526000000000000000000000000000000000000")
	packets, err := session.Handle(36, request)
	if err != nil {
		t.Fatal(err)
	}
	if session.Position.Town != 38 || session.Position.Area != 0 || session.Position.X != 557 || session.Position.Y != 210 {
		t.Fatal("565 sentinel same-area move did not commit", session.Position)
	}
	if len(packets) != 3 || packets[0].ID != 36 || packets[0].Kind != 1 || len(packets[0].Body) != 1 || packets[0].Body[0] != 1 {
		t.Fatal("unexpected acknowledgement/placement packets", packets)
	}
	saved, err := store.LoadPosition(context.Background(), session.Role.ID, "", characters.Position{})
	if err != nil {
		t.Fatal(err)
	}
	if saved.X != 557 || saved.Y != 210 || saved.Town != 38 || saved.Area != 0 {
		t.Fatal("565 sentinel move was not persisted", saved)
	}
}

func Test565CurrentAreaSentinelOutsideWalkableStillRejected(t *testing.T) {
	session, store := selfAreaTestSession(t, 900, 900)
	defer store.Close()
	request, _ := hex.DecodeString("ffffffffffffffff2d02d2000526000000000000000000000000000000000000")
	// Same captured bytes but the fixture only has walkable up to x=899/y=343,
	// so the real request point (557,210) must be changed to an outside point.
	request[8], request[9] = 0x84, 0x03   // x=900
	request[10], request[11] = 0x84, 0x03 // y=900
	if _, err := session.Handle(36, request); err == nil {
		t.Fatal("sentinel move outside walkable area was accepted")
	}
	if session.Position.X != 500 || session.Position.Y != 250 {
		t.Fatal("rejected sentinel move mutated position", session.Position)
	}
}
