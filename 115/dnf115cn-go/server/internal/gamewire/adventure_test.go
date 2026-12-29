package gamewire

import (
	"dnflocal/internal/characters"
	"encoding/binary"
	"testing"
)

func TestAdventureInfoCarriesClass1SuccessAndModeTwoRoster(t *testing.T) {
	body, err := AdventureInfo(9, []characters.Role{{ID: 9, Name: "666", Profession: 0, Growth: 1, Level: 15}})
	if err != nil {
		t.Fatal(err)
	}
	if len(body) != 5534 || body[0] != 1 || binary.LittleEndian.Uint32(body[1:]) != 2 || binary.LittleEndian.Uint16(body[10:]) != 9 || binary.LittleEndian.Uint32(body[12:]) != 5500 {
		t.Fatalf("adventure header=%x len=%d", body[:16], len(body))
	}
	entry := body[16 : 16+52]
	if entry[0] != 0 || entry[1] != 1 || binary.LittleEndian.Uint32(entry[4:]) != 9 || string(entry[12:15]) != "666" || entry[42] != 15 || binary.LittleEndian.Uint32(entry[48:]) != 15 {
		t.Fatalf("adventure role=%x", entry)
	}
	tail := body[16+currentAdventureRawSize:]
	if len(tail) != currentAdventureTailSize || binary.LittleEndian.Uint32(tail[0:]) != 0 || binary.LittleEndian.Uint32(tail[4:]) != 0 || binary.LittleEndian.Uint32(tail[8:]) != 0 || binary.LittleEndian.Uint16(tail[12:]) != 0 || binary.LittleEndian.Uint32(tail[14:]) != 0 {
		t.Fatalf("adventure tail=%x len=%d", tail, len(tail))
	}
}
