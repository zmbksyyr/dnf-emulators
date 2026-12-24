package database

import (
	"context"
	"database/sql"
	"path/filepath"
	"testing"
	"time"

	_ "modernc.org/sqlite"
)

type crystalWeekTestRow struct {
	Account   int64
	Tier      string
	Template  int64
	Direction string
	Amount    int64
	Source    string
	Week      string
	Ref       string
}

func insertCrystalWeekRows(t *testing.T, path string, rows []crystalWeekTestRow) {
	t.Helper()
	db, err := sql.Open("sqlite", path)
	if err != nil {
		t.Fatalf("open ledger db: %v", err)
	}
	defer db.Close()
	now := time.Now().UTC().Format(time.RFC3339Nano)
	for i, row := range rows {
		template := row.Template
		if template == 0 {
			template = 3033
		}
		if _, err := db.Exec(`INSERT INTO crystal_ledger
			(account_id, tier, template, direction, amount, source, week_key, ref, created_at)
			VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?)`,
			row.Account, row.Tier, template, row.Direction, row.Amount, row.Source, row.Week, row.Ref, now); err != nil {
			t.Fatalf("insert ledger row %d: %v", i, err)
		}
	}
}

func openCrystalWeekStore(t *testing.T) (context.Context, *Store, string) {
	t.Helper()
	ctx := context.Background()
	path := filepath.Join(t.TempDir(), "crystal-week.db")
	store, err := Open(ctx, Config{SQLitePath: path, MaxConnections: 2})
	if err != nil {
		t.Fatalf("open store: %v", err)
	}
	t.Cleanup(func() { store.Close() })
	return ctx, store, path
}

// TestCrystalWeekSummaryReconcilesOverflowMail 用手算流水锁定聚合口径：
//
//	产出 − 消耗 = 余额净变化
//
// 并证明溢出邮件的一对流水被单独剔除：签发 grant(mail) 与领取 spend(mail)
// 是在途，不进 Net；领取的 grant(mail-claim) 才是余额增加。
func TestCrystalWeekSummaryReconcilesOverflowMail(t *testing.T) {
	ctx, store, path := openCrystalWeekStore(t)
	const (
		account   = int64(9001)
		week      = "2026-11-02"
		otherWeek = "2026-10-26"
	)
	insertCrystalWeekRows(t, path, []crystalWeekTestRow{
		// 分解返还 200（t1）
		{Account: account, Tier: "t1", Direction: "grant", Amount: 200, Source: "decomp", Week: week, Ref: "decomp:1:1"},
		// 活动发放 800 入余额 + 2000 溢出转邮件（t2）
		{Account: account, Tier: "t2", Direction: "grant", Amount: 800, Source: "activity", Week: week, Ref: "activity:1"},
		{Account: account, Tier: "t2", Direction: "grant", Amount: 2000, Source: "mail", Week: week, Ref: "activity:1"},
		// 商店消耗 1000（t3）
		{Account: account, Tier: "t3", Direction: "spend", Amount: 1000, Source: "shop", Week: week, Ref: "shop:1"},
		// 领取 1000 溢出邮件：spend(mail) + grant(mail-claim)，同 ref
		{Account: account, Tier: "t2", Direction: "spend", Amount: 1000, Source: "mail", Week: week, Ref: "crystal-overflow-mail:7:claim"},
		{Account: account, Tier: "t2", Direction: "grant", Amount: 1000, Source: "mail-claim", Week: week, Ref: "crystal-overflow-mail:7:claim"},
		// 其他周、其他账号不得混入
		{Account: account, Tier: "t1", Direction: "grant", Amount: 999, Source: "gm", Week: otherWeek, Ref: "gm:1"},
		{Account: 9002, Tier: "t1", Direction: "grant", Amount: 777, Source: "dungeon", Week: week, Ref: "dungeon:1"},
	})

	summary, err := store.CrystalWeekSummary(ctx, account, week)
	if err != nil {
		t.Fatalf("summary: %v", err)
	}

	// 手算：
	//   入余额产出 = decomp 200 + activity 800 + mail-claim 1000 = 2000
	//   余额消耗   = shop 1000 = 1000
	//   净变化     = 2000 - 1000 = 1000
	//   余额实际   = 200 + 800 - 1000 + 1000 = 1000（与 Net 相等）
	//   在途邮件   = 签发 2000 - 领取 1000 = 1000
	if summary.Produced != 2000 {
		t.Errorf("produced = %d, want 2000", summary.Produced)
	}
	if summary.Consumed != 1000 {
		t.Errorf("consumed = %d, want 1000", summary.Consumed)
	}
	if summary.Net != 1000 {
		t.Errorf("net = %d, want 1000", summary.Net)
	}
	if summary.Net != summary.Produced-summary.Consumed {
		t.Errorf("net = %d, want produced-consumed = %d", summary.Net, summary.Produced-summary.Consumed)
	}
	if summary.MailIssued != 2000 || summary.MailClaimed != 1000 || summary.MailInTransit != 1000 {
		t.Errorf("mail issued/claimed/in-transit = %d/%d/%d, want 2000/1000/1000",
			summary.MailIssued, summary.MailClaimed, summary.MailInTransit)
	}

	sources := make(map[string]CrystalWeekSource, len(summary.BySource))
	for _, source := range summary.BySource {
		sources[source.Source] = source
	}
	cases := []struct {
		source  string
		grant   int64
		spend   int64
		net     int64
		counted bool
	}{
		{"decomp", 200, 0, 200, true},
		{"activity", 800, 0, 800, true},
		{"shop", 0, 1000, -1000, true},
		{"mail", 2000, 1000, 1000, false}, // 在途：不计入 Net
		{"mail-claim", 1000, 0, 1000, true},
	}
	for _, want := range cases {
		got, ok := sources[want.source]
		if !ok {
			t.Errorf("missing source %q", want.source)
			continue
		}
		if got.Grant != want.grant || got.Spend != want.spend || got.Net != want.net || got.Counted != want.counted {
			t.Errorf("source %q = grant %d spend %d net %d counted %v, want %d/%d/%d/%v",
				want.source, got.Grant, got.Spend, got.Net, got.Counted, want.grant, want.spend, want.net, want.counted)
		}
	}

	tiers := make(map[string]CrystalWeekTier, len(summary.ByTier))
	for _, tier := range summary.ByTier {
		tiers[tier.Tier] = tier
	}
	wantTiers := map[string]CrystalWeekTier{
		"t1": {Tier: "t1", Produced: 200, Consumed: 0, Net: 200},
		"t2": {Tier: "t2", Produced: 1800, Consumed: 0, Net: 1800}, // 800 + mail-claim 1000；mail 2000 不计
		"t3": {Tier: "t3", Produced: 0, Consumed: 1000, Net: -1000},
	}
	for name, want := range wantTiers {
		if got := tiers[name]; got != want {
			t.Errorf("tier %q = %+v, want %+v", name, got, want)
		}
	}
}

