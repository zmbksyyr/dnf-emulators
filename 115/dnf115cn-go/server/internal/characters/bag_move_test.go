package characters

import (
	"context"
	"dnflocal/internal/catalog"
	"fmt"
	"path/filepath"
	"testing"
)

func TestBagMoveAllProfessionsAndRewardReceipt(t *testing.T) {
	const hash = "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07"
	g, e := catalog.LoadGameplay("../../../data/catalog/gameplay.json", hash)
	if e != nil {
		t.Fatal(e)
	}
	c, e := catalog.LoadStarter("../../../data/catalog/starter.json", hash)
	if e != nil {
		t.Fatal(e)
	}
	for _, p := range c.Professions {
		t.Run(p.Job, func(t *testing.T) {
			ctx := context.Background()
			path := filepath.Join(t.TempDir(), "bag.db")
			s, e := Open(path)
			if e != nil {
				t.Fatal(e)
			}
			defer func() { s.Close() }()
			if e = s.OpenGameplay(ctx); e != nil {
				t.Fatal(e)
			}
			r, e := s.Create(ctx, "BagTest", p.ID, make([]byte, 12))
			if e != nil {
				t.Fatal(e)
			}
			reward := g.TutorialRewards[38]
			def := g.Items[reward.Item]
			item, e := s.TutorialReward(ctx, r.ID, hash, reward.Stage, reward.Item, reward.Amount, def.StackLimit)
			if e != nil {
				t.Fatal(e)
			}
			moved, e := s.MoveBagSlots(ctx, r.ID, 4, item.Slot, 0, item.Template, 0, g)
			if e != nil {
				t.Fatal(e)
			}
			if !moved.Present[0] || moved.Present[1] || moved.Rows[0].Quantity != reward.Amount {
				t.Fatal("empty-first shortcut move", moved)
			}
			replay, e := s.TutorialReward(ctx, r.ID, hash, reward.Stage, reward.Item, reward.Amount, def.StackLimit)
			if e != nil || replay.Slot != 4 || replay.Quantity != reward.Amount {
				t.Fatal("reward receipt lost moved stack", replay, e)
			}
			if _, e = s.MoveBagSlots(ctx, r.ID, 4, 65, item.Template, 0, 0, g); e != nil {
				t.Fatal(e)
			}
			if _, e = s.MoveBagSlots(ctx, r.ID, 65, 66, item.Template, 0, 0, g); e != nil {
				t.Fatal(e)
			}
			s.Close()
			s, e = Open(path)
			if e != nil {
				t.Fatal(e)
			}
			items, e := s.Items(ctx, r.ID)
			if e != nil || len(items) != 1 || items[0].Slot != 66 || items[0].Quantity != reward.Amount {
				t.Fatal("bag placement did not survive reopen", items, e)
			}
			if _, e = s.ConsumeStackable(ctx, r.ID, 66, item.Template); e != nil {
				t.Fatal(e)
			}
			replay, e = s.TutorialReward(ctx, r.ID, hash, reward.Stage, reward.Item, reward.Amount, def.StackLimit)
			if e != nil || replay.Quantity != 0 {
				t.Fatal("spent moved medicine was regranted", replay, e)
			}
			a, e := s.Collect(ctx, r.ID, "weapon", 101010912, g.Items[101010912].Durability)
			if e != nil {
				t.Fatal(e)
			}
			b, e := s.Collect(ctx, r.ID, "ring", 400320513, g.Items[400320513].Durability)
			if e != nil {
				t.Fatal(e)
			}
			result, e := s.MoveBagSlots(ctx, r.ID, a.Slot, b.Slot, a.Template, b.Template, 1, g)
			if e != nil {
				t.Fatal(e)
			}
			if result.Rows[0].ID != b.ID || result.Rows[1].ID != a.ID {
				t.Fatal("equipment swap recreated/lost instances", result)
			}
			if _, e = s.MoveBagSlots(ctx, r.ID, a.Slot, b.Slot, a.Template, b.Template, 1, g); e == nil {
				t.Fatal("stale source/destination accepted")
			}
			if _, e = s.MoveBagSlots(ctx, r.ID, b.Slot, 3, a.Template, 0, 1, g); e == nil {
				t.Fatal("equipment inserted into potion shortcut")
			}
		})
	}
}
func TestStackWithoutSourcedLimitStillMoves(t *testing.T) {
	// 2026-09-16 实测:stackable/ptn_hplowest.stk 没有 [stack limit],旧逻辑把它当成
	// 上限 0 而拒绝一切拖动,消耗品因此完全拖不动。PVF 没写上限就不设限。
	ctx := context.Background()
	s, e := Open(filepath.Join(t.TempDir(), "nolimit.db"))
	if e != nil {
		t.Fatal(e)
	}
	defer s.Close()
	if e = s.OpenGameplay(ctx); e != nil {
		t.Fatal(e)
	}
	r, e := s.Create(ctx, "NoLimitTest", 0, make([]byte, 12))
	if e != nil {
		t.Fatal(e)
	}
	g := catalog.Gameplay{Items: map[uint32]catalog.Item{1106: {ID: 1106, Kind: "[waste]", Stackable: true}}}
	if _, e = s.db.Exec("INSERT INTO stackable_items VALUES(1,68,1106,1)"); e != nil {
		t.Fatal(e)
	}
	if _, e = s.MoveBagSlots(ctx, r.ID, 68, 66, 1106, 0, 0, g); e != nil {
		t.Fatalf("move without a sourced stack limit: %v", e)
	}
	rows, e := s.db.Query("SELECT slot, template, quantity FROM stackable_items WHERE character_id=1 ORDER BY slot")
	if e != nil {
		t.Fatal(e)
	}
	defer rows.Close()
	var got []string
	for rows.Next() {
		var slot, template, quantity int
		if e = rows.Scan(&slot, &template, &quantity); e != nil {
			t.Fatal(e)
		}
		got = append(got, fmt.Sprintf("%d/%d/%d", slot, template, quantity))
	}
	if len(got) != 1 || got[0] != "66/1106/1" {
		t.Fatalf("stack rows after move: %v", got)
	}
}

