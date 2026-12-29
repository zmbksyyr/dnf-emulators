package main

import (
	"bytes"
	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
	"encoding/binary"
	"testing"
)

func TestEquipmentRefresh565PublishesCurrentXPAndAllWornRows(t *testing.T) {
	stubWornClassifiers(t)
	const roleID int64 = 10
	attrs := map[string]float32{"[hp max]": 520, "[mp max]": 480}
	oldTrees := [2][]gamewire.Skill{
		{{ID: 169, Level: 1, Slot: 0}, {ID: 179, Level: 7, Slot: 14}},
		{{ID: 46, Level: 1, Slot: 1}},
	}
	trees := [2][]gamewire.Skill{
		{{ID: 5, Level: 3, Slot: 3}, {ID: 190, Level: 2, Slot: 2}},
		{{ID: 511, Level: 4, Slot: 16}},
	}
	entry, err := gamewire.UserInfoAddition565(uint16(roleID), attrs, oldTrees)
	if err != nil {
		t.Fatal(err)
	}
	before := append([]byte(nil), entry...)
	items := []characters.Item{
		{ID: 11, Space: 3, Slot: 3, Template: 412500081},
		{ID: 13, Space: 3, Slot: 10, Template: 412600242},
		{ID: 12, Space: 3, Slot: 12, Template: 1000, Durability: 18},
		{Space: 1, Slot: 20, Template: 412500081},
	}
	const xp uint64 = 12345
	body, err := equipmentDetailBody(entry, roleID, items, trees, xp)
	if err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(entry, before) {
		t.Fatal("565 refresh mutated cached entry template")
	}
	if !gamewire.IsEntry565ActorDetail(body) {
		t.Fatal("565 refresh output is not recognized as actor_detail565")
	}
	rows := spaceRowsFor(items, 3)
	wantSection, err := gamewire.EquipmentDetailSection(rows)
	if err != nil {
		t.Fatal(err)
	}
	if len(body) != len(entry)-15+len(wantSection) {
		t.Fatalf("refreshed body len=%d want %d", len(body), len(entry)-15+len(wantSection))
	}
	if binary.LittleEndian.Uint64(body[259:267]) != xp {
		t.Fatalf("565 refresh XP=%d want %d", binary.LittleEndian.Uint64(body[259:267]), xp)
	}
	if !bytes.Equal(body[:259], before[:259]) || !bytes.Equal(body[267:gamewire.ActorDetail565EquipmentOffset], before[267:gamewire.ActorDetail565EquipmentOffset]) {
		t.Fatal("565 refresh changed accepted state/combat blocks or envelope")
	}
	count := int(body[gamewire.ActorDetail565EquipmentOffset])
	if count != len(rows) || count != 3 {
		t.Fatalf("565 refresh equipment count=%d want 3", count)
	}
	sectionEnd := gamewire.ActorDetail565EquipmentOffset + len(wantSection)
	if !bytes.Equal(body[gamewire.ActorDetail565EquipmentOffset:sectionEnd], wantSection) {
		t.Fatal("565 refresh did not publish complete worn rows")
	}
	wantWithNewTrees, err := gamewire.UserInfoAddition565(uint16(roleID), attrs, trees)
	if err != nil {
		t.Fatal(err)
	}
	if bytes.Equal(body[sectionEnd:], before[5+369:]) {
		t.Fatal("565 refresh replayed stale entry skill pages")
	}
	if !bytes.Equal(body[sectionEnd:], wantWithNewTrees[5+369:]) {
		t.Fatal("565 refresh tail does not publish current skill trees")
	}
	if body[sectionEnd+19] != 255 || body[sectionEnd+20] != 2 || binary.LittleEndian.Uint16(body[sectionEnd+21:]) != 5 {
		t.Fatal("565 refresh lost page index or current page-0 skills")
	}
	// With no worn rows and zero XP, the base template is the exact identity.
	empty, err := equipmentDetailBody(entry, roleID, nil, oldTrees, 0)
	if err != nil || !bytes.Equal(empty, before) {
		t.Fatalf("565 empty-snapshot identity changed: err=%v", err)
	}
}

