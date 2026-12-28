package database

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"path/filepath"
	"reflect"
	"strings"
	"testing"

	"dfolan/internal/game/protocol"
	"dfolan/internal/inventory"
)

type crystalAttachment struct {
	template uint32
	amount   uint32
}

func openCrystalMailStore(t *testing.T) (context.Context, *Store, int64, Character) {
	t.Helper()
	ctx := context.Background()
	store, err := Open(ctx, Config{SQLitePath: filepath.Join(t.TempDir(), "mail-crystal.db"), MaxConnections: 2})
	if err != nil {
		t.Fatalf("open: %v", err)
	}
	t.Cleanup(func() { store.Close() })
	account, err := store.DevelopmentAccount(ctx, "mail-crystal")
	if err != nil {
		t.Fatal(err)
	}
	role, err := store.CreateCharacter(ctx, Character{
		AccountID: account, Name: "CrystalRole",
		ConfigVersion: strings.Repeat("a", 64), Request: []byte{0, 255},
		State: json.RawMessage(`{"unknown":{"keep":true},"gold":100}`),
	}, 4)
	if err != nil {
		t.Fatal(err)
	}
	return ctx, store, account, role
}

// claimCrystals mirrors the CMD95 v2 apply loop: crystal attachments go to the
// account material document, overflow is per-attachment code 4.
func claimCrystals(t *testing.T, ctx context.Context, store *Store, account int64, role Character, key string, ids []uint64) ([]protocol.MailClaimResult, bool, error) {
	t.Helper()
	templates := map[uint32]bool{3033: true, 3034: true, 3035: true, 3036: true}
	_, _, receipt, applied, err := store.MutateMailboxWithMaterials(ctx, account, role.ID, role.ConfigVersion, key, "mail-claim-v2", nil,
		func(current Character, rawCounts json.RawMessage, messages []MailMessage) (json.RawMessage, json.RawMessage, []MailMessage, json.RawMessage, error) {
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
			var results []protocol.MailClaimResult
			touched := map[int]bool{}
			for _, id := range ids {
				pos, ok := index[id]
				if !ok {
					return nil, nil, nil, nil, fmt.Errorf("missing attachment %d", id)
				}
				m := &messages[pos.m]
				a := &m.Assets[pos.a]
				if !a.Claimed {
					var item inventory.MailItem
					if e = json.Unmarshal(a.Item, &item); e != nil {
						return nil, nil, nil, nil, e
					}
					next, crystal, crystalErr := inventory.AddMailItemToMaterials(materials, item, templates, 1000)
					if !crystal {
						return nil, nil, nil, nil, fmt.Errorf("test attachment is not a crystal")
					}
					if errors.Is(crystalErr, inventory.ErrCrystalStackFull) {
						results = append(results, protocol.MailClaimResult{MessageID: uint64(m.ID), AttachmentID: id, Code: 4})
						continue
					}
					if crystalErr != nil {
						return nil, nil, nil, nil, crystalErr
					}
					materials = next
					a.Claimed = true
					touched[pos.m] = true
				}
				results = append(results, protocol.MailClaimResult{MessageID: uint64(m.ID), AttachmentID: id})
			}
			var changed []MailMessage
			for i := range messages {
				if touched[i] {
					m := messages[i]
					m.Status = 2
					changed = append(changed, m)
				}
			}
			counts, e := materials.Save()
			if e != nil {
				return nil, nil, nil, nil, e
			}
			outcome, e := json.Marshal(results)
			return current.State, counts, changed, outcome, e
		})
	var results []protocol.MailClaimResult
	if err != nil {
		return nil, applied, err
	}
	if e := json.Unmarshal(receipt, &results); e != nil {
		return nil, applied, e
	}
	return results, applied, nil
}

func seedCrystal(t *testing.T, ctx context.Context, store *Store, account int64, template, amount uint32) {
	t.Helper()
	if _, err := store.MutateAccountMaterials(ctx, account, func(m inventory.AccountMaterials) (inventory.AccountMaterials, error) {
		next, _, e := m.Add(template, amount)
		return next, e
	}); err != nil {
		t.Fatal(err)
	}
}

