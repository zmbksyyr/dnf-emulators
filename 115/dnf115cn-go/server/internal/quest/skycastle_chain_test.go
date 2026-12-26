package quest

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"encoding/binary"
	"path/filepath"
	"testing"
)

func TestSkycastle3169Through3171AcceptClearRewardAndNext(t *testing.T) {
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
	d, e := catalog.LoadDungeons("../../../data/catalog/quest-dungeons-v105.json", hash)
	if e != nil {
		t.Fatal(e)
	}
	ctx := context.Background()
	st, e := characters.Open(filepath.Join(t.TempDir(), "chain.sqlite"))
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
	role, e := st.Create(ctx, "SkyChain", 11, make([]byte, 12))
	if e != nil {
		t.Fatal(e)
	}
	if _, _, e = st.AddExperience(ctx, role.ID, "test-level", g.ExperienceForLevel(17), g.Level); e != nil {
		t.Fatal(e)
	}
	role.Level = 17
	// Synthetic prerequisite receipt only in this temporary test DB.
	if e = st.AcceptQuest(ctx, role.ID, 21094, hash, 0); e != nil {
		t.Fatal(e)
	}
	if _, e = st.FinishQuest(ctx, role.ID, 21094, hash, catalog.QuestReward{}, g.Level); e != nil {
		t.Fatal(e)
	}
	s := Session{Catalog: &q, Starter: &c, Gameplay: &g, Dungeons: &d, Store: st, Role: role}
	for _, id := range []uint16{3169, 3170, 3171} {
		def := q.Quests[uint32(id)]
		request := binary.LittleEndian.AppendUint16([]byte{31, 0}, id)
		if _, e = s.Handle(31, request); e != nil {
			t.Fatalf("accept %d: %v", id, e)
		}
		if _, e = s.NextClearMapDungeon(0); e != nil {
			t.Fatalf("maze %d: %v", id, e)
		}
		finish := binary.LittleEndian.AppendUint16([]byte{34, 0}, id)
		finish = append(finish, 255, 255, 0, 0, 255, 255)
		if _, e = s.Handle(34, finish); e == nil {
			t.Fatalf("quest %d completed without clear", id)
		}
		if e = s.ClearMap(uint32(def.ObjectiveCells[0].Value)); e != nil {
			t.Fatal(e)
		}
		if _, e = s.Handle(34, finish); e != nil {
			t.Fatalf("finish %d: %v", id, e)
		}
		before, _ := st.Items(ctx, role.ID)
		if _, e = s.Handle(34, finish); e != nil {
			t.Fatal(e)
		}
		after, _ := st.Items(ctx, role.ID)
		if len(before) != len(after) {
			t.Fatal("replayed reward")
		}
	}
	items, e := st.Items(ctx, role.ID)
	if e != nil {
		t.Fatal(e)
	}
	found := false
	for _, i := range items {
		if i.Template == 10164787 {
			found = true
			if i.Slot < 177 || i.Slot > 232 {
				t.Fatal("story reward not on quest page")
			}
		}
	}
	if !found {
		t.Fatal("story reward absent")
	}
}