func TestEquipmentRefresh565RejectsWrongRoleAndBadRows(t *testing.T) {
	stubWornClassifiers(t)
	entry, err := gamewire.UserInfoAddition565(10, map[string]float32{"[hp max]": 520, "[mp max]": 480})
	if err != nil {
		t.Fatal(err)
	}
	for _, tc := range []struct {
		name  string
		role  int64
		items []characters.Item
	}{
		{"wrong actor", 9, nil},
		{"actor out of wire range", 65545, nil},
		{"unknown worn template", 10, []characters.Item{{Space: 3, Slot: 11, Template: 999999}}},
		{"worn slot out of bounds", 10, []characters.Item{{Space: 3, Slot: 50, Template: 1000}}},
	} {
		t.Run(tc.name, func(t *testing.T) {
			if _, err := equipmentDetailBody(entry, tc.role, tc.items, [2][]gamewire.Skill{}, 1); err == nil {
				t.Fatal("unsafe 565 refresh accepted")
			}
		})
	}
}

func TestAvatarVisualRefresh565UsesBodyAndWornWithoutLegacyAppearance(t *testing.T) {
	stubWornClassifiers(t)
	role := characters.Role{ID: 10, Name: "LocalTest", Profession: 0, Growth: 0, Level: 1, Mode: 0}
	trees := [2][]gamewire.Skill{
		{{ID: 169, Level: 1, Slot: 0}, {ID: 179, Level: 7, Slot: 14}},
		{{ID: 46, Level: 1, Slot: 1}},
	}
	entry, err := gamewire.UserInfoAddition565(10, map[string]float32{"[hp max]": 520, "[mp max]": 480}, trees)
	if err != nil {
		t.Fatal(err)
	}
	items := []characters.Item{
		{ID: 13, Space: 3, Slot: 10, Template: 412500081},
		{ID: 12, Space: 3, Slot: 12, Template: 1000, Durability: 18},
	}
	const xp uint64 = 78
	packets, err := avatarVisualRefreshPackets(role, items, entry, trees, xp)
	if err != nil {
		t.Fatal(err)
	}
	if len(packets) != 2 || packets[0].Name != "avatar_body_refreshed" || packets[0].Kind != 0 || packets[0].ID != 2 ||
		packets[1].Name != "avatar_worn_registered" || packets[1].Kind != 0 || packets[1].ID != 14 {
		t.Fatalf("wrong 565 refresh sequence: %+v", packets)
	}
	wantDetail, err := equipmentDetailBody(entry, role.ID, items, trees, xp)
	if err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(packets[0].Body, wantDetail) {
		t.Fatal("565 visual refresh body differs from complete worn snapshot")
	}
	if binary.LittleEndian.Uint64(packets[0].Body[259:267]) != xp {
		t.Fatal("565 visual refresh lost current XP")
	}
	if int(packets[0].Body[gamewire.ActorDetail565EquipmentOffset]) != len(items) {
		t.Fatal("565 visual refresh lost worn row count")
	}
	wantSection, err := gamewire.EquipmentDetailSection(spaceRowsFor(items, 3))
	if err != nil {
		t.Fatal(err)
	}
	tailStart := gamewire.ActorDetail565EquipmentOffset + len(wantSection)
	if packets[0].Body[tailStart+19] != 255 || packets[0].Body[tailStart+20] != 2 ||
		binary.LittleEndian.Uint16(packets[0].Body[tailStart+21:]) != 169 ||
		packets[0].Body[tailStart+23] != 1 {
		t.Fatal("565 visual refresh lost current learned-skill pages")
	}
	wantWorn := gamewire.SpaceItemUpdate(3, spaceRowsFor(items, 3))
	if !bytes.Equal(packets[1].Body, wantWorn) {
		t.Fatal("565 space-3 NOTI14 differs from current worn list")
	}
}
