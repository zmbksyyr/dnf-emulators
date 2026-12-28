package database

import (
	"context"
	"database/sql"
	"encoding/json"
	"fmt"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"dfolan/internal/crystal"
	"dfolan/internal/inventory"

	_ "modernc.org/sqlite"
)

type reconcileLedgerRow struct {
	Direction string
	Amount    int64
	Source    string
	Ref       string
}

func openReconcileStore(t *testing.T) (context.Context, *Store, int64, string) {
	t.Helper()
	ctx := context.Background()
	path := filepath.Join(t.TempDir(), "reconcile.db")
	store, err := Open(ctx, Config{SQLitePath: path, MaxConnections: 2})
	if err != nil {
		t.Fatalf("open store: %v", err)
	}
	t.Cleanup(func() { store.Close() })
	account, err := store.DevelopmentAccount(ctx, "crystal-reconcile")
	if err != nil {
		t.Fatal(err)
	}
	return ctx, store, account, path
}

func readReconcileLedger(t *testing.T, path string) []reconcileLedgerRow {
	t.Helper()
	db, err := sql.Open("sqlite", path)
	if err != nil {
		t.Fatalf("open ledger db: %v", err)
	}
	defer db.Close()
	rows, err := db.Query(`SELECT direction, amount, source, ref FROM crystal_ledger ORDER BY id`)
	if err != nil {
		t.Fatalf("query ledger: %v", err)
	}
	defer rows.Close()
	var out []reconcileLedgerRow
	for rows.Next() {
		var row reconcileLedgerRow
		if err := rows.Scan(&row.Direction, &row.Amount, &row.Source, &row.Ref); err != nil {
			t.Fatalf("scan ledger: %v", err)
		}
		out = append(out, row)
	}
	return out
}

// sweepCrystals mirrors the CMD26 account-material sweep: move every shared
// material stack out of the bag in one transaction and, for the crystal
// templates, insert the ledger row on that same transaction.
func sweepCrystals(t *testing.T, ctx context.Context, store *Store, role Character, source, ref string) inventory.AccountMaterials {
	t.Helper()
	now := time.Now()
	_, counts, err := store.CommitAccountMaterialSweepWithLedger(ctx, role.AccountID, role.ID, role.ConfigVersion,
		func(current Character, raw json.RawMessage, record crystal.LedgerRecorder) (json.RawMessage, json.RawMessage, error) {
			m, e := inventory.ReadAccountMaterials(raw)
			if e != nil {
				return nil, nil, e
			}
			b, e := inventory.ReadBag(current.State)
			if e != nil {
				return nil, nil, e
			}
			swept, deltas, e := inventory.SweepAccountMaterials(b)
			if e != nil {
				return nil, nil, e
			}
			if len(deltas) == 0 {
				normalized, err := m.Save()
				return current.State, normalized, err
			}
			if m, e = m.ApplyDeltas(deltas); e != nil {
				return nil, nil, e
			}
			for _, d := range deltas {
				if entry, ok := crystal.EntryForTemplate(current.AccountID, d.Template, crystal.DirectionGrant, d.Amount, source, ref, now); ok {
					record(entry)
				}
			}
			state, e := inventory.SaveBag(current.State, swept)
			if e != nil {
				return nil, nil, e
			}
			updated, e := m.Save()
			if e != nil {
				return nil, nil, e
			}
			return state, updated, nil
		})
	if err != nil {
		t.Fatalf("sweep: %v", err)
	}
	materials, err := inventory.ReadAccountMaterials(counts)
	if err != nil {
		t.Fatalf("read materials: %v", err)
	}
	return materials
}

// claimOverflowCrystal mirrors the CMD95 v2 apply loop for one attachment,
// including the transfer pair recorded for an overflow mail.
func claimOverflowCrystal(t *testing.T, ctx context.Context, store *Store, account int64, role Character, key string, attachmentID uint64) {
	t.Helper()
	templates := map[uint32]bool{3033: true, 3034: true, 3035: true, 3036: true}
	_, _, _, _, err := store.MutateMailboxWithMaterialsWithLedger(ctx, account, role.ID, role.ConfigVersion, key, "mail-claim-v2", nil,
		func(current Character, rawCounts json.RawMessage, messages []MailMessage, record crystal.LedgerRecorder) (json.RawMessage, json.RawMessage, []MailMessage, json.RawMessage, error) {
			materials, e := inventory.ReadAccountMaterials(rawCounts)
			if e != nil {
				return nil, nil, nil, nil, e
			}
			index := map[uint64]struct{ m, a int }{}
			for i, m := range messages {
				for j, a := range m.Assets {
					index[uint64(a.ID)] = struct{ m, a int }{i, j}
				}
			}
			pos, ok := index[attachmentID]
			if !ok {
				return nil, nil, nil, nil, fmt.Errorf("attachment %d missing", attachmentID)
			}
			m := &messages[pos.m]
			a := &m.Assets[pos.a]
			if a.Claimed {
				return nil, nil, nil, nil, fmt.Errorf("attachment %d already claimed", attachmentID)
			}
			var item inventory.MailItem
			if e = json.Unmarshal(a.Item, &item); e != nil {
				return nil, nil, nil, nil, e
			}
			next, hit, crystalErr := inventory.AddMailItemToMaterials(materials, item, templates, 1000)
			if !hit || crystalErr != nil {
				return nil, nil, nil, nil, fmt.Errorf("crystal claim: hit=%v err=%v", hit, crystalErr)
			}
			materials = next
			if m.SenderName == crystal.OverflowMailSender && m.Text == crystal.OverflowMailBody {
				for _, entry := range crystal.ClaimTransferEntries(current.AccountID, item.Stack.Template, item.Stack.Amount, m.ID, time.Now()) {
					record(entry)
				}
			}
			a.Claimed = true
			m.Status = 2
			counts, e := materials.Save()
			if e != nil {
				return nil, nil, nil, nil, e
			}
			outcome, e := json.Marshal([]any{})
			return current.State, counts, []MailMessage{*m}, outcome, e
		})
	if err != nil {
		t.Fatalf("claim: %v", err)
	}
}

