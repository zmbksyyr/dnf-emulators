package database

import (
	"context"
	"fmt"
	"path/filepath"
	"sync"
	"sync/atomic"
	"testing"
	"time"
)

func wardrobeFixture(t *testing.T) *LauncherStore {
	t.Helper()
	ctx := context.Background()
	db, err := openSQLite(ctx, filepath.Join(t.TempDir(), "wardrobe.sqlite3"), 2, 5000)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { db.Close() })
	if _, err = db.Exec(`CREATE TABLE accounts(id INTEGER PRIMARY KEY);INSERT INTO accounts VALUES(1),(2),(3),(4)`); err != nil {
		t.Fatal(err)
	}
	l := &LauncherStore{db: db}
	if err = l.MigrateWardrobe(ctx); err != nil {
		t.Fatal(err)
	}
	return l
}
func wardrobeFixtureLook() WardrobeLook {
	return WardrobeLook{Source: "fixture", Profession: 0, Items: []WardrobeItem{{ID: 123, Name: "测试上衣", Part: "coat", Sets: []string{"box:456"}}}}
}
func TestWardrobeConcurrentShareQuota(t *testing.T) {
	l := wardrobeFixture(t)
	ctx := context.Background()
	cfg, err := l.WardrobeConfig(ctx)
	if err != nil {
		t.Fatal(err)
	}
	var wg sync.WaitGroup
	var success atomic.Int32
	for n := 0; n < 20; n++ {
		wg.Add(1)
		go func(n int) {
			defer wg.Done()
			if _, e := l.PublishWardrobe(ctx, 1, fmt.Sprint(n), wardrobeFixtureLook(), cfg.Revision); e == nil {
				success.Add(1)
			}
		}(n)
	}
	wg.Wait()
	if success.Load() != 10 {
		t.Fatalf("quota success=%d, want 10", success.Load())
	}
	rows, err := l.ListWardrobe(ctx, 1, "mine", -1, 0)
	if err != nil || len(rows) != 10 {
		t.Fatalf("shares=%d err=%v", len(rows), err)
	}
	if err = l.DeleteWardrobeShare(ctx, 2, rows[0].ID, false); err == nil {
		t.Fatal("cross-account deletion allowed")
	}
	if err = l.DeleteWardrobeShare(ctx, 1, rows[0].ID, false); err != nil {
		t.Fatal(err)
	}
	if _, err = l.PublishWardrobe(ctx, 1, "replacement", wardrobeFixtureLook(), cfg.Revision); err != nil {
		t.Fatal(err)
	}
}
func TestWardrobeFavoriteSnapshotAndEffectiveVotes(t *testing.T) {
	l := wardrobeFixture(t)
	ctx := context.Background()
	cfg, _ := l.WardrobeConfig(ctx)
	id, err := l.PublishWardrobe(ctx, 1, "原搭配", wardrobeFixtureLook(), cfg.Revision)
	if err != nil {
		t.Fatal(err)
	}
	if err = l.FavoriteWardrobe(ctx, 1, id, true); err == nil {
		t.Fatal("self favorite allowed")
	}
	for n := 0; n < 3; n++ {
		if err = l.FavoriteWardrobe(ctx, 2, id, true); err != nil {
			t.Fatal(err)
		}
	}
	rows, err := l.ListWardrobe(ctx, 2, "favorites", -1, 0)
	if err != nil || len(rows) != 1 || rows[0].Votes != 1 {
		t.Fatalf("favorites=%+v err=%v", rows, err)
	}
	if err = l.FavoriteWardrobe(ctx, 2, id, false); err != nil {
		t.Fatal(err)
	}
	if err = l.FavoriteWardrobe(ctx, 2, id, true); err != nil {
		t.Fatal(err)
	}
	if err = l.DeleteWardrobeShare(ctx, 1, id, false); err != nil {
		t.Fatal(err)
	}
	rows, err = l.ListWardrobe(ctx, 2, "favorites", -1, 0)
	if err != nil || len(rows) != 1 || !rows[0].Deleted || rows[0].Look.Items[0].ID != 123 {
		t.Fatalf("snapshot=%+v err=%v", rows, err)
	}
	visible, err := l.ListWardrobe(ctx, 2, "showcase", 0, 0)
	if err != nil || len(visible) != 0 {
		t.Fatalf("deleted share still visible: %+v %v", visible, err)
	}
}
func TestWardrobeFavoriteQuota(t *testing.T) {
	l := wardrobeFixture(t)
	ctx := context.Background()
	cfg, _ := l.WardrobeConfig(ctx)
	for n := 0; n < 11; n++ {
		owner := int64(1)
		if n == 10 {
			owner = 3
		}
		id, err := l.PublishWardrobe(ctx, owner, fmt.Sprint(n), wardrobeFixtureLook(), cfg.Revision)
		if err != nil {
			t.Fatal(err)
		}
		err = l.FavoriteWardrobe(ctx, 2, id, true)
		if n < 10 && err != nil {
			t.Fatal(err)
		}
		if n == 10 && err == nil {
			t.Fatal("11th favorite accepted")
		}
	}
}
func TestWardrobeSessionAndOrderIsolation(t *testing.T) {
	l := wardrobeFixture(t)
	ctx := context.Background()
	token, err := l.NewWardrobeSession(ctx, 1)
	if err != nil {
		t.Fatal(err)
	}
	if account, err := l.WardrobeSession(ctx, token); err != nil || account != 1 {
		t.Fatalf("account=%d err=%v", account, err)
	}
	if err = l.RevokeWardrobeSession(ctx, token); err != nil {
		t.Fatal(err)
	}
	if _, err = l.WardrobeSession(ctx, token); err == nil {
		t.Fatal("revoked session accepted")
	}
	cfg, _ := l.WardrobeConfig(ctx)
	_, err = l.ReserveWardrobeOrder(ctx, 1, "wardrobe:1:test", "original", []byte(`{"price":1000}`), cfg.Revision)
	if err != nil {
		t.Fatal(err)
	}
	if _, err = l.ReserveWardrobeOrder(ctx, 1, "wardrobe:1:test", "changed", nil, cfg.Revision); err == nil {
		t.Fatal("changed request accepted")
	}
	if _, err = l.WardrobeOrder(ctx, 2, "wardrobe:1:test"); err == nil {
		t.Fatal("cross-account order leaked")
	}
	if err = l.CompleteWardrobeOrder(ctx, 1, "wardrobe:1:test", []byte(`{"paid":true}`)); err != nil {
		t.Fatal(err)
	}
	cfg.Price = 2000
	cfg, err = l.SaveWardrobeConfig(ctx, cfg)
	if err != nil {
		t.Fatal(err)
	}
	o, err := l.ReserveWardrobeOrder(ctx, 1, "wardrobe:1:test", "original", nil, 1)
	if err != nil || string(o.Receipt) != `{"paid":true}` {
		t.Fatalf("old receipt=%s err=%v", o.Receipt, err)
	}
}
func TestWardrobeSettlementHistoricalVotesAndReplay(t *testing.T) {
	l := wardrobeFixture(t)
	ctx := context.Background()
	cfg, _ := l.WardrobeConfig(ctx)
	cfg.TotalRewards = []int64{1000, 500}
	cfg.JobRewards = []int64{100}
	cfg, err := l.SaveWardrobeConfig(ctx, cfg)
	if err != nil {
		t.Fatal(err)
	}
	a, err := l.PublishWardrobe(ctx, 1, "第一套", wardrobeFixtureLook(), cfg.Revision)
	if err != nil {
		t.Fatal(err)
	}
	b, err := l.PublishWardrobe(ctx, 1, "同账号第二套", wardrobeFixtureLook(), cfg.Revision)
	if err != nil {
		t.Fatal(err)
	}
	for _, id := range []int64{a, b} {
		if err = l.FavoriteWardrobe(ctx, 2, id, true); err != nil {
			t.Fatal(err)
		}
	}
	cutoff := NextWardrobeCutoff(time.Now()).Unix()
	if _, err = l.db.Exec(`UPDATE wardrobe_clock SET next_cutoff=?;`, cutoff); err != nil {
		t.Fatal(err)
	}
	// The vote existed at cutoff but was removed while the service was down.
	if _, err = l.db.Exec(`UPDATE wardrobe_favorites SET removed=? WHERE share_id=?`, (cutoff+10)*1000, a); err != nil {
		t.Fatal(err)
	}
	done, err := l.SnapshotWardrobeDay(ctx, time.Unix(cutoff+30, 0))
	if err != nil || !done {
		t.Fatalf("snapshot %v %v", done, err)
	}
	ranks, err := l.WardrobeRanks(ctx, false)
	if err != nil || len(ranks) != 2 {
		t.Fatalf("one award per board/account: %+v %v", ranks, err)
	}
	for _, r := range ranks {
		if r.ShareID != a || r.Votes != 1 || r.Paid {
			t.Fatalf("historical snapshot wrong: %+v", r)
		}
	}
	if done, err = l.SnapshotWardrobeDay(ctx, time.Unix(cutoff+30, 0)); err != nil || done {
		t.Fatalf("same cutoff replayed: %v %v", done, err)
	}
	if err = l.MarkWardrobeReward(ctx, ranks[0], nil); err != nil {
		t.Fatal(err)
	}
	pending, err := l.WardrobeRanks(ctx, true)
	if err != nil || len(pending) != 1 {
		t.Fatalf("pending=%+v err=%v", pending, err)
	}
}
func TestWardrobeBlacklists(t *testing.T) {
	look := wardrobeFixtureLook()
	for _, policy := range []WardrobePolicy{{IDs: []uint32{123}}, {Parts: []string{"coat"}}, {Sets: []string{"box:456"}}, {Keywords: []string{"测试"}}} {
		if policy.Allows(look) {
			t.Fatalf("policy bypassed: %+v", policy)
		}
	}
	if !((WardrobePolicy{}).Allows(look)) {
		t.Fatal("empty policy blocked valid look")
	}
}
