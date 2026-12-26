package main

import (
	"bytes"
	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
	"encoding/binary"
	"testing"
)

func TestEquipmentRefreshContainsWholeBodyAndCurrentProgress(t *testing.T) {
	stubWornClassifiers(t)
	stats := make([]byte, 91)
	for i := range stats {
		stats[i] = byte(i)
	}
	entry, err := gamewire.UserInfoAddition(10, stats, [2][]gamewire.Skill{{{ID: 1, Level: 1}}})
	if err != nil {
		t.Fatal(err)
	}
	items := []characters.Item{
		{Space: 3, Slot: 3, Template: 412500081},
		{Space: 3, Slot: 8, Template: 412580072},
		{Space: 3, Slot: 10, Template: 412600242},
		{Space: 3, Slot: 12, Template: 1000, Durability: 18},
		{Space: 1, Slot: 18, Template: 412600242},
	}
	trees := [2][]gamewire.Skill{{{ID: 1, Level: 3}, {ID: 49, Level: 1}}}
	body, err := equipmentDetailBody(entry, 10, items, trees, 12345)
	if err != nil {
		t.Fatal(err)
	}
	if body[363] != 4 || !bytes.Equal(body[271:362], stats) || binary.LittleEndian.Uint64(body[259:267]) != 12345 {
		t.Fatalf("equipment count/stats/current XP were not preserved")
	}
	// Independent native boundaries: three avatar rows (142 each), then
	// one normal gear row (134). Never use the producer constant here.
	for i, off := range []int{364, 506, 648, 790} {
		if body[off] != byte(items[i].Slot) || binary.LittleEndian.Uint32(body[off+1:]) != items[i].Template {
			t.Fatalf("body row %d lost at native offset %d", i, off)
		}
	}
	if binary.LittleEndian.Uint16(body[800:802]) != 18 {
		t.Fatal("normal equipment durability lost")
	}
	current, err := gamewire.UserInfoAddition(10, stats, trees)
	if err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(body[938:], current[378:]) {
		t.Fatal("refresh replayed the old entry skill tree")
	}
	if !bytes.Equal(entry[259:267], make([]byte, 8)) {
		t.Fatal("cached entry mutated")
	}
}

func TestEquipmentRefreshDoesNotHideUnrepresentableWornItems(t *testing.T) {
	stubWornClassifiers(t)
	entry, err := gamewire.UserInfoAddition(10, make([]byte, 91), [2][]gamewire.Skill{})
	if err != nil {
		t.Fatal(err)
	}
	for _, tc := range []struct {
		name  string
		role  int64
		items []characters.Item
	}{
		{"wrong actor", 9, nil},
		{"actor wraps", 65546, nil},
		{"unknown body item", 10, []characters.Item{{Space: 3, Slot: 11, Template: 999999}}},
		{"out of bounds", 10, []characters.Item{{Space: 3, Slot: 50, Template: 1000}}},
	} {
		t.Run(tc.name, func(t *testing.T) {
			if _, err := equipmentDetailBody(entry, tc.role, tc.items, [2][]gamewire.Skill{}, 0); err == nil {
				t.Fatal("unsafe partial snapshot accepted")
			}
		})
	}
	// No avatars is still a real snapshot when the last avatar was removed.
	if body, err := equipmentDetailBody(entry, 10, nil, [2][]gamewire.Skill{}, 0); err != nil || !bytes.Equal(body, entry) {
		t.Fatalf("empty equipment snapshot: err=%v", err)
	}
}

func TestAvatarVisualRefreshUpdatesBothNativeOwners(t *testing.T) {
	stubWornClassifiers(t)
	role := characters.Role{ID: 10, Name: "ca666", Profession: 11, Growth: 5, Level: 16, Mode: 5}
	entry, err := gamewire.UserInfoAddition(10, make([]byte, 91), [2][]gamewire.Skill{})
	if err != nil {
		t.Fatal(err)
	}
	for _, tc := range []struct {
		name string
		worn []characters.Item
	}{
		{"wear", []characters.Item{{Space: 3, Slot: 10, Template: 412600242}, {Space: 3, Slot: 12, Template: 1000}}},
		{"remove last avatar", []characters.Item{{Space: 1, Slot: 7, Template: 412600242}, {Space: 3, Slot: 12, Template: 1000}}},
		{"remove all", nil},
	} {
		t.Run(tc.name, func(t *testing.T) {
			packets, err := avatarVisualRefreshPackets(role, tc.worn, entry, [2][]gamewire.Skill{}, 78)
			if err != nil {
				t.Fatal(err)
			}
			if len(packets) != 3 || packets[0].ID != 2 || packets[0].Body[0] != 0 || packets[1].ID != 2 || packets[1].Body[0] != 1 || packets[2].ID != 14 {
				t.Fatalf("wrong model/body/register sequence: %+v", packets)
			}
			var worn []characters.Item
			for _, item := range tc.worn {
				if item.Space == 3 {
					worn = append(worn, item)
				}
			}
			appearance := packets[0].Body
			countOffset := 180 + len(role.Name)
			if int(appearance[countOffset]) != len(worn) || int(packets[1].Body[363]) != len(worn) {
				t.Fatal("appearance and body have different worn rows")
			}
			for i, item := range worn {
				off := countOffset + 1 + i*35
				if appearance[off] != byte(item.Slot) || binary.LittleEndian.Uint32(appearance[off+1:]) != item.Template {
					t.Fatalf("appearance row %d differs from save", i)
				}
			}
			if appearance[177+len(role.Name)] != role.Level || appearance[305+len(role.Name)+35*len(worn)] != role.Mode {
				t.Fatal("refresh lost current role level/mode")
			}
			if binary.LittleEndian.Uint64(packets[1].Body[259:267]) != 78 {
				t.Fatal("refresh lost current XP")
			}
		})
	}
	if p, err := avatarVisualRefreshPackets(role, []characters.Item{{Space: 3, Slot: 12, Template: 999999}}, entry, [2][]gamewire.Skill{}, 78); err == nil || p != nil {
		t.Fatal("partial refresh emitted for unknown equipment")
	}
}