func unclaimedOverflowCrystals(t *testing.T, messages []MailMessage) uint32 {
	t.Helper()
	var total uint64
	for _, m := range messages {
		if m.SenderName != crystal.OverflowMailSender || m.Text != crystal.OverflowMailBody {
			continue
		}
		for _, a := range m.Assets {
			if a.Claimed || len(a.Item) == 0 {
				continue
			}
			var item inventory.MailItem
			if err := json.Unmarshal(a.Item, &item); err != nil {
				t.Fatalf("decode attachment: %v", err)
			}
			if item.Stack != nil && item.Stack.Template == 3033 {
				total += uint64(item.Stack.Amount)
			}
		}
	}
	return uint32(total)
}

// TestCrystalLedgerReconcilesDecompAndMailClaim runs one decomposition sweep
// and one overflow-mail claim, then asserts the accounting identity
// Σgrant − Σspend == balance + unclaimed overflow mail with zero error.
func TestCrystalLedgerReconcilesDecompAndMailClaim(t *testing.T) {
	ctx, store, account, path := openReconcileStore(t)
	version := strings.Repeat("a", 64)
	state, err := inventory.SaveBag(json.RawMessage(`{"gold":0}`), inventory.Bag{
		Version: "ordinary-bag-v1",
		Items:   []inventory.BagItem{{Slot: 10, Template: 3033, Amount: 200}},
	})
	if err != nil {
		t.Fatal(err)
	}
	role, err := store.CreateCharacter(ctx, Character{
		AccountID: account, Name: "ReconcileRole", ConfigVersion: version,
		Request: []byte{0}, State: state,
	}, 4)
	if err != nil {
		t.Fatal(err)
	}

	// 1) 分解 sweep：背包里 200 个晶体进入账号库，流水记 source=decomp。
	materials := sweepCrystals(t, ctx, store, role, crystal.SourceDecomp, fmt.Sprintf("decomp:%d:1", role.ID))
	if got := materials.Count(3033); got != 200 {
		t.Fatalf("after sweep balance = %d, want 200", got)
	}

	// 2) 签发溢出邮件：2800 → 800 入库 + 2000 邮件（2 件 x 1000）。
	service, err := crystal.New(store, 1000)
	if err != nil {
		t.Fatal(err)
	}
	service.SetMailer(store)
	if _, err := service.GrantToRoleFrom(ctx, account, role.ID, version, "reconcile-overflow", 3033, 2800, crystal.SourceActivity); err != nil {
		t.Fatalf("issue overflow: %v", err)
	}
	// 领邮件前先消费 1000，否则 1000 的附件会撞上单槽上限而被拒。
	if _, err := service.SpendFrom(ctx, account, 3033, 1000, crystal.SourceShop); err != nil {
		t.Fatalf("spend: %v", err)
	}

	// 3) 只领一件溢出附件，另一件留在邮件里。
	messages, err := store.Mailbox(ctx, account, role.ID)
	if err != nil {
		t.Fatal(err)
	}
	var attachment uint64
	for _, m := range messages {
		if m.SenderName != crystal.OverflowMailSender || m.Text != crystal.OverflowMailBody {
			continue
		}
		for _, a := range m.Assets {
			if !a.Claimed && len(a.Item) > 0 {
				attachment = uint64(a.ID)
				break
			}
		}
	}
	if attachment == 0 {
		t.Fatal("overflow attachment not found")
	}
	claimOverflowCrystal(t, ctx, store, account, role, "reconcile-claim", attachment)

	// 4) Σgrant − Σspend 必须等于余额 + 未领取溢出邮件量。
	var grant, spend int64
	for _, row := range readReconcileLedger(t, path) {
		switch row.Direction {
		case crystal.DirectionGrant:
			grant += row.Amount
		case crystal.DirectionSpend:
			spend += row.Amount
		}
	}
	final, err := store.LoadAccountMaterials(ctx, account)
	if err != nil {
		t.Fatal(err)
	}
	balance := int64(final.Count(3033))
	messages, err = store.Mailbox(ctx, account, role.ID)
	if err != nil {
		t.Fatal(err)
	}
	unclaimed := int64(unclaimedOverflowCrystals(t, messages))
	if got, want := grant-spend, balance+unclaimed; got != want {
		t.Fatalf("ledger identity: Σgrant−Σspend = %d, balance+unclaimed = %d (balance %d, unclaimed %d, grant %d, spend %d)",
			got, want, balance, unclaimed, grant, spend)
	}
	if balance != 1000 || unclaimed != 1000 {
		t.Fatalf("balance = %d, unclaimed = %d, want 1000/1000", balance, unclaimed)
	}
}
