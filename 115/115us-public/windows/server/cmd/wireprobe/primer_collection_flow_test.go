package main

import (
	"dfolan/internal/catalog"
	"dfolan/internal/database"
	"dfolan/internal/game/protocol"
	"dfolan/internal/inventory"
	"encoding/binary"
	"encoding/json"
	"testing"
)

func TestPrimerCollectionLoginLegacyAndSaved(t *testing.T) {
	rules := &catalog.PrimerCollectionRules{Maximum: 1000}
	for i := 0; i < 13; i++ {
		rules.Groups = append(rules.Groups, catalog.PrimerCollectionGroup{Piece: uint32(500 + i)})
	}
	role := database.Character{State: json.RawMessage(`{"future":7}`)}
	body, err := primerCollectionEntryPayload(role, rules)
	if err != nil || len(body) != 104 || binary.LittleEndian.Uint32(body) != 500 || binary.LittleEndian.Uint32(body[4:]) != 0 {
		t.Fatalf("legacy snapshot %x %v", body, err)
	}
	role.State, err = inventory.SavePrimerCollection(role.State, inventory.PrimerCollection{Version: 1, Counts: map[uint32]uint32{503: 19}})
	if err != nil {
		t.Fatal(err)
	}
	body, err = primerCollectionEntryPayload(role, rules)
	if err != nil || binary.LittleEndian.Uint32(body[28:]) != 19 {
		t.Fatalf("saved snapshot %x %v", body, err)
	}
	if !observedGameRequest(protocol.PrimerCraftOpcode) || !observedGameRequest(protocol.PrimerExchangeOpcode) {
		t.Fatal("commands disappear after initial capture window")
	}
	rules.Groups = rules.Groups[:12]
	if _, err = primerCollectionEntryPayload(role, rules); err == nil {
		t.Fatal("accepted incompatible snapshot size")
	}
}
