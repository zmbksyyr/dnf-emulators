package characters

import (
	"context"
	"dnflocal/internal/catalog"
	"path/filepath"
	"testing"
)

func TestSourceBranchWeaponRepairsOnlyInitialInstanceAndPreservesUnequippedSlot(t *testing.T) {
	const hash = "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07"
	c, e := catalog.LoadStarter("../../../data/catalog/starter.json", hash)
	if e != nil {
		t.Fatal(e)
	}
	g, e := catalog.LoadGameplay("../../../data/catalog/gameplay.json", hash)
	if e != nil {
		t.Fatal(e)
	}
	ctx := context.Background()
	s, e := Open(filepath.Join(t.TempDir(), "role.db"))
	if e != nil {
		t.Fatal(e)
	}
	defer s.Close()
	if e = s.OpenGameplay(ctx); e != nil {
		t.Fatal(e)
	}
	opt := make([]byte, 12)
	opt[4] = 255
	opt[6] = 1
	r, e := s.Create(ctx, "KatanaTest", 0, opt)
	if e != nil {
		t.Fatal(e)
	}
	if e = s.EnsureInitialEquipment(ctx, r, c, g); e != nil {
		t.Fatal(e)
	}
	var id int64
	var template uint32
	if e = s.db.QueryRow("SELECT id,template FROM items WHERE origin='initial:1:[weapon]'").Scan(&id, &template); e != nil {
		t.Fatal(e)
	}
	if template != 401040091 {
		t.Fatal("current PVF growth2 weapon not selected", template)
	}
	if _, e = s.db.Exec("UPDATE items SET template=101010912,space=0,slot=9 WHERE id=?", id); e != nil {
		t.Fatal(e)
	}
	if _, e = s.db.Exec("INSERT INTO items(character_id,space,slot,template,durability,origin) VALUES(1,0,10,101010912,10,'earned-weapon')"); e != nil {
		t.Fatal(e)
	}
	if e = s.EnsureInitialEquipment(ctx, r, c, g); e != nil {
		t.Fatal(e)
	}
	var space, slot int
	if e = s.db.QueryRow("SELECT template,space,slot FROM items WHERE id=?", id).Scan(&template, &space, &slot); e != nil {
		t.Fatal(e)
	}
	if template != 401040091 || space != 0 || slot != 9 {
		t.Fatal("migration lost original instance placement", template, space, slot)
	}
	if e = s.db.QueryRow("SELECT template FROM items WHERE origin='earned-weapon'").Scan(&template); e != nil {
		t.Fatal(e)
	}
	if template != 101010912 {
		t.Fatal("acquired weapon changed")
	}
}

func TestProgressedRoleDoesNotRegainDisassembledStarterEquipment(t *testing.T) {
	const hash = "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07"
	c, e := catalog.LoadStarter("../../../data/catalog/starter.json", hash)
	if e != nil {
		t.Fatal(e)
	}
	g, e := catalog.LoadGameplay("../../../data/catalog/gameplay.json", hash)
	if e != nil {
		t.Fatal(e)
	}
	ctx := context.Background()
	s, e := Open(filepath.Join(t.TempDir(), "progressed.db"))
	if e != nil {
		t.Fatal(e)
	}
	defer s.Close()
	if e = s.OpenGameplay(ctx); e != nil {
		t.Fatal(e)
	}
	opt := make([]byte, 12)
	opt[4], opt[6] = 255, 1
	r, e := s.Create(ctx, "Progressed", 0, opt)
	if e != nil {
		t.Fatal(e)
	}
	if e = s.EnsureInitialEquipment(ctx, r, c, g); e != nil {
		t.Fatal(e)
	}
	if _, e = s.db.Exec("DELETE FROM initial_equipment_seed_state; DELETE FROM items WHERE character_id=?; UPDATE characters SET level=14 WHERE id=?", r.ID, r.ID); e != nil {
		t.Fatal(e)
	}
	r.Level = 14
	if _, e = s.db.Exec("INSERT INTO items(character_id,space,slot,template,durability,origin) VALUES(?,3,12,401040098,48,'quest:replacement')", r.ID); e != nil {
		t.Fatal(e)
	}
	if e = s.EnsureInitialEquipment(ctx, r, c, g); e != nil {
		t.Fatal(e)
	}
	var initial, replacement int
	if e = s.db.QueryRow("SELECT count(*) FROM items WHERE character_id=? AND origin LIKE 'initial:%'", r.ID).Scan(&initial); e != nil {
		t.Fatal(e)
	}
	if e = s.db.QueryRow("SELECT count(*) FROM items WHERE character_id=? AND origin='quest:replacement'", r.ID).Scan(&replacement); e != nil {
		t.Fatal(e)
	}
	if initial != 0 || replacement != 1 {
		t.Fatalf("starter regranted=%d replacement=%d", initial, replacement)
	}
}