func TestCrystalWeekTopProducers(t *testing.T) {
	ctx, store, path := openCrystalWeekStore(t)
	const (
		week      = "2026-11-02"
		otherWeek = "2026-10-26"
	)
	insertCrystalWeekRows(t, path, []crystalWeekTestRow{
		{Account: 9001, Tier: "t1", Direction: "grant", Amount: 200, Source: "decomp", Week: week},
		{Account: 9001, Tier: "t2", Direction: "grant", Amount: 800, Source: "activity", Week: week},
		{Account: 9001, Tier: "t2", Direction: "grant", Amount: 2000, Source: "mail", Week: week},
		{Account: 9001, Tier: "t2", Direction: "grant", Amount: 1000, Source: "mail-claim", Week: week},
		{Account: 9002, Tier: "t1", Direction: "grant", Amount: 500, Source: "dungeon", Week: week},
		// 只有消耗没有产出的账号不进 Top
		{Account: 9003, Tier: "t1", Direction: "spend", Amount: 300, Source: "shop", Week: week},
		// 其他周不计
		{Account: 9004, Tier: "t1", Direction: "grant", Amount: 9999, Source: "gm", Week: otherWeek},
	})

	top, err := store.CrystalWeekTopProducers(ctx, week, 10)
	if err != nil {
		t.Fatalf("top producers: %v", err)
	}
	if len(top) != 2 {
		t.Fatalf("top producers = %d rows, want 2: %+v", len(top), top)
	}
	// 9001：总发放（含在途、不含领取转入）= 200+800+2000 = 3000；
	//       入余额产出（含领取转入）= 200+800+1000 = 2000；净变化 = 2000。
	if got := top[0]; got.AccountID != 9001 || got.Granted != 3000 || got.Produced != 2000 || got.Consumed != 0 || got.Net != 2000 {
		t.Errorf("top[0] = %+v, want account 9001 granted 3000 produced 2000 consumed 0 net 2000", got)
	}
	if got := top[1]; got.AccountID != 9002 || got.Granted != 500 || got.Produced != 500 || got.Net != 500 {
		t.Errorf("top[1] = %+v, want account 9002 granted 500 produced 500 net 500", got)
	}
}