func TestStackMergeRespectsSourceCapAndRollback(t *testing.T) {
	ctx := context.Background()
	s, e := Open(filepath.Join(t.TempDir(), "merge.db"))
	if e != nil {
		t.Fatal(e)
	}
	defer s.Close()
	if e = s.OpenGameplay(ctx); e != nil {
		t.Fatal(e)
	}
	r, e := s.Create(ctx, "MergeTest", 0, make([]byte, 12))
	if e != nil {
		t.Fatal(e)
	}
	// Small synthetic PVF projection exercises a cap without live-state grants.
	g := catalog.Gameplay{Items: map[uint32]catalog.Item{100: {ID: 100, Kind: "[waste]", Stackable: true, StackLimit: 5}, 101: {ID: 101, Kind: "[waste]", Stackable: true, StackLimit: 7}}}
	if _, e = s.db.Exec("INSERT INTO stackable_items VALUES(1,3,100,3),(1,65,100,4),(1,66,101,2)"); e != nil {
		t.Fatal(e)
	}
	result, e := s.MoveBagSlots(ctx, r.ID, 3, 65, 100, 100, 0, g)
	if e != nil {
		t.Fatal(e)
	}
	if result.Amount != 1 || result.Rows[0].Quantity != 2 || result.Rows[1].Quantity != 5 {
		t.Fatal("merge exceeded source cap", result)
	}
	if _, e = s.MoveBagSlots(ctx, r.ID, 3, 65, 100, 100, 0, g); e == nil {
		t.Fatal("full stack accepted")
	}
	if _, e = s.MoveBagSlots(ctx, r.ID, 3, 66, 100, 101, 1, g); e == nil {
		t.Fatal("partial unlike-stack swap accepted")
	}
	result, e = s.MoveBagSlots(ctx, r.ID, 3, 66, 100, 101, 0, g)
	if e != nil {
		t.Fatal(e)
	}
	if result.Rows[0].Template != 101 || result.Rows[0].Quantity != 2 || result.Rows[1].Template != 100 || result.Rows[1].Quantity != 2 {
		t.Fatal("unlike stacks lost state", result)
	}
}
