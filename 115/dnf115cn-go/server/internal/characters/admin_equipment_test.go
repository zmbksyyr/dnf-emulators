package characters

import (
	"context"
	"fmt"
	"path/filepath"
	"testing"
)

func TestAdminEquipmentAndAvatarMailClaimsPersistAndReplay(t *testing.T) {
	ctx := context.Background()
	path := filepath.Join(t.TempDir(), "equipment-mail.db")
	s, e := Open(path)
	if e != nil {
		t.Fatal(e)
	}
	defer func() { s.Close() }()
	for _, open := range []func(context.Context) error{s.OpenGameplay, s.OpenQuests, s.OpenMail, s.OpenAdmin} {
		if e = open(ctx); e != nil {
			t.Fatal(e)
		}
	}
	r, e := s.Create(ctx, "MailGear", 11, make([]byte, 12))
	if e != nil {
		t.Fatal(e)
	}
	attachments := []MailAttachment{{Template: 101010373, Count: 2, Equipment: true, Durability: 45, Kind: "[weapon]"}, {Template: 412600242, Count: 2, Equipment: true, Avatar: true, Kind: "[weapon avatar]"}, {Template: 3037, Count: 25, Kind: "[material]"}}
	for n, a := range attachments {
		if _, e = s.AdminSendMail(ctx, fmt.Sprintf("equipment-mail-%d-test", n), r.ID, "测试", MailAssets{Items: []MailAttachment{a}}); e != nil {
			t.Fatal(e)
		}
	}
	mails, e := s.Mails(ctx, r.ID)
	if e != nil {
		t.Fatal(e)
	}
	var ids []uint64
	for _, m := range mails {
		ids = append(ids, m.ID)
	}
	if e = s.ClaimMailAssets(ctx, r.ID, ids); e != nil {
		t.Fatal(e)
	}
	if e = s.ClaimMailAssets(ctx, r.ID, ids); e != nil {
		t.Fatal(e)
	}
	s.Close()
	s, e = Open(path)
	if e != nil {
		t.Fatal(e)
	}
	items, e := s.Items(ctx, r.ID)
	if e != nil {
		t.Fatal(e)
	}
	counts := map[uint32]int{}
	slots := map[string]bool{}
	for _, i := range items {
		key := fmt.Sprintf("%d/%d", i.Space, i.Slot)
		if slots[key] {
			t.Fatal("duplicate slot")
		}
		slots[key] = true
		counts[i.Template]++
		if i.Template == 412600242 && i.Space != 1 {
			t.Fatal("avatar in ordinary bag")
		}
		if i.Template == 101010373 && (i.Space != 0 || i.Durability != 45) {
			t.Fatal("equipment metadata lost")
		}
	}
	if len(items) != 5 || counts[101010373] != 2 || counts[412600242] != 2 {
		t.Fatal(items)
	}
}
func TestAdminEquipmentFullBagDoesNotLoseMailOrGold(t *testing.T) {
	s, role := boosterStore(t)
	ctx := context.Background()
	for _, open := range []func(context.Context) error{s.OpenQuests, s.OpenMail, s.OpenAdmin} {
		if e := open(ctx); e != nil {
			t.Fatal(e)
		}
	}
	for slot := 9; slot <= 64; slot++ {
		if _, e := s.db.Exec("INSERT INTO items(character_id,space,slot,template,durability,origin) VALUES(?,0,?,101010373,45,?)", role, slot, fmt.Sprintf("fill%d", slot)); e != nil {
			t.Fatal(e)
		}
	}
	if _, e := s.AdminSendMail(ctx, "full-equipment-mail-test", role, "full", MailAssets{Gold: 100, Items: []MailAttachment{{Template: 101010373, Count: 1, Equipment: true, Durability: 45}}}); e != nil {
		t.Fatal(e)
	}
	mails, _ := s.Mails(ctx, role)
	if e := s.ClaimMailAssets(ctx, role, []uint64{mails[0].ID}); e == nil {
		t.Fatal("full bag claim accepted")
	}
	mails, _ = s.Mails(ctx, role)
	if mails[0].Assets.Gold != 100 || len(mails[0].Assets.Items) != 1 {
		t.Fatal("escrow lost")
	}
}
