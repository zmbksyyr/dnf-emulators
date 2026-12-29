package quest

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"dnflocal/internal/world"
	"encoding/binary"
	"encoding/hex"
	"fmt"
	"path/filepath"
	"testing"
)

func TestRogerDeliveryRequiresMaterialsAndNPCAndConsumesOnce(t *testing.T) {
	const hash = "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07"
	c, e := catalog.LoadStarter("../../../data/catalog/starter.json", hash)
	if e != nil {
		t.Fatal(e)
	}
	g, e := catalog.LoadGameplay("../../../data/catalog/gameplay-quest-v105.json", hash)
	if e != nil {
		t.Fatal(e)
	}
	q, e := catalog.LoadQuests("../../../data/catalog/quests.json")
	if e != nil {
		t.Fatal(e)
	}
	wc, e := catalog.LoadWorld("../../../data/catalog/world.json")
	if e != nil {
		t.Fatal(e)
	}
	ctx := context.Background()
	s, e := characters.Open(filepath.Join(t.TempDir(), "delivery.sqlite"))
	if e != nil {
		t.Fatal(e)
	}
	defer s.Close()
	if e = s.OpenGameplay(ctx); e != nil {
		t.Fatal(e)
	}
	if e = s.OpenQuests(ctx); e != nil {
		t.Fatal(e)
	}
	role, e := s.Create(ctx, "RogerTest", 11, make([]byte, 12))
	if e != nil {
		t.Fatal(e)
	}
	role.Level = 17
	if _, _, e = s.AddExperience(ctx, role.ID, "test-level", g.ExperienceForLevel(17), g.Level); e != nil {
		t.Fatal(e)
	}
	if e = s.AcceptQuest(ctx, role.ID, 3172, hash, 0); e != nil {
		t.Fatal(e)
	}
	if _, e = s.FinishQuest(ctx, role.ID, 3172, hash, catalog.QuestReward{}, g.Level); e != nil {
		t.Fatal(e)
	}
	w := world.Session{Catalog: &wc, Store: s, Role: role, Position: characters.Position{Town: 38, Area: 1}}
	session := Session{Catalog: &q, Starter: &c, Gameplay: &g, Store: s, Role: role, World: &w}
	accept := binary.LittleEndian.AppendUint16([]byte{31, 0}, 3173)
	if _, e = session.Handle(31, accept); e != nil {
		t.Fatal(e)
	}
	materials, npc, e := catalog.QuestDelivery(q.Quests[3173])
	if e != nil || npc != 29 {
		t.Fatal(materials, npc, e)
	}
	finish := binary.LittleEndian.AppendUint16([]byte{34, 0}, 3173)
	finish = append(finish, 255, 255, 0, 0, 255, 255)
	if _, e = session.Handle(34, finish); e == nil {
		t.Fatal("missing NPC/materials accepted")
	}
	for _, m := range materials {
		if _, e = s.GrantBagItem(ctx, role.ID, fmt.Sprintf("fixture:%d", m.Template), m.Template, m.Amount, 0, "[quest]"); e != nil {
			t.Fatal(e)
		}
	}
	if _, e = session.Handle(34, finish); e == nil {
		t.Fatal("wrong NPC area accepted")
	}
	found := false
	for _, a := range wc.Areas {
		w.Position.Town, w.Position.Area = a.Town, a.Area
		if session.HasNPC(npc) {
			found = true
			break
		}
	}
	if !found {
		t.Fatal("source NPC missing")
	}
	if e = session.SettlePosition(); e != nil {
		t.Fatal(e)
	}
	states, e := s.Quests(ctx, role.ID, hash)
	if e != nil {
		t.Fatal(e)
	}
	ready := false
	for _, state := range states {
		if state.ID == 3173 && state.Remaining == 0 {
			ready = true
		}
	}
	if !ready {
		t.Fatal("arrival with materials did not make quest deliverable")
	}
	trigger, _ := hex.DecodeString("2100650c100000000000000000000000")
	progress, e := session.Handle(33, trigger)
	if e != nil {
		t.Fatal("captured delivery progress", e)
	}
	if len(progress) == 0 || progress[0].ID != 33 || progress[0].Kind != 1 || len(progress[0].Body) != 7 {
		t.Fatal("missing native progress acknowledgement")
	}
	if _, e = session.Handle(34, finish); e != nil {
		t.Fatal(e)
	}
	if _, e = session.Handle(34, finish); e != nil {
		t.Fatal("receipt replay", e)
	}
	items, e := s.Items(ctx, role.ID)
	if e != nil {
		t.Fatal(e)
	}
	for _, i := range items {
		for _, m := range materials {
			if i.Template == m.Template {
				t.Fatal("material not consumed")
			}
		}
	}
}
