package main

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"dnflocal/internal/pvf"
	"encoding/binary"
	"path/filepath"
	"testing"
)

func TestMailGoldAndStackHandlerFlow(t *testing.T) {
	old := itemByTemplate
	t.Cleanup(func() { itemByTemplate = old })
	itemByTemplate = func(id uint32) (catalog.Item, bool) {
		return catalog.Item{ID: id, Kind: "[material]", Stackable: true, StackLimit: 100, Source: catalog.Script{SHA256: "fixture", Cells: []pvf.Token{{Type: 3, Text: "[attach type]"}, {Type: 6, Text: "[trade]"}, {Type: 3, Text: "[price]"}, {Type: 0, Value: 0}}}}, id == 1000
	}
	ctx := context.Background()
	s, e := characters.Open(filepath.Join(t.TempDir(), "flow.sqlite"))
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
	if _, e = s.CollectGold(ctx, from.ID, "fixture", 5000); e != nil {
		t.Fatal(e)
	}
	item, e := s.GrantBagItem(ctx, from.ID, "fixture-item", 1000, 4, 100, "[material]")
	if e != nil {
		t.Fatal(e)
	}
	request := append(binary.LittleEndian.AppendUint32(nil, uint32(len(to.Name))), []byte(to.Name)...)
	request = binary.LittleEndian.AppendUint32(request, 500)
	request = append(request, 0)
	request = binary.LittleEndian.AppendUint16(request, item.Slot)
	request = binary.LittleEndian.AppendUint32(request, 1000)
	request = binary.LittleEndian.AppendUint32(request, 2)
	request = binary.LittleEndian.AppendUint32(request, 2)
	request = append(request, 'h', 'i', 0, 0, 0, 0, 0)
	p, e := mailboxPackets(ctx, s, from, 94, request, "send")
	if e != nil || p[1].ID != 13 {
		t.Fatal(p, e)
	}
	mails, e := s.Mails(ctx, to.ID)
	if e != nil || len(mails) != 1 {
		t.Fatal(mails, e)
	}
	claim := binary.LittleEndian.AppendUint64([]byte{0, 1, 0, 0, 0}, mails[0].ID)
	p, e = mailboxPackets(ctx, s, to, 95, claim, "claim")
	if e != nil || len(p) != 4 || p[0].ID != 95 || len(p[0].Body) != 26 || p[2].ID != 13 || p[3].ID != 97 {
		t.Fatal(p, e)
	}
	if binary.LittleEndian.Uint64(p[0].Body[14:22]) != mails[0].ID {
		t.Fatal("claim did not identify the displayed attachment")
	}
	if _, e = mailboxPackets(ctx, s, to, 95, claim, "repeat"); e != nil {
		t.Fatal(e)
	}
	gold, _ := s.Gold(ctx, to.ID)
	if gold != 500 {
		t.Fatal(gold)
	}
}
