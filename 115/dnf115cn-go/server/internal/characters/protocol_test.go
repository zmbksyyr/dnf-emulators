package characters

import (
	"bytes"
	"encoding/binary"
	"testing"
)

func TestArcherRosterRegression(t *testing.T) {
	r := Role{Slot: 0, Name: "LocalTest01", Profession: 16, Growth: 1, Level: 1, Fatigue: 156}
	b, e := List([]Role{r})
	if e != nil {
		t.Fatal(e)
	}
	off := 15 + 2 + 4 + len(r.Name)
	if !bytes.Equal(b[off:off+2], []byte{0, 0}) {
		t.Fatal("missing nested metadata fields")
	}
	off += 2
	// Native 145a92e5d/e75/eb0: profession, growth byte, level.
	if !bytes.Equal(b[off:off+5], []byte{16, 1, 1, 0, 0}) {
		t.Fatalf("wrong Archer prefix %x", b[off:off+5])
	}
	// Native final two words are followed by DWORD + byte and list tail.
	if binary.LittleEndian.Uint16(b[len(b)-19:]) != 156 || binary.LittleEndian.Uint16(b[len(b)-17:]) != 0 {
		t.Fatal("fatigue fields misplaced")
	}
}

func TestRosterDisplaysRemainingFatigue(t *testing.T) {
	base := Role{Slot: 0, Name: "FatigueDisplay", Profession: 0, Growth: 1, Level: 15, Fatigue: 156, FatigueUsed: 12}
	full, err := List([]Role{base})
	if err != nil {
		t.Fatal(err)
	}
	base.FatigueUsed = 0
	unused, err := List([]Role{base})
	if err != nil {
		t.Fatal(err)
	}
	if len(full) != len(unused) {
		t.Fatal("fatigue changed roster shape")
	}
	found := false
	for index := 0; index+1 < len(full); index++ {
		if binary.LittleEndian.Uint16(full[index:index+2]) == 144 && binary.LittleEndian.Uint16(unused[index:index+2]) == 156 {
			found = true
			break
		}
	}
	if !found {
		t.Fatal("roster did not replace limit with remaining fatigue")
	}
}

func TestRosterUsesExactClientThirtyTwoSlotCapacity(t *testing.T) {
	b := EmptyList()
	if got := binary.LittleEndian.Uint16(b[3:5]); got != CurrentClientCharacterSlots {
		t.Fatalf("slot total=%d", got)
	}
	if got := binary.LittleEndian.Uint16(b[5:7]); got != CurrentClientCharacterSlots {
		t.Fatalf("slot base=%d", got)
	}
}

func TestRosterEnablesBothCurrentSelectionPresentationBits(t *testing.T) {
	role := Role{Slot: 0, Name: "DisplayBits", Profession: 0, Growth: 1, Level: 15, Fatigue: 156}
	body, err := List([]Role{role})
	if err != nil {
		t.Fatal(err)
	}
	rowStart := 15
	if got := body[rowStart+47+len(role.Name)]; got != currentClientSelectDisplayStateBits {
		t.Fatalf("display bits=%02x", got)
	}
}

func TestRosterCarriesPersistedWornWeaponAppearance(t *testing.T) {
	role := Role{Slot: 0, Name: "WornWeapon", Profession: 0, Growth: 1, Level: 15, Fatigue: 156,
		Worn: []Item{{Space: 3, Slot: 12, Template: 101040191}}}
	body, err := List([]Role{role})
	if err != nil {
		t.Fatal(err)
	}
	countOffset := 15 + 2 + 4 + len(role.Name) + 2 + 5
	if body[countOffset] != 1 {
		t.Fatalf("roster equipment count=%d", body[countOffset])
	}
	row := body[countOffset+1 : countOffset+36]
	if row[0] != 12 || binary.LittleEndian.Uint32(row[1:5]) != 101040191 {
		t.Fatalf("roster weapon row=%x", row)
	}
}

func TestRosterStandingFieldDoesNotOverwriteAvatarTemplate(t *testing.T) {
	role := Role{Slot: 0, Name: "WornAvatar", Profession: 11, Growth: 5, Level: 16, Fatigue: 156, StandSlot: 1, Worn: []Item{
		{Space: 3, Slot: 3, Template: 412500081},
		{Space: 3, Slot: 8, Template: 412580072},
		{Space: 3, Slot: 10, Template: 412600242},
	}}
	body, err := List([]Role{role})
	if err != nil {
		t.Fatal(err)
	}
	countOffset := 15 + 2 + 4 + len(role.Name) + 2 + 5
	if body[countOffset] != 3 {
		t.Fatalf("roster avatar count=%d", body[countOffset])
	}
	weaponRow := countOffset + 1 + 2*35
	if got := binary.LittleEndian.Uint32(body[weaponRow+1 : weaponRow+5]); got != 412600242 {
		t.Fatalf("weapon avatar template=%d, want 412600242", got)
	}
	standingOffset := 15 + 88 + len(role.Name) + 3*35
	if body[standingOffset] != role.StandSlot {
		t.Fatalf("standing slot byte=%d at offset=%d, want %d", body[standingOffset], standingOffset, role.StandSlot)
	}
}
