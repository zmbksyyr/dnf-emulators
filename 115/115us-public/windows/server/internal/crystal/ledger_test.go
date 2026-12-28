package crystal_test

import (
	"context"
	"database/sql"
	"encoding/json"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"dfolan/internal/catalog"
	"dfolan/internal/crystal"
	"dfolan/internal/database"

	_ "modernc.org/sqlite"
)

type ledgerRow struct {
	AccountID int64
	Tier      string
	Template  int64
	Direction string
	Amount    int64
	Source    string
	WeekKey   string
	Ref       string
	CreatedAt string
}

func ledgerRows(t *testing.T, path string) []ledgerRow {
	t.Helper()
	db, err := sql.Open("sqlite", path)
	if err != nil {
		t.Fatalf("open ledger db: %v", err)
	}
	defer db.Close()
	rows, err := db.Query(`SELECT account_id, tier, template, direction, amount, source, week_key, ref, created_at
		FROM crystal_ledger ORDER BY id`)
	if err != nil {
		t.Fatalf("query ledger: %v", err)
	}
	defer rows.Close()
	var out []ledgerRow
	for rows.Next() {
		var row ledgerRow
		if err := rows.Scan(&row.AccountID, &row.Tier, &row.Template, &row.Direction, &row.Amount,
			&row.Source, &row.WeekKey, &row.Ref, &row.CreatedAt); err != nil {
			t.Fatalf("scan ledger: %v", err)
		}
		out = append(out, row)
	}
	return out
}

func openLedgerStore(t *testing.T, name string) (context.Context, *database.Store, int64, string) {
	t.Helper()
	ctx := context.Background()
	path := filepath.Join(t.TempDir(), name+".db")
	store, err := database.Open(ctx, database.Config{SQLitePath: path, MaxConnections: 2})
	if err != nil {
		t.Fatalf("open store: %v", err)
	}
	t.Cleanup(func() { store.Close() })
	account, err := store.DevelopmentAccount(ctx, name)
	if err != nil {
		t.Fatal(err)
	}
	return ctx, store, account, path
}

// 余额变更成功才写流水；余额不足、已满（stored=0）都不写。
func TestCrystalLedgerRecordsGrantSpendOnlyOnSuccess(t *testing.T) {
	ctx, store, account, path := openLedgerStore(t, "crystal-ledger-basic")
	service, err := crystal.New(store, 1000)
	if err != nil {
		t.Fatal(err)
	}

	if _, err := service.GrantFrom(ctx, account, 3033, 400, crystal.SourceDecomp); err != nil {
		t.Fatalf("grant: %v", err)
	}
	if _, err := service.SpendFrom(ctx, account, 3033, 300, crystal.SourceShop); err != nil {
		t.Fatalf("spend: %v", err)
	}
	if _, err := service.SpendFrom(ctx, account, 3033, 800, crystal.SourceShop); err == nil {
		t.Fatal("insufficient spend must fail")
	}
	if _, err := service.GrantFrom(ctx, account, 3033, 5000, crystal.SourceActivity); err != nil {
		t.Fatalf("overflow grant: %v", err)
	}
	// 现在余额已满（1000），再入账 0 存量，不应产生流水。
	if _, err := service.GrantFrom(ctx, account, 3033, 10, crystal.SourceActivity); err != nil {
		t.Fatalf("full grant: %v", err)
	}

	rows := ledgerRows(t, path)
	if len(rows) != 3 {
		t.Fatalf("ledger rows = %d (%+v), want 3", len(rows), rows)
	}
	if rows[0].Direction != crystal.DirectionGrant || rows[0].Amount != 400 || rows[0].Source != crystal.SourceDecomp || rows[0].Template != 3033 || rows[0].Tier != "t1" {
		t.Fatalf("first row = %+v", rows[0])
	}
	if rows[1].Direction != crystal.DirectionSpend || rows[1].Amount != 300 || rows[1].Source != crystal.SourceShop {
		t.Fatalf("second row = %+v", rows[1])
	}
	if rows[2].Direction != crystal.DirectionGrant || rows[2].Amount != 900 || rows[2].Source != crystal.SourceActivity {
		t.Fatalf("third row = %+v, want the 900 that actually landed", rows[2])
	}
	if rows[0].WeekKey == "" || len(rows[0].WeekKey) != len("2026-11-09") {
		t.Fatalf("week_key = %q", rows[0].WeekKey)
	}
}

