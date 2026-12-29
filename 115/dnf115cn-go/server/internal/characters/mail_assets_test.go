package characters

import (
	"context"
	"path/filepath"
	"testing"
)

func TestMailAssetEscrowClaimRollbackAndOwnership(t *testing.T) {
	ctx := context.Background()
	s, e := Open(filepath.Join(t.TempDir(), "assets.sqlite"))
	if e != nil {
		t.Fatal(e)
	}
	defer s.Close()
	for _, open := range []func(context.Context) error{s.OpenGameplay, s.OpenQuests, s.OpenMail} {
		if e = open(ctx); e != nil {
			t.Fatal(e)
		}
	}
	from, e := s.Create(ctx, "Sender", 0, make([]byte, 12))
	if e != nil {
		t.Fatal(e)
	}
	to, e := s.Create(ctx, "Receiver", 0, make([]byte, 12))
	if e != nil {
		t.Fatal(e)
	}
	if _, e = s.db.Exec("INSERT INTO wallets(character_id,gold) VALUES(?,5000),(?,10)", from.ID, to.ID); e != nil {
		t.Fatal(e)
	}
	if _, e = s.db.Exec("INSERT INTO stackable_items VALUES(?,121,1000,5)", from.ID); e != nil {
		t.Fatal(e)
	}
	a := MailAssets{Gold: 500, Items: []MailAttachment{{Space: 0, Slot: 121, Template: 1000, Count: 3, StackLimit: 10, Kind: "[material]"}}}
	id, e := s.SendAssetMail(ctx, from.ID, to.Name, "hello", "one", 1700000000, 1125, a)
	if e != nil {
		t.Fatal(e)
	}
	if again, e := s.SendAssetMail(ctx, from.ID, to.Name, "hello", "one", 1700000000, 1125, a); e != nil || again != id {
		t.Fatal(again, e)
	}
	gold, _ := s.Gold(ctx, from.ID)
	if gold != 3375 {
		t.Fatal("duplicate debit", gold)
	}
	var quantity int
	if e = s.db.QueryRow("SELECT quantity FROM stackable_items WHERE character_id=? AND slot=121", from.ID).Scan(&quantity); e != nil || quantity != 2 {
		t.Fatal(quantity, e)
	}
	if _, e = s.SendAssetMail(ctx, from.ID, to.Name, "bad", "two", 1700000000, 1125, a); e == nil {
		t.Fatal("missing attachment accepted")
	}
	gold, _ = s.Gold(ctx, from.ID)
	if gold != 3375 {
		t.Fatal("failed send debited")
	}
	if e = s.ClaimMailAssets(ctx, from.ID, []uint64{id}); e == nil {
		t.Fatal("claimed another recipient's mail")
	}
	if e = s.ChangeTextMailState(ctx, to.ID, []uint64{id}, 0); e == nil {
		t.Fatal("deleted unclaimed assets")
	}
	for slot := 121; slot <= 176; slot++ {
		if _, e = s.db.Exec("INSERT INTO stackable_items VALUES(?,?,2000,10)", to.ID, slot); e != nil {
			t.Fatal(e)
		}
	}
	if e = s.ClaimMailAssets(ctx, to.ID, []uint64{id}); e == nil {
		t.Fatal("full bag claim succeeded")
	}
	gold, _ = s.Gold(ctx, to.ID)
	if gold != 10 {
		t.Fatal("failed claim added gold")
	}
	mails, e := s.Mails(ctx, to.ID)
	if e != nil || len(mails) != 1 || mails[0].Assets.Gold != 500 {
		t.Fatal(mails, e)
	}
	if _, e = s.db.Exec("DELETE FROM stackable_items WHERE character_id=? AND slot=121", to.ID); e != nil {
		t.Fatal(e)
	}
	for n := 0; n < 2; n++ {
		if e = s.ClaimMailAssets(ctx, to.ID, []uint64{id}); e != nil {
			t.Fatal(e)
		}
	}
	gold, _ = s.Gold(ctx, to.ID)
	if gold != 510 {
		t.Fatal("duplicate credit", gold)
	}
	if e = s.db.QueryRow("SELECT quantity FROM stackable_items WHERE character_id=? AND slot=121 AND template=1000", to.ID).Scan(&quantity); e != nil || quantity != 3 {
		t.Fatal(quantity, e)
	}
	mails, e = s.Mails(ctx, to.ID)
	if e != nil || mails[0].Assets.Gold != 0 || len(mails[0].Assets.Items) != 0 {
		t.Fatal("claimed assets still visible", mails, e)
	}
}