func crystalMail(t *testing.T, store *Store, ctx context.Context, account int64, role Character, key string, attachments ...crystalAttachment) []uint64 {
	t.Helper()
	assets := make([]MailAsset, 0, len(attachments))
	for _, a := range attachments {
		item, err := json.Marshal(inventory.MailItem{Stack: &inventory.BagItem{Template: a.template, Amount: a.amount}})
		if err != nil {
			t.Fatal(err)
		}
		assets = append(assets, MailAsset{Item: item})
	}
	if _, _, err := store.CommitSystemMail(ctx, account, role.ID, role.ConfigVersion, key, "reward-mail-v1", "GM", "crystal", assets); err != nil {
		t.Fatalf("CommitSystemMail: %v", err)
	}
	inbox, err := store.Mailbox(ctx, account, role.ID)
	if err != nil || len(inbox) != 1 || len(inbox[0].Assets) != len(attachments) {
		t.Fatalf("inbox = %+v, %v; want %d attachments", inbox, err, len(attachments))
	}
	ids := make([]uint64, 0, len(attachments))
	for _, a := range inbox[0].Assets {
		ids = append(ids, uint64(a.ID))
	}
	return ids
}

// A1｜落点正确且幂等：200 + 500 → 700，背包(space 0)无 3033，重放不再增加。
func TestMailClaimSpace35A1RoutesCrystalAttachment(t *testing.T) {
	ctx, store, account, role := openCrystalMailStore(t)
	seedCrystal(t, ctx, store, account, 3033, 200)
	id := crystalMail(t, store, ctx, account, role, "crystal-mail-a1", crystalAttachment{3033, 500})[0]
	results, applied, err := claimCrystals(t, ctx, store, account, role, "a1-claim", []uint64{id})
	if err != nil || !applied || len(results) != 1 || results[0].Code != 0 {
		t.Fatalf("claim = %+v applied=%v err=%v", results, applied, err)
	}
	counts, err := store.LoadAccountMaterials(ctx, account)
	if err != nil || counts.Counts[363] != 700 {
		t.Fatalf("counts[363] = %d, %v; want 700", counts.Counts[363], err)
	}
	if rows := counts.Rows(inventory.AccountMaterialSpace); len(rows) != 1 {
		t.Fatalf("list35 rows = %d, want 1", len(rows))
	}
	chars, err := store.Characters(ctx, account)
	if err != nil || len(chars) != 1 {
		t.Fatalf("characters = %+v, %v", chars, err)
	}
	bag, err := inventory.ReadBag(chars[0].State)
	if err != nil {
		t.Fatal(err)
	}
	for _, item := range bag.Items {
		if item.Template == 3033 {
			t.Fatalf("3033 leaked into space 0 bag: %+v", item)
		}
	}
	inbox, err := store.Mailbox(ctx, account, role.ID)
	if err != nil || !inbox[0].Assets[0].Claimed {
		t.Fatalf("attachment not claimed: %+v, %v", inbox, err)
	}
	replayed, applied, err := claimCrystals(t, ctx, store, account, role, "a1-claim", []uint64{id})
	if err != nil || applied || !reflect.DeepEqual(results, replayed) {
		t.Fatalf("replay = %+v applied=%v err=%v", replayed, applied, err)
	}
	counts, err = store.LoadAccountMaterials(ctx, account)
	if err != nil || counts.Counts[363] != 700 {
		t.Fatalf("counts[363] after replay = %d, %v; want 700", counts.Counts[363], err)
	}
}