// 溢出转邮件的部分单独记一条 source=mail 的流水，ref 指回邮件幂等键；
// 同一幂等键重放不再追加。
func TestCrystalLedgerOverflowMailRef(t *testing.T) {
	ctx, store, account, path := openLedgerStore(t, "crystal-ledger-mail")
	version := strings.Repeat("a", 64)
	role, err := store.CreateCharacter(ctx, database.Character{
		AccountID: account, Name: "LedgerRole", ConfigVersion: version,
		Request: []byte{0}, State: json.RawMessage(`{"gold":0}`),
	}, 4)
	if err != nil {
		t.Fatal(err)
	}
	service, err := crystal.New(store, 1000)
	if err != nil {
		t.Fatal(err)
	}
	service.SetMailer(store)

	const key = "ledger-overflow-3500"
	result, err := service.GrantToRoleFrom(ctx, account, role.ID, role.ConfigVersion, key, 3033, 3500, crystal.SourceActivity)
	if err != nil {
		t.Fatalf("grant to role: %v", err)
	}
	if result.Stored != 1000 || result.Overflow != 2500 {
		t.Fatalf("result = %+v", result)
	}

	rows := ledgerRows(t, path)
	if len(rows) != 2 {
		t.Fatalf("ledger rows = %d (%+v), want balance row + mail row", len(rows), rows)
	}
	if rows[0].Direction != crystal.DirectionGrant || rows[0].Amount != 1000 || rows[0].Source != crystal.SourceActivity || rows[0].Ref != "" {
		t.Fatalf("balance row = %+v", rows[0])
	}
	if rows[1].Direction != crystal.DirectionGrant || rows[1].Amount != 2500 || rows[1].Source != crystal.SourceMail {
		t.Fatalf("mail row = %+v", rows[1])
	}
	if !strings.HasPrefix(rows[1].Ref, "crystal-overflow-mail:") || !strings.Contains(rows[1].Ref, key) {
		t.Fatalf("mail ref = %q, want it to carry the idempotency key", rows[1].Ref)
	}

	// 同幂等键重放：邮件不再新增，流水也不能重复。
	if _, err := service.GrantToRoleFrom(ctx, account, role.ID, role.ConfigVersion, key, 3033, 3500, crystal.SourceActivity); err != nil {
		t.Fatalf("replay: %v", err)
	}
	if rows = ledgerRows(t, path); len(rows) != 2 {
		t.Fatalf("replay appended rows: %+v", rows)
	}
}

func TestWeekKeyMondayBoundary(t *testing.T) {
	cst := time.FixedZone("CST", 8*60*60)
	cases := []struct {
		at   time.Time
		want string
	}{
		{time.Date(2026, 11, 9, 0, 0, 0, 0, cst), "2026-11-09"},
		{time.Date(2026, 11, 15, 23, 59, 59, 0, cst), "2026-11-09"},
		{time.Date(2026, 11, 16, 0, 0, 0, 0, cst), "2026-11-16"},
		{time.Date(2026, 11, 9, 0, 0, 0, 0, time.UTC), "2026-11-09"},
	}
	for _, tc := range cases {
		if got := crystal.WeekKey(tc.at); got != tc.want {
			t.Fatalf("WeekKey(%s) = %s, want %s", tc.at, got, tc.want)
		}
	}
}

func TestPrompterThrottlesSameAccount(t *testing.T) {
	economy := &catalog.ActivityEconomy{}
	economy.Crystal.StackCap = 1000
	economy.Crystal.HighWater = 0.9
	economy.Crystal.PromptThrottleSeconds = 10

	prompter := crystal.NewPrompter(economy)
	if !prompter.Allow(1) {
		t.Fatal("first prompt for account 1 must be allowed")
	}
	if prompter.Allow(1) {
		t.Fatal("second prompt inside the throttle window must be suppressed")
	}
	if !prompter.Allow(2) {
		t.Fatal("another account must have its own throttle state")
	}
	if crystal.NewPrompter(nil).Allow(1) {
		t.Fatal("nil economy must disable prompting")
	}
}
