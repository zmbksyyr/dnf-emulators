package main

import (
	"context"
	"dnflocal/internal/characters"
	"encoding/binary"
	"path/filepath"
	"testing"
)

func TestVaultUpgradeWireAndPersistence(t *testing.T) {
	ctx := context.Background()
	path := filepath.Join(t.TempDir(), "upgrade.sqlite")
	s, e := characters.Open(path, characters.Policy{InitialVaultSlots: 8})
	if e != nil {
		t.Fatal(e)
	}
	defer func() { s.Close() }()
	if e = s.OpenGameplay(ctx); e != nil {
		t.Fatal(e)
	}
	role, e := s.Create(ctx, "Vault", 0, make([]byte, 10))
	if e != nil {
		t.Fatal(e)
	}
	item, e := s.GrantBagItem(ctx, role.ID, "ticket", 2660237, 1, 0, "[etc]")
	if e != nil {
		t.Fatal(e)
	}
	p := make([]byte, 8)
	binary.LittleEndian.PutUint16(p, item.Slot)
	for _, bad := range [][]byte{nil, p[:1], append(append([]byte(nil), p[:7]...), 1)} {
		if _, e = upgradeVault55(s, role.ID, bad, false); e == nil {
			t.Fatal("bad accepted")
		}
	}
	if _, e = upgradeVault55(s, role.ID, p, true); e == nil {
		t.Fatal("dungeon accepted")
	}
	packets, e := upgradeVault55(s, role.ID, p, false)
	if e != nil {
		t.Fatal(e)
	}
	if len(packets) != 3 || packets[0].ID != 14 || packets[1].ID != 13 || packets[2].ID != 400 || packets[2].Kind != 1 || len(packets[2].Body) != 1 || packets[2].Body[0] != 1 {
		t.Fatalf("packets %+v", packets)
	}
	if b := packets[1].Body; len(b) != 5 || b[0] != 2 || binary.LittleEndian.Uint16(b[1:]) != 24 {
		t.Fatalf("vault %x", b)
	}
	if _, e = upgradeVault55(s, role.ID, p, false); e == nil {
		t.Fatal("empty slot replay accepted")
	}
	s.Close()
	s, e = characters.Open(path)
	if e != nil {
		t.Fatal(e)
	}
	capacity, _, e := s.Vault(ctx, role.ID)
	if e != nil || capacity != 24 {
		t.Fatalf("reopen %d %v", capacity, e)
	}
}
