package database

import (
	"database/sql"
	"testing"
	"time"

	_ "modernc.org/sqlite"
)

// AddDailyMetrics 必须是幂等自增：同一 (day,metric,position,key) 重复写入累加。
func TestAddDailyMetricsUpserts(t *testing.T) {
	ctx, s, path := openCrystalWeekStore(t)
	day := "2026-11-09"
	rows := []DailyMetric{{Metric: "drop_result", Position: "ok", Key: 0, Count: 3}}
	if err := s.AddDailyMetrics(ctx, day, rows); err != nil {
		t.Fatal(err)
	}
	if err := s.AddDailyMetrics(ctx, day, rows); err != nil {
		t.Fatal(err)
	}
	db, err := sql.Open("sqlite", path)
	if err != nil {
		t.Fatal(err)
	}
	defer db.Close()
	var got int64
	if err := db.QueryRow(`SELECT count FROM daily_metrics WHERE day=? AND metric=? AND position=? AND key=?`,
		day, "drop_result", "ok", 0).Scan(&got); err != nil {
		t.Fatal(err)
	}
	if got != 6 {
		t.Fatalf("expected 6, got %d", got)
	}
}

// 晶体日桶必须按 UTC+8 自然日切分：UTC 16:00 之后属于下一天。
func TestCrystalDailyBucketsUTC8(t *testing.T) {
	ctx, s, path := openCrystalWeekStore(t)
	db, err := sql.Open("sqlite", path)
	if err != nil {
		t.Fatal(err)
	}
	defer db.Close()
	insert := func(createdAt string, amount int64) {
		if _, err := db.Exec(`INSERT INTO crystal_ledger
			(account_id, tier, template, direction, amount, source, week_key, ref, created_at)
			VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?)`,
			1, "t2", 3036, "grant", amount, "fixture", "2026-11-09", createdAt, createdAt); err != nil {
			t.Fatal(err)
		}
	}
	// 2026-11-09 23:00 UTC+8 = 2026-11-09T15:00:00Z
	insert("2026-11-09T15:00:00Z", 10)
	// 2026-11-10 01:00 UTC+8 = 2026-11-09T17:00:00Z —— 属于 11-10
	insert("2026-11-09T17:00:00Z", 7)

	buckets, err := s.CrystalDailyBuckets(ctx, "2026-11-09")
	if err != nil {
		t.Fatal(err)
	}
	if len(buckets) != 1 || buckets[0].Tier != "t2" || buckets[0].Direction != "grant" || buckets[0].Amount != 10 {
		t.Fatalf("unexpected day bucket: %+v", buckets)
	}
	buckets, err = s.CrystalDailyBuckets(ctx, "2026-11-10")
	if err != nil {
		t.Fatal(err)
	}
	if len(buckets) != 1 || buckets[0].Amount != 7 {
		t.Fatalf("unexpected next-day bucket: %+v", buckets)
	}
}

// 迁移 0047 必须允许永久档 period_type=3。
func TestAccountShopLimitPermanentPeriodAllowed(t *testing.T) {
	_, _, path := openCrystalWeekStore(t)
	db, err := sql.Open("sqlite", path)
	if err != nil {
		t.Fatal(err)
	}
	defer db.Close()
	// 直接插入 period_type=3：CHECK 约束不通过会在这里报错。
	if _, err := db.Exec(
		`INSERT INTO account_shop_limits(account_id, shop_id, template, period_type, period_key, bought, updated_at)
		 VALUES(?, ?, ?, ?, ?, ?, ?)`,
		1, 308, 10312683, 3, "all", 0, time.Now().UTC().Format(time.RFC3339)); err != nil {
		t.Fatalf("period_type=3 rejected: %v", err)
	}
}
