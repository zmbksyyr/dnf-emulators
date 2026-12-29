package tutorial

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"encoding/binary"
	"fmt"
	"path/filepath"
	"testing"
)

func TestAllTutorialClearRewardsAndReconnectReceipt(t *testing.T) {
	const hash = "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07"
	d, e := catalog.LoadDungeons("../../../data/catalog/tutorial-dungeons.json", hash)
	if e != nil {
		t.Fatal(e)
	}
	g, e := catalog.LoadGameplay("../../../data/catalog/gameplay.json", hash)
	if e != nil {
		t.Fatal(e)
	}
	ctx := context.Background()
	store, e := characters.Open(filepath.Join(t.TempDir(), "role.db"))
	if e != nil {
		t.Fatal(e)
	}
	defer store.Close()
	if e = store.OpenGameplay(ctx); e != nil {
		t.Fatal(e)
	}
	r, e := store.Create(ctx, "ClearTest", 16, make([]byte, 12))
	if e != nil {
		t.Fatal(e)
	}
	disabled, enabled := 0, 0
	expected := uint64(0)
	for _, d := range d.Dungeons {
		if g.ClearDisabled(d) {
			disabled++
		} else {
			enabled++
			if d.ID != 100003327 && d.ID != 100005277 {
				t.Fatal("new reward profile requires review", d.ID)
			}
		}
		makeSession := func() *Session {
			return &Session{Active: true, Completed: true, Loaded: true, Role: r.ID, Actor: uint16(r.ID), Store: store, Gameplay: &g, Dungeon: d, Run: fmt.Sprintf("fixture-%d", d.ID)}
		}
		s := makeSession()
		packets, e := s.Settlement(46, make([]byte, 64))
		if e != nil {
			t.Fatal(d.ID, e)
		}
		if len(packets) != 3 || packets[0].ID != 34 || packets[1].ID != 37 || packets[2].ID != 35 {
			t.Fatal("result packet order", packets)
		}
		gain := binary.LittleEndian.Uint32(packets[2].Body)
		if g.ClearDisabled(d) && gain != 0 || !g.ClearDisabled(d) && gain == 0 {
			t.Fatal("source clear reward policy", d.ID, gain)
		}
		expected += uint64(gain)
		if _, e = s.Settlement(46, make([]byte, 64)); e != nil {
			t.Fatal(e)
		}
		if _, e = makeSession().Settlement(46, make([]byte, 64)); e != nil {
			t.Fatal(e)
		}
		total, e := store.TotalExperience(ctx, r.ID)
		if e != nil || total != expected {
			t.Fatal("clear replay credited twice", total, expected, e)
		}
	}
	if disabled != 16 || enabled != 2 {
		t.Fatal("source coverage", disabled, enabled)
	}
}
