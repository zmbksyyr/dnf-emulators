package main

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"encoding/binary"
	"path/filepath"
	"testing"
)

func TestLocalMailSendReceiveReadAndRejectAssets(t *testing.T) {
	ctx := context.Background()
	s, e := characters.Open(filepath.Join(t.TempDir(), "mail.sqlite"))
	if e != nil {
		t.Fatal(e)
	}
	defer s.Close()
	if e = s.OpenGameplay(ctx); e != nil {
		t.Fatal(e)
	}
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
	to, e := s.Create(ctx, "Receiver", 11, make([]byte, 12))
	if e != nil {
		t.Fatal(e)
	}
	if e = s.AcceptQuest(ctx, from.ID, 1, "test", 0); e != nil {
		t.Fatal(e)
	}
	if _, e = s.FinishQuest(ctx, from.ID, 1, "test", catalog.QuestReward{Gold: 250}, func(uint64) byte { return 1 }); e != nil {
		t.Fatal(e)
	}
	text := func(b []byte, v string) []byte {
		return append(binary.LittleEndian.AppendUint32(b, uint32(len(v))), []byte(v)...)
	}
	query := append(text(nil, to.Name), 0)
	p, e := mailboxPackets(ctx, s, from, 324, query, "query")
	if e != nil || len(p) != 1 || p[0].ID != 324 {
		t.Fatal(p, e)
	}
	request := text(nil, to.Name)
	request = binary.LittleEndian.AppendUint32(request, 0)
	request = append(request, make([]byte, 11)...)
	request = text(request, "hello")
	request = append(request, make([]byte, 5)...)
	p, e = mailboxPackets(ctx, s, from, 94, request, "send1")
	if e != nil || len(p) != 2 || p[0].ID != 94 {
		t.Fatal(p, e)
	}
	if _, e = mailboxPackets(ctx, s, from, 94, request, "send1"); e != nil {
		t.Fatal(e)
	}
	gold, _ := s.Gold(ctx, from.ID)
	if gold != 150 {
		t.Fatal("postage repeated", gold)
	}
	mails, e := s.Mails(ctx, to.ID)
	if e != nil || len(mails) != 1 {
		t.Fatal(mails, e)
	}
	p, e = mailboxPackets(ctx, s, to, 96, make([]byte, 8), "open")
	if e != nil || len(p) != 2 || p[1].ID != 97 {
		t.Fatal(p, e)
	}
	read := binary.LittleEndian.AppendUint64([]byte{1, 0, 0, 0}, mails[0].ID)
	read = binary.LittleEndian.AppendUint16(read, 2)
	if _, e = mailboxPackets(ctx, s, from, 134, read, "wrong"); e == nil {
		t.Fatal("read other character mail")
	}
	if _, e = mailboxPackets(ctx, s, to, 134, read, "read"); e != nil {
		t.Fatal(e)
	}
	bad := append([]byte(nil), request...)
	binary.LittleEndian.PutUint32(bad[4+len(to.Name):], 100)
	if _, e = mailboxPackets(ctx, s, from, 94, bad, "gold"); e == nil {
		t.Fatal("unsupported gold accepted")
	}
	if _, e = mailboxPackets(ctx, s, to, 95, make([]byte, 8), "extract"); e == nil {
		t.Fatal("false extraction success")
	}
	gold, _ = s.Gold(ctx, from.ID)
	if gold != 150 {
		t.Fatal("rejection changed wallet")
	}
	mails, e = s.Mails(ctx, to.ID)
	if e != nil || len(mails) != 1 || mails[0].State != 2 {
		t.Fatal(mails, e)
	}
	binary.LittleEndian.PutUint16(read[len(read)-2:], 0)
	if _, e = mailboxPackets(ctx, s, to, 134, read, "delete"); e != nil {
		t.Fatal(e)
	}
	if _, e = mailboxPackets(ctx, s, to, 134, read, "delete-repeat"); e != nil {
		t.Fatal(e)
	}
	mails, e = s.Mails(ctx, to.ID)
	if e != nil || len(mails) != 0 {
		t.Fatal("deleted mail still visible", mails, e)
	}
}