// A2｜容量边界逐件失败、不整封回滚：3033(700,已有400) 码4 保留，
// 同封 3034(100) 正常入账。
func TestMailClaimSpace35A2OverflowKeepsAttachment(t *testing.T) {
	ctx, store, account, role := openCrystalMailStore(t)
	seedCrystal(t, ctx, store, account, 3033, 400)
	ids := crystalMail(t, store, ctx, account, role, "crystal-mail-a2", crystalAttachment{3033, 700}, crystalAttachment{3034, 100})
	results, applied, err := claimCrystals(t, ctx, store, account, role, "a2-claim", ids)
	if err != nil || !applied || len(results) != 2 {
		t.Fatalf("claim = %+v applied=%v err=%v", results, applied, err)
	}
	if results[0].Code != 4 || results[1].Code != 0 {
		t.Fatalf("per-attachment codes = %d/%d, want 4/0", results[0].Code, results[1].Code)
	}
	counts, err := store.LoadAccountMaterials(ctx, account)
	if err != nil {
		t.Fatal(err)
	}
	if counts.Counts[363] != 400 {
		t.Fatalf("counts[363] = %d, want 400 (no partial deposit)", counts.Counts[363])
	}
	if counts.Counts[364] != 100 {
		t.Fatalf("counts[364] = %d, want 100", counts.Counts[364])
	}
	inbox, err := store.Mailbox(ctx, account, role.ID)
	if err != nil {
		t.Fatal(err)
	}
	if inbox[0].Assets[0].Claimed {
		t.Fatal("overflowed 3033 must stay unclaimed")
	}
	if !inbox[0].Assets[1].Claimed {
		t.Fatal("3034 in the same mail must still be claimed")
	}
	if inbox[0].Deleted {
		t.Fatal("mail must not be rolled back as a whole")
	}
}

// A3｜事务失败整笔回滚：注入 SaveAccountMaterials 失败后，材料/附件/状态/
// 流水全部保持原值；恢复后同 key 重试只入账一次。
func TestMailClaimSpace35A3FailureRollsBackAndRetryOnce(t *testing.T) {
	ctx, store, account, role := openCrystalMailStore(t)
	id := crystalMail(t, store, ctx, account, role, "crystal-mail-a3", crystalAttachment{3033, 100})[0]
	before, err := store.Mailbox(ctx, account, role.ID)
	if err != nil || len(before) != 1 {
		t.Fatalf("inbox before claim = %+v, %v", before, err)
	}
	initialStatus := before[0].Status
	t.Cleanup(func() { testSaveAccountMaterialsHook = nil })
	testSaveAccountMaterialsHook = func() error { return errors.New("injected SaveAccountMaterials failure") }
	if _, _, err := claimCrystals(t, ctx, store, account, role, "a3-claim", []uint64{id}); err == nil {
		t.Fatal("claim must fail when SaveAccountMaterials fails")
	}
	testSaveAccountMaterialsHook = nil
	counts, err := store.LoadAccountMaterials(ctx, account)
	if err != nil || counts.Counts[363] != 0 {
		t.Fatalf("counts[363] after rollback = %d, %v; want 0", counts.Counts[363], err)
	}
	inbox, err := store.Mailbox(ctx, account, role.ID)
	if err != nil || inbox[0].Assets[0].Claimed || inbox[0].Status != initialStatus || inbox[0].Deleted {
		t.Fatalf("mail changed despite rollback: %+v, %v", inbox, err)
	}
	if _, err = store.CharacterEventReceipt(ctx, account, role.ID, "a3-claim"); err == nil {
		t.Fatal("event receipt must not exist after rollback")
	}
	results, applied, err := claimCrystals(t, ctx, store, account, role, "a3-claim", []uint64{id})
	if err != nil || !applied || len(results) != 1 || results[0].Code != 0 {
		t.Fatalf("retry = %+v applied=%v err=%v", results, applied, err)
	}
	counts, err = store.LoadAccountMaterials(ctx, account)
	if err != nil || counts.Counts[363] != 100 {
		t.Fatalf("counts[363] after retry = %d, %v; want 100", counts.Counts[363], err)
	}
	if _, applied, err = claimCrystals(t, ctx, store, account, role, "a3-claim", []uint64{id}); err != nil || applied {
		t.Fatalf("second replay applied=%v err=%v", applied, err)
	}
	counts, err = store.LoadAccountMaterials(ctx, account)
	if err != nil || counts.Counts[363] != 100 {
		t.Fatalf("counts[363] after second replay = %d, %v; want 100", counts.Counts[363], err)
	}
}
