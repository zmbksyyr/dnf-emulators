package quest

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"encoding/binary"
	"fmt"
	"path/filepath"
	"testing"
)

func TestAllFourExpertEntryQuestsConsumeAndPersist(t *testing.T) {
	const hash = "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07"
	c, e := catalog.LoadStarter("../../../data/catalog/starter.json", hash)
	if e != nil {
		t.Fatal(e)
	}
	g, e := catalog.LoadGameplay("../../../data/catalog/gameplay-quest-v113.json", hash)
	if e != nil {
		t.Fatal(e)
	}
	qc, e := catalog.LoadQuests("../../../data/catalog/quests.json")
	if e != nil {
		t.Fatal(e)
	}
	experts, e := catalog.LoadExpertJobs("../../../data/catalog/expert-jobs-v121.json", hash)
	if e != nil {
		t.Fatal(e)
	}
	for _, id := range []uint16{2702, 2708, 2710, 2712} {
		t.Run(fmt.Sprint(id), func(t *testing.T) {
			path := filepath.Join(t.TempDir(), "expert.db")
			s, e := characters.Open(path)
			if e != nil {
				t.Fatal(e)
			}
			defer func() { s.Close() }()
			ctx := context.Background()
			for _, open := range []func(context.Context) error{s.OpenGameplay, s.OpenQuests} {
				if e = open(ctx); e != nil {
					t.Fatal(e)
				}
			}
			r, e := s.Create(ctx, "Expert", 11, make([]byte, 12))
			if e != nil {
				t.Fatal(e)
			}
			r.Level = 20
			if _, _, e = s.AddExperience(ctx, r.ID, "fixture-level", g.ExperienceForLevel(20), g.Level); e != nil {
				t.Fatal(e)
			}
			session := Session{ExpertJobs: &experts, Store: s, Role: r, Starter: &c, Gameplay: &g, Catalog: &qc}
			accept := binary.LittleEndian.AppendUint16([]byte{31, 0}, id)
			if _, e = session.Handle(31, accept); e != nil {
				t.Fatal(e)
			}
			finish := append(binary.LittleEndian.AppendUint16([]byte{34, 0}, id), 255, 255, 0, 0, 255, 255)
			if _, e = session.Handle(34, finish); e == nil {
				t.Fatal("missing materials accepted")
			}
			state, e := s.ExpertJob(ctx, r.ID)
			if e != nil || state.Type != 0 {
				t.Fatal(state, e)
			}
			materials, _, e := catalog.QuestDelivery(qc.Quests[uint32(id)])
			if e != nil {
				t.Fatal(e)
			}
			for _, m := range materials {
				if _, e = s.GrantBagItem(ctx, r.ID, fmt.Sprint(m.Template), m.Template, m.Amount+1, 0, "[material]"); e != nil {
					t.Fatal(e)
				}
			}
			packets, e := session.Handle(34, finish)
			if e != nil {
				t.Fatal(e)
			}
			if len(packets) < 3 || packets[0].ID != 2 || packets[1].ID != 205 || packets[2].ID != 34 {
				t.Fatal("missing expert initialization before completion")
			}
			state, e = s.ExpertJob(ctx, r.ID)
			if e != nil || state.Type == 0 || state.Level != 1 {
				t.Fatal(state, e)
			}
			if len(state.Skills) == 0 {
				t.Fatal("expert skill absent")
			}
			learned, err := s.LoadLearnedSkills(ctx, r.ID, hash)
			if err != nil {
				t.Fatal(err)
			}
			for _, tree := range learned {
				found := false
				for _, sk := range tree {
					found = found || sk.ID == state.Skills[0].ID && sk.Level == state.Skills[0].Level && sk.Spent == 0
				}
				if !found {
					t.Fatal("expert skill not committed")
				}
			}
			if _, e = session.Handle(34, finish); e != nil {
				t.Fatal("receipt replay", e)
			}
			items, e := s.Items(ctx, r.ID)
			if e != nil {
				t.Fatal(e)
			}
			for _, m := range materials {
				var total uint32
				for _, item := range items {
					if item.Template == m.Template {
						total += item.Quantity
					}
				}
				if total != 1 {
					t.Fatal("material debit", m, total)
				}
			}
			s.Close()
			s, e = characters.Open(path)
			if e != nil {
				t.Fatal(e)
			}
			restored, e := s.ExpertJob(ctx, r.ID)
			if e != nil || restored.Type != state.Type {
				t.Fatal("reopen", restored, e)
			}
			session.Store = s
			other := uint16(2702)
			if other == id {
				other = 2712
			}
			if _, e = session.Handle(31, binary.LittleEndian.AppendUint16([]byte{31, 0}, other)); e == nil {
				t.Fatal("second profession accepted")
			}
		})
	}
}

func TestExpertEntryQuestsAreVisibleFromCurrentPVF(t *testing.T) {
	const hash = "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07"
	c, err := catalog.LoadStarter("../../../data/catalog/starter.json", hash)
	if err != nil {
		t.Fatal(err)
	}
	g, err := catalog.LoadGameplay("../../../data/catalog/gameplay-quest-v113.json", hash)
	if err != nil {
		t.Fatal(err)
	}
	qc, err := catalog.LoadQuests("../../../data/catalog/quests.json")
	if err != nil {
		t.Fatal(err)
	}
	experts, err := catalog.LoadExpertJobs("../../../data/catalog/expert-jobs-v121.json", hash)
	if err != nil {
		t.Fatal(err)
	}
	path := filepath.Join(t.TempDir(), "expert-visible.db")
	s, err := characters.Open(path)
	if err != nil {
		t.Fatal(err)
	}
	defer s.Close()
	ctx := context.Background()
	for _, open := range []func(context.Context) error{s.OpenGameplay, s.OpenQuests} {
		if err = open(ctx); err != nil {
			t.Fatal(err)
		}
	}
	r, err := s.Create(ctx, "ExpertVisible", 11, make([]byte, 12))
	if err != nil {
		t.Fatal(err)
	}
	if _, _, err = s.AddExperience(ctx, r.ID, "fixture-level", g.ExperienceForLevel(20), g.Level); err != nil {
		t.Fatal(err)
	}
	r.Level = 20
	session := Session{ExpertJobs: &experts, Store: s, Role: r, Starter: &c, Gameplay: &g, Catalog: &qc}
	got := map[uint32]bool{}
	for _, id := range session.Available(nil) {
		got[id] = true
	}
	for _, id := range []uint32{2702, 2708, 2710, 2712} {
		if !got[id] {
			t.Fatalf("PVF expert entry quest %d is not visible", id)
		}
	}
}
