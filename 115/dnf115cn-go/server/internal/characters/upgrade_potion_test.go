package characters

import (
	"context"
	"strings"
	"testing"
)

func TestUpgradePotionPersistenceCooldownAndTimers(t *testing.T) {
	ctx := context.Background()
	s, err := Open(":memory:", Policy{InitialFatigue: 156})
	if err != nil {
		t.Fatal(err)
	}
	defer s.Close()
	if err := s.OpenGameplay(ctx); err != nil {
		t.Fatal(err)
	}
	if err := s.OpenUpgradePotionState(ctx); err != nil {
		t.Fatal(err)
	}
	role, err := s.Create(ctx, "PotionTest", 0, make([]byte, 10))
	if err != nil {
		t.Fatal(err)
	}
	if _, err := s.db.ExecContext(ctx, `INSERT INTO stackable_items(character_id,slot,template,quantity) VALUES(?,72,10004744,2),(?,73,10004745,1)`, role.ID, role.ID); err != nil {
		t.Fatal(err)
	}
	now := int64(1_000_000)
	used, err := s.UseUpgradePotion(ctx, UpgradePotionUse{Role: role.ID, Slot: 72, Template: 10004744, Mode: 0, Group: 351, Bonus: 3000, DurationMs: 180000, NowMs: now})
	if err != nil {
		t.Fatal(err)
	}
	if used.Quantity != 1 {
		t.Fatalf("remaining usual potion = %+v", used)
	}
	eff, ok, err := s.ActiveUpgradePotion(ctx, role.ID, 0, now+1000)
	if err != nil || !ok {
		t.Fatalf("active effect ok=%v err=%v", ok, err)
	}
	if eff.Item != 10004744 || eff.Bonus != 3000 || eff.Group != 351 || eff.DurationMs != 180000 || eff.UntilMs != now+180000 {
		t.Fatalf("active effect = %+v", eff)
	}
	if got := eff.RemainingSeconds(now + 1000); got != 179 {
		t.Fatalf("remaining seconds = %d, want 179", got)
	}
	if _, err := s.UseUpgradePotion(ctx, UpgradePotionUse{Role: role.ID, Slot: 72, Template: 10004744, Mode: 0, Group: 351, Bonus: 3000, DurationMs: 180000, NowMs: now + 1000}); err == nil || !strings.Contains(err.Error(), "already active") {
		t.Fatalf("overlapping same-mode use err=%v", err)
	}
	// Different mode can be active concurrently.
	if _, err := s.UseUpgradePotion(ctx, UpgradePotionUse{Role: role.ID, Slot: 73, Template: 10004745, Mode: 1, Group: 352, Bonus: 3000, DurationMs: 180000, NowMs: now + 1000}); err != nil {
		t.Fatal(err)
	}
	effects, err := s.UpgradePotionEffects(ctx, role.ID, now+1000)
	if err != nil || len(effects) != 2 || effects[0].Mode != 0 || effects[1].Mode != 1 || effects[0].Item != 10004744 || effects[1].Item != 10004745 {
		t.Fatalf("effects = %+v err=%v", effects, err)
	}
	// After the usual duration the usual effect/group cooldown expires; the
	// amplify effect armed at now+1000 remains active.
	if _, ok, err := s.ActiveUpgradePotion(ctx, role.ID, 0, now+180000); err != nil || ok {
		t.Fatalf("expired usual effect ok=%v err=%v", ok, err)
	}
	if _, err := s.UseUpgradePotion(ctx, UpgradePotionUse{Role: role.ID, Slot: 72, Template: 10004744, Mode: 0, Group: 351, Bonus: 3000, DurationMs: 180000, NowMs: now + 180000}); err != nil {
		t.Fatal(err)
	}
	items, err := s.Items(ctx, role.ID)
	if err != nil {
		t.Fatal(err)
	}
	if _, ok := findTestSlot(items, 72); ok {
		t.Fatalf("last potion slot still present: %+v", items)
	}
	// Duplicate active effect rows for one mode fail closed.
	if _, err := s.db.ExecContext(ctx, `INSERT INTO character_item_cooldown(character_id,cooldown_key,until_ms) VALUES(?,?,?)`,
		role.ID, UpgradePotionCooldownKey(0, 10004744, 999, 3000, 180000), now+900000); err != nil {
		t.Fatal(err)
	}
	// Expire the previous normal effect first by adding a new one at a far time
	// is not needed: insert second overlapping row with until > query time.
	if _, err := s.db.ExecContext(ctx, `INSERT INTO character_item_cooldown(character_id,cooldown_key,until_ms) VALUES(?,?,?)`,
		role.ID, UpgradePotionCooldownKey(0, 10004744, 998, 3000, 180000), now+850000); err != nil {
		t.Fatal(err)
	}
	if _, _, err := s.ActiveUpgradePotion(ctx, role.ID, 0, now+800000); err == nil || !strings.Contains(err.Error(), "multiple active") {
		t.Fatalf("overlap guard err=%v", err)
	}
}

func findTestSlot(items []Item, slot uint16) (Item, bool) {
	for _, it := range items {
		if it.Space == 0 && it.ID == 0 && it.Slot == slot {
			return it, true
		}
	}
	return Item{}, false
}
