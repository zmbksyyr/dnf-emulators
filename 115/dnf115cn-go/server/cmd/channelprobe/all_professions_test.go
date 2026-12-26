package main

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
	"dnflocal/internal/tutorial"
	"fmt"
	"path/filepath"
	"testing"
)

func TestAllProfessionBirthEntryAndSourceRooms(t *testing.T) {
	const hash = "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07"
	base := "../../../data/catalog/all-tutorial-staged"
	c, e := catalog.LoadStarter(filepath.Join(base, "starter.json"), hash)
	if e != nil {
		t.Fatal(e)
	}
	d, e := catalog.LoadDungeons(filepath.Join(base, "tutorial-dungeons.json"), hash)
	if e != nil {
		t.Fatal(e)
	}
	g, e := catalog.LoadGameplay(filepath.Join(base, "gameplay.json"), hash)
	if e != nil {
		t.Fatal(e)
	}
	h, e := catalog.LoadHotbar("../../configs/initial-hotbar.json", hash)
	if e != nil {
		t.Fatal(e)
	}
	if len(c.Professions) != 18 || len(d.Dungeons) != 18 {
		t.Fatal("profession tutorial coverage incomplete")
	}
	for _, p := range c.Professions {
		t.Run(p.Job, func(t *testing.T) {
			ctx := context.Background()
			s, e := characters.Open(filepath.Join(t.TempDir(), "role.sqlite"), characters.Policy{InitialFatigue: 156})
			if e != nil {
				t.Fatal(e)
			}
			defer s.Close()
			if e = s.OpenGameplay(ctx); e != nil {
				t.Fatal(e)
			}
			options := make([]byte, 12)
			options[4] = 255
			for _, branch := range p.Branches {
				if branch.Index == 1 {
					options[6] = 1
					break
				}
			}
			r, e := s.Create(ctx, fmt.Sprintf("AutoJob%02d", p.ID), p.ID, options)
			if e != nil {
				t.Fatal(e)
			}
			state, e := s.EnsureInitial(ctx, r, c)
			if e != nil {
				t.Fatal(e)
			}
			bindings, err := h.Resolve(p, state.Skills)
			if err != nil {
				t.Fatal(err)
			}
			if len(bindings) > 4 {
				t.Fatal("initial hotbar exceeds four slots", bindings)
			}
			for _, slot := range bindings {
				if slot >= 4 {
					t.Fatal("unexpected G/H initial binding")
				}
			}
			if e = s.EnsureInitialEquipment(ctx, r, c, g); e != nil {
				t.Fatal(e)
			}
			items, e := s.Items(ctx, r.ID)
			if e != nil {
				t.Fatal(e)
			}
			plan, e := prepareEntry(r, state, c, h)
			if e != nil {
				t.Fatal(e)
			}
			core, late, e := splitBirthEntry(withInventory(plan, items, r.Level, 0, vaultContents{Capacity: 8}), r, state, c, h)
			if e != nil {
				t.Fatal(e)
			}
			if len(core) != 9 || len(late) != 0 {
				t.Fatalf("565 shared birth bootstrap=%d late=%d", len(core), len(late))
			}
			session, e := tutorial.New(c, d, p.ID, uint16(r.ID))
			if e != nil {
				t.Fatal(e)
			}
			if [2]byte{session.Room.X, session.Room.Y} != session.Dungeon.Start {
				t.Fatal("source first room mismatch")
			}
			for _, room := range session.Dungeon.Rooms {
				if _, e = gamewire.StartMap(room, 1); e != nil {
					t.Fatal(e)
				}
				for _, m := range room.Monsters {
					if _, ok := g.Monsters[m.Template]; !ok {
						t.Fatal("source monster not imported", m.Template)
					}
				}
			}
		})
	}
}
