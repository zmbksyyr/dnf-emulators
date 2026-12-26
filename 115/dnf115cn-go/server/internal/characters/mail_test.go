package characters

import (
	"context"
	"path/filepath"
	"testing"
)

func TestTextMailAtomicPostageReceiptAndOfflineRestore(t *testing.T) {
	ctx := context.Background()
	path := filepath.Join(t.TempDir(), "mail.sqlite")
	s, e := Open(path)
	if e != nil {
		t.Fatal(e)
	}
	defer func() { s.Close() }()
	if e = s.OpenQuests(ctx); e != nil {
		t.Fatal(e)
	}
	if e = s.OpenMail(ctx); e != nil {
		t.Fatal(e)
	}
	from, e := s.Create(ctx, "Sender", 0, make([]byte, 12))
	if e != nil {
		t.Fatal(e)
	}
	to, e := s.Create(ctx, "Receiver", 0, make([]byte, 12))
	if e != nil {
		t.Fatal(e)
	}
	if _, e = s.db.Exec("INSERT INTO wallets(character_id,gold) VALUES(?,250)", from.ID); e != nil {
		t.Fatal(e)
	}
	for n := 0; n < 2; n++ {
		id, e := s.SendTextMail(ctx, from.ID, to.Name, "测试邮件", "connection:request1", 1700000000, 100)
		if e != nil || id == 0 {
			t.Fatal(id, e)
		}
	}
	gold, e := s.Gold(ctx, from.ID)
	if e != nil || gold != 150 {
		t.Fatal(gold, e)
	}
	if _, e = s.SendTextMail(ctx, from.ID, "Missing", "text", "missing", 1700000000, 100); e == nil {
		t.Fatal("missing recipient accepted")
	}
	if _, e = s.SendTextMail(ctx, from.ID, from.Name, "text", "self", 1700000000, 100); e == nil {
		t.Fatal("self accepted")
	}
	if _, e = s.SendTextMail(ctx, from.ID, to.Name, "other", "connection:request1", 1700000000, 100); e == nil {
		t.Fatal("receipt conflict accepted")
	}
	if _, e = s.SendTextMail(ctx, from.ID, to.Name, "expensive", "expensive", 1700000000, 200); e == nil {
		t.Fatal("postage overdraw")
	}
	gold, _ = s.Gold(ctx, from.ID)
	if gold != 150 {
		t.Fatal("failure debited postage")
	}
	if e = s.Close(); e != nil {
		t.Fatal(e)
	}
	s, e = Open(path)
	if e != nil {
		t.Fatal(e)
	}
	mails, e := s.Mails(ctx, to.ID)
	if e != nil || len(mails) != 1 || mails[0].Body != "测试邮件" || mails[0].Sender != from.Name {
		t.Fatal(mails, e)
	}
	wrong, e := s.Mails(ctx, from.ID)
	if e != nil || len(wrong) != 0 {
		t.Fatal("ownership leak", wrong, e)
	}
}
