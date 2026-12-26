package tutorial

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"encoding/binary"
	"encoding/hex"
	"path/filepath"
	"testing"
)

func TestCapturedGoldDiscardCreatesPickupableSceneDrop(t *testing.T) {
	ctx := context.Background()
	store, err := characters.Open(filepath.Join(t.TempDir(), "discard.sqlite"))
	if err != nil {
		t.Fatal(err)
	}
	defer store.Close()
	if err = store.OpenQuests(ctx); err != nil {
		t.Fatal(err)
	}
	role, err := store.Create(ctx, "SceneDiscard", 0, make([]byte, 12))
	if err != nil {
		t.Fatal(err)
	}
	if _, err = store.CollectGold(ctx, role.ID, "seed", 50); err != nil {
		t.Fatal(err)
	}
	session := Session{
		Actor:    uint16(role.ID),
		Role:     role.ID,
		Store:    store,
		Gameplay: &catalog.Gameplay{},
		Active:   true,
		Loaded:   true,
		Room:     catalog.Room{ID: 100008881},
		Run:      "discard-fixture",
	}
	request, err := hex.DecodeString("c701f7000000000a0000000000000000")
	if err != nil {
		t.Fatal(err)
	}
	packets, err := session.Handle(47, request)
	if err != nil {
		t.Fatal(err)
	}
	if len(packets) != 3 || packets[0].ID != 40 || len(packets[0].Body) != 225 || packets[1].ID != 47 || packets[2].ID != 14 {
		t.Fatalf("discard packets=%+v", packets)
	}
	object := binary.LittleEndian.Uint32(packets[0].Body[6:10])
	if object == 0 || binary.LittleEndian.Uint32(packets[1].Body[4:8]) != 10 {
		t.Fatalf("discard object/ack shifted: object=%d ack=%x", object, packets[1].Body)
	}
	if balance, err := store.Gold(ctx, role.ID); err != nil || balance != 40 {
		t.Fatal(balance, err)
	}

	pickup := make([]byte, 21)
	binary.LittleEndian.PutUint32(pickup, object)
	picked, err := session.Handle(43, pickup)
	if err != nil {
		t.Fatal(err)
	}
	// 【§8 防复发锁】拾取只回ack + 当前逐成员无条件读取的55字节NOTI39(19/23字节实测CMD217断线;
	// 47字节明细数0实测无飘字),不再发op14钱包总额。
	if len(picked) != 2 || picked[0].ID != 43 || picked[1].ID != 39 || len(picked[1].Body) != 55 {
		t.Fatalf("pickup packets=%+v", picked)
	}
	if picked[1].Body[6] != 1 || binary.LittleEndian.Uint32(picked[1].Body[7:11]) != 10 || picked[1].Body[11] != 1 {
		t.Fatalf("picked gold amount not carried: %x", picked[1].Body)
	}
	if balance, err := store.Gold(ctx, role.ID); err != nil || balance != 50 {
		t.Fatal(balance, err)
	}
}
