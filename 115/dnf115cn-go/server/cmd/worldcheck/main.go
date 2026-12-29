package main

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
	"dnflocal/internal/quest"
	"dnflocal/internal/world"
	"encoding/binary"
	"fmt"
	"os"
	"path/filepath"
)

func main() {
	w, e := catalog.LoadWorld("../data/catalog/world.json")
	if e != nil {
		panic(e)
	}
	q, e := catalog.LoadQuests("../data/catalog/quests.json")
	if e != nil {
		panic(e)
	}
	g, e := catalog.LoadGameplay("../data/catalog/gameplay.json", w.Source.Checksum)
	if e != nil {
		panic(e)
	}
	c, e := catalog.LoadStarter("../data/catalog/starter.json", w.Source.Checksum)
	if e != nil {
		panic(e)
	}
	tmp, e := os.MkdirTemp("", "dnf-world-check-")
	if e != nil {
		panic(e)
	}
	defer os.RemoveAll(tmp)
	s, e := characters.Open(filepath.Join(tmp, "check.sqlite"), characters.Policy{InitialFatigue: 156})
	if e != nil {
		panic(e)
	}
	defer s.Close()
	ctx := context.Background()
	for _, f := range []func(context.Context) error{s.OpenGameplay, s.OpenWorld, s.OpenQuests} {
		if e = f(ctx); e != nil {
			panic(e)
		}
	}
	r, e := s.Create(ctx, "WorldCheck", 16, make([]byte, 10))
	if e != nil {
		panic(e)
	}
	ws := world.Session{Catalog: &w, Store: s, Role: r, Position: characters.Position{Town: 38, Area: 0, X: 1677, Y: 222}}
	if e = ws.Validate(ws.Position); e != nil {
		panic(e)
	}
	qs := quest.Session{Catalog: &q, Gameplay: &g, Starter: &c, Store: s, Role: r, World: &ws}
	ids := qs.Available(nil)
	found := false
	for _, id := range ids {
		if id == 3145 {
			found = true
		}
	}
	if !found {
		reward, e := catalog.QuestRewards(g.Rules["n_quest/questparameter.etc"], q.Quests[3145], 1, 16, 0, g)
		panic(fmt.Sprintf("first quest unavailable reward=%+v err=%v", reward, e))
	}
	accept := binary.LittleEndian.AppendUint16(binary.LittleEndian.AppendUint16(nil, 31), 3145)
	if _, e = qs.Handle(31, accept); e != nil {
		panic(e)
	}
	submit := []byte{34, 0, 73, 12, 255, 255, 1, 0, 255, 255, 0, 0, 0, 0, 0, 0}
	if _, e = qs.Handle(34, submit); e == nil {
		panic("unearned quest reward")
	}
	if e = qs.ClearMap(76126); e != nil {
		panic(e)
	}
	packets, e := qs.Handle(34, submit)
	if e != nil {
		panic(e)
	}
	for _, p := range packets {
		if p.ID == 34 {
			os.WriteFile("../data/cn-quest-finish-fixture.bin", p.Body, 0644)
		}
	}
	// Use actual PVF destination geometry, and exercise the CN extra u32 field.
	a := w.Areas["38/2"]
	if len(a.Walkable) == 0 {
		panic("missing destination")
	}
	rect := a.Walkable[0]
	p := make([]byte, 32)
	binary.LittleEndian.PutUint32(p, 38)
	binary.LittleEndian.PutUint32(p[4:], 2)
	binary.LittleEndian.PutUint16(p[8:], uint16(rect[0]+rect[2]/2))
	binary.LittleEndian.PutUint16(p[10:], uint16(rect[1]+rect[3]/2))
	binary.LittleEndian.PutUint32(p[13:], 38)
	if _, e = gamewire.DecodeAreaChange(p); e != nil {
		panic(e)
	}
	if _, e = ws.Handle(36, p); e != nil {
		panic(e)
	}
	saved, e := s.LoadPosition(ctx, r.ID, w.Source.Checksum, characters.Position{})
	if e != nil || saved.Area != 2 {
		panic("town position not persisted")
	}
	gold, _ := s.Gold(ctx, r.ID)
	xp, _ := s.TotalExperience(ctx, r.ID)
	fmt.Printf("PVF first quest available, incomplete submit refused, clear/finish XP=%d gold=%d; town 38/0->38/2 persisted. Client acceptance pending.\n", xp, gold)
}
