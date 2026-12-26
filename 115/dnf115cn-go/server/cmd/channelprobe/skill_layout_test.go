package main

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
	"encoding/hex"
	"path/filepath"
	"testing"
)

func TestCapturedSkillDragPersistsForEveryProfession(t *testing.T) {
	const hash = "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07"
	c, e := catalog.LoadStarter("../../../data/catalog/starter.json", hash)
	if e != nil {
		t.Fatal(e)
	}
	h, e := catalog.LoadHotbar("../../configs/initial-hotbar.json", hash)
	if e != nil {
		t.Fatal(e)
	}
	captured, _ := hex.DecodeString("000004ffffffff1dbd8a4e0000000000")
	for _, p := range c.Professions {
		t.Run(p.Job, func(t *testing.T) {
			ctx := context.Background()
			path := filepath.Join(t.TempDir(), "role.db")
			s, e := characters.Open(path)
			if e != nil {
				t.Fatal(e)
			}
			defer func() { s.Close() }()
			r, e := s.Create(ctx, "DragTest", p.ID, make([]byte, 12))
			if e != nil {
				t.Fatal(e)
			}
			state, e := s.EnsureInitial(ctx, r, c)
			if e != nil {
				t.Fatal(e)
			}
			before, e := entrySkillTrees(p, state, h, characters.SkillLayout{})
			if e != nil {
				t.Fatal(e)
			}
			after, ack, e := changeSkillSlots(p, before, captured)
			if e != nil {
				t.Fatal(e)
			}
			if hex.EncodeToString(ack) != "01000004" {
				t.Fatal("wrong native acknowledgement", ack)
			}
			if e = s.SaveSkillLayout(ctx, r.ID, hash, storedSkillLayout(after)); e != nil {
				t.Fatal(e)
			}
			s.Close()
			s, e = characters.Open(path)
			if e != nil {
				t.Fatal(e)
			}
			saved, e := s.LoadSkillLayout(ctx, r.ID, hash)
			if e != nil {
				t.Fatal(e)
			}
			restored, e := entrySkillTrees(p, state, h, saved)
			if e != nil {
				t.Fatal(e)
			}
			find := func(rows []gamewire.Skill, id uint16) gamewire.Skill {
				for _, sk := range rows {
					if sk.ID == id {
						return sk
					}
				}
				return gamewire.Skill{}
			}
			if find(restored[0], 169).Slot != 4 || find(restored[1], 169).Slot != 0 {
				t.Fatal("layout reset or other tree changed", restored)
			}
			for tree, rows := range before {
				if len(rows) != len(restored[tree]) {
					t.Fatal("drag changed learned skill count")
				}
				for _, sk := range rows {
					if find(restored[tree], sk.ID).Level != sk.Level {
						t.Fatal("drag changed level")
					}
				}
			}
			swap := append([]byte(nil), captured...)
			swap[1], swap[2] = 4, 2
			swapped, _, e := changeSkillSlots(p, restored, swap)
			if e != nil {
				t.Fatal(e)
			}
			if find(swapped[0], 169).Slot != 2 || find(swapped[0], 190).Slot != 4 {
				t.Fatal("occupied shortcut exchange failed")
			}
			if _, e = s.LoadSkillLayout(ctx, r.ID, "different-source"); e == nil {
				t.Fatal("cross-PVF layout accepted")
			}
		})
	}
}
func TestSkillDragRefusesMalformedAndPassiveRequests(t *testing.T) {
	const hash = "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07"
	c, e := catalog.LoadStarter("../../../data/catalog/starter.json", hash)
	if e != nil {
		t.Fatal(e)
	}
	p, _ := c.Profession(0)
	tree := [2][]gamewire.Skill{{{ID: 174, Level: 1, Slot: 14}, {ID: 169, Level: 1, Slot: 0}}}
	for _, hexData := range []string{"000e00ffffffff000000000000000000", "020004ffffffff000000000000000000", "00000400000000000000000000000000", "000004ff"} {
		b, _ := hex.DecodeString(hexData)
		if _, _, e := changeSkillSlots(p, tree, b); e == nil {
			t.Fatal("invalid move accepted", hexData)
		}
	}
	if tree[0][0].Slot != 14 || tree[0][1].Slot != 0 {
		t.Fatal("failed move mutated live state")
	}
}
