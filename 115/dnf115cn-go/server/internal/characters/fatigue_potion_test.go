package characters

import (
	"context"
	"dnflocal/internal/catalog"
	"path/filepath"
	"testing"
	"time"
)

func TestFatiguePotionAtomicDailyPersistence(t *testing.T) {
	c, e := catalog.LoadFatiguePotions("../../../data/catalog/fatigue-potions-v112.json", "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07")
	if e != nil {
		t.Fatal(e)
	}
	p, ok := c.Items[10000541]
	if !ok || p.Amount != 30 || p.DailyUses != 1 || p.CooldownMS != 10000 {
		t.Fatal("current PVF potion missing")
	}
	ctx := context.Background()
	path := filepath.Join(t.TempDir(), "potion.db")
	policy := Policy{InitialFatigue: 156, DailyFatigueReset: &FatigueResetPolicy{Hour: 6, UTCOffsetMinutes: 480}}
	s, e := Open(path, policy)
	if e != nil {
		t.Fatal(e)
	}
	defer func() { s.Close() }()
	if e = s.OpenGameplay(ctx); e != nil {
		t.Fatal(e)
	}
	if e = s.OpenFatiguePotions(ctx); e != nil {
		t.Fatal(e)
	}
	r, e := s.Create(ctx, "Potion", 0, make([]byte, 10))
	if e != nil {
		t.Fatal(e)
	}
	if _, e = s.db.Exec(`INSERT INTO stackable_items(character_id,slot,template,quantity) VALUES(?,66,10000541,3)`, r.ID); e != nil {
		t.Fatal(e)
	}
	now := time.Now()
	if _, _, _, e = s.UseFatiguePotion(ctx, r.ID, 66, p, false, now); e == nil {
		t.Fatal("full consumed")
	}
	s.db.Exec(`UPDATE characters SET fatigue_used=50 WHERE id=?`, r.ID)
	if _, _, _, e = s.UseFatiguePotion(ctx, r.ID, 67, p, false, now); e == nil {
		t.Fatal("empty slot accepted")
	}
	item, used, limit, e := s.UseFatiguePotion(ctx, r.ID, 66, p, false, now)
	if e != nil || used != 20 || limit != 156 || item.Quantity != 2 {
		t.Fatalf("%+v %d/%d %v", item, used, limit, e)
	}
	s.Close()
	s, e = Open(path, policy)
	if e != nil {
		t.Fatal(e)
	}
	if _, _, _, e = s.UseFatiguePotion(ctx, r.ID, 66, p, false, now.Add(time.Hour)); e == nil {
		t.Fatal("daily cap lost on reopen")
	}
	later := now.Add(24 * time.Hour)
	if e = s.RefreshDailyFatigue(ctx, later); e != nil {
		t.Fatal(e)
	}
	s.db.Exec(`UPDATE characters SET fatigue_used=10 WHERE id=?`, r.ID)
	item, used, _, e = s.UseFatiguePotion(ctx, r.ID, 66, p, false, later)
	if e != nil || used != 0 || item.Quantity != 1 {
		t.Fatalf("next day %v %d %d", e, used, item.Quantity)
	}
	var count int
	s.db.QueryRow(`SELECT quantity FROM stackable_items WHERE character_id=? AND slot=66`, r.ID).Scan(&count)
	if count != 1 {
		t.Fatal("refused requests consumed items")
	}
}
