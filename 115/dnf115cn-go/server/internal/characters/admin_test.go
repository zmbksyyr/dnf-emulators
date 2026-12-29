package characters

import (
	"context"
	"encoding/json"
	"path/filepath"
	"testing"
)

func TestAdminRechargeAndMailReplayClaim(t *testing.T) {
	ctx := context.Background()
	s, e := Open(filepath.Join(t.TempDir(), "admin.db"))
	if e != nil {
		t.Fatal(e)
	}
	defer s.Close()
	for _, open := range []func(context.Context) error{s.OpenGameplay, s.OpenQuests, s.OpenMail, s.EnsureCeraWallet, s.OpenAdmin} {
		if e = open(ctx); e != nil {
			t.Fatal(e)
		}
	}
	r, e := s.Create(ctx, "测试角色", 0, make([]byte, 10))
	if e != nil {
		t.Fatal(e)
	}
	_, e = s.db.Exec("INSERT INTO wallets(character_id,gold,cera,cera_seeded) VALUES(?,10,50,1)", r.ID)
	if e != nil {
		t.Fatal(e)
	}
	key := "recharge-test-key-0001"
	first, e := s.AdminRecharge(ctx, key, r.ID, "cera", 100)
	if e != nil {
		t.Fatal(e)
	}
	second, e := s.AdminRecharge(ctx, key, r.ID, "cera", 100)
	if e != nil || first != second {
		t.Fatal("replay", e)
	}
	if _, e = s.AdminRecharge(ctx, key, r.ID, "cera", 200); e == nil {
		t.Fatal("conflicting replay accepted")
	}
	var balance int
	s.db.QueryRow("SELECT cera FROM wallets WHERE character_id=?", r.ID).Scan(&balance)
	if balance != 150 {
		t.Fatal(balance)
	}
	assets := MailAssets{Gold: 25, Items: []MailAttachment{{Template: 10000541, Count: 2, StackLimit: 1000, Kind: "[expert town potion]"}}}
	mailKey := "mail-test-key-0000001"
	result, e := s.AdminSendMail(ctx, mailKey, r.ID, "测试附件", assets)
	if e != nil {
		t.Fatal(e)
	}
	if again, e := s.AdminSendMail(ctx, mailKey, r.ID, "测试附件", assets); e != nil || again != result {
		t.Fatal("mail replay", e)
	}
	var decoded map[string]any
	if e = json.Unmarshal([]byte(result), &decoded); e != nil {
		t.Fatal(e)
	}
	id := uint64(decoded["mail_id"].(float64))
	if e = s.ClaimMailAssets(ctx, r.ID, []uint64{id}); e != nil {
		t.Fatal(e)
	}
	if e = s.ClaimMailAssets(ctx, r.ID, []uint64{id}); e != nil {
		t.Fatal(e)
	}
	gold, e := s.Gold(ctx, r.ID)
	if e != nil || gold != 35 {
		t.Fatal(gold, e)
	}
	items, e := s.Items(ctx, r.ID)
	if e != nil {
		t.Fatal(e)
	}
	if len(items) != 1 || items[0].Quantity != 2 || items[0].Template != 10000541 {
		t.Fatal(items)
	}
	history, e := s.AdminHistory(ctx)
	if e != nil || len(history) != 2 {
		t.Fatal(history, e)
	}
	if _, e = s.AdminRecharge(ctx, "bad-role-key-0000001", 999, "gold", 1); e == nil {
		t.Fatal("unknown role accepted")
	}
}
