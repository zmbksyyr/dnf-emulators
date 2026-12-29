package quest

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
	"dnflocal/internal/pvf"
	"encoding/binary"
	"path/filepath"
	"testing"
)

func TestNoConditionsQuestCanCompleteWithoutFabricatedNPCProgress(t *testing.T) {
	const hash = "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07"
	c, e := catalog.LoadStarter("../../../data/catalog/starter.json", hash)
	if e != nil {
		t.Fatal(e)
	}
	g, e := catalog.LoadGameplay("../../../data/catalog/gameplay-quest-v105.json", hash)
	if e != nil {
		t.Fatal(e)
	}
	q := catalog.QuestDefinition{ID: 1, MinimumLevel: 1, MaximumLevel: 10000, ExposedByNPC: -1, Kind: "[no conditions]", Script: catalog.Script{Cells: []pvf.Token{{Type: 3, Text: "[reward type]"}, {Type: 6, Text: "[none]"}}}}
	qc := catalog.QuestCatalog{Source: c.Source, Quests: map[uint32]catalog.QuestDefinition{1: q}}
	ctx := context.Background()
	st, e := characters.Open(filepath.Join(t.TempDir(), "empty.sqlite"))
	if e != nil {
		t.Fatal(e)
	}
	defer st.Close()
	if e = st.OpenGameplay(ctx); e != nil {
		t.Fatal(e)
	}
	if e = st.OpenQuests(ctx); e != nil {
		t.Fatal(e)
	}
	role, e := st.Create(ctx, "NoCondition", 0, make([]byte, 12))
	if e != nil {
		t.Fatal(e)
	}
	s := Session{Catalog: &qc, Starter: &c, Gameplay: &g, Store: st, Role: role}
	p, e := s.Handle(31, []byte{31, 0, 1, 0})
	if e != nil {
		t.Fatal(e)
	}
	if binary.LittleEndian.Uint32(p[0].Body[3:7]) != 0 {
		t.Fatal("no-condition quest fabricated one remaining objective")
	}
	finish := []byte{34, 0, 1, 0, 255, 255, 0, 0, 255, 255}
	if _, e = s.Handle(34, finish); e != nil {
		t.Fatal(e)
	}
	states, e := st.Quests(ctx, role.ID, hash)
	if e != nil || states[0].Status != "completed" {
		t.Fatal(states, e)
	}
	if len(gamewire.CompletedQuests(states)) != 8 {
		t.Fatal("completion restore missing")
	}
}
