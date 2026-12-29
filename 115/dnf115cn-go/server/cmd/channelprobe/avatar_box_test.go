package main

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"os"
	"path/filepath"
	"testing"
)

func TestCapturedAvatarBoxAllEightOptionsPersist(t *testing.T) {
	c, e := catalog.LoadAvatarBoxes("../../../data/catalog/avatar-boxes-v118.json", boosterSource)
	if e != nil {
		t.Fatal(e)
	}
	p, e := os.ReadFile("../../../runtime/play-v85-20260918-094707/game-1789742840889753600-request-58-id-160.bin.decrypted")
	if e != nil {
		t.Fatal(e)
	}
	path := filepath.Join(t.TempDir(), "avatarbox.db")
	s, e := characters.Open(path)
	if e != nil {
		t.Fatal(e)
	}
	defer func() { s.Close() }()
	ctx := context.Background()
	if e = s.OpenGameplay(ctx); e != nil {
		t.Fatal(e)
	}
	r, e := s.Create(ctx, "AvatarChoice", 11, make([]byte, 12))
	if e != nil {
		t.Fatal(e)
	}
	box, e := s.GrantBagItem(ctx, r.ID, "box", 490708161, 1, 1000, "[booster selection]")
	if e != nil {
		t.Fatal(e)
	}
	p[0] = byte(box.Slot)
	p[1] = byte(box.Slot >> 8)
	bad := append([]byte(nil), p...)
	bad[65] = 255
	if _, _, e = openAvatarBox(s, r, 490708161, bad, c); e == nil {
		t.Fatal("invalid option accepted")
	}
	used, rewards, e := openAvatarBox(s, r, 490708161, p, c)
	if e != nil || used.Quantity != 0 || len(rewards) != 8 {
		t.Fatal(used, rewards, e)
	}
	s.Close()
	s, e = characters.Open(path)
	if e != nil {
		t.Fatal(e)
	}
	items, e := s.Items(ctx, r.ID)
	if e != nil || len(items) != 8 {
		t.Fatal(items, e)
	}
	expected := []uint16{1, 1, 2, 2, 101, 6, 0, 0}
	for i, item := range items {
		if item.Space != 1 || item.Durability != expected[i] {
			t.Fatalf("selected option lost %+v", item)
		}
	}
	if _, _, e = openAvatarBox(s, r, 490708161, p, c); e == nil {
		t.Fatal("depleted box replay accepted")
	}
}
