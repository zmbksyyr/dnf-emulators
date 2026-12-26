package tutorial

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"encoding/binary"
	"path/filepath"
	"testing"
)

func TestCapturedCurrentUnsealRequestUsesPVFPlanAndCurrentItemLayout(t *testing.T) {
	ctx := context.Background()
	gameplay, err := catalog.LoadGameplay("../../../data/catalog/gameplay.json", "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07")
	if err != nil {
		t.Fatal(err)
	}
	randomOptions, err := catalog.LoadRandomOptions("../../../data/catalog/random-options.json", gameplay.Source.Checksum)
	if err != nil {
		t.Fatal(err)
	}
	store, err := characters.Open(filepath.Join(t.TempDir(), "unseal.sqlite"))
	if err != nil {
		t.Fatal(err)
	}
	defer store.Close()
	if err = store.OpenGameplay(ctx); err != nil {
		t.Fatal(err)
	}
	if err = store.OpenQuests(ctx); err != nil {
		t.Fatal(err)
	}
	role, err := store.Create(ctx, "UnsealCurrent", 0, make([]byte, 12))
	if err != nil {
		t.Fatal(err)
	}
	if _, err = store.CollectGold(ctx, role.ID, "seed", 200); err != nil {
		t.Fatal(err)
	}
	item, err := store.Collect(ctx, role.ID, "quest-sword", 101040191, 48)
	if err != nil {
		t.Fatal(err)
	}
	request := make([]byte, 8)
	binary.LittleEndian.PutUint16(request, item.Slot)
	binary.LittleEndian.PutUint16(request[2:], 0xffff)
	session := Session{Store: store, Role: role.ID, Gameplay: &gameplay, RandomOptions: &randomOptions}
	packets, err := session.Handle(393, request)
	if err != nil {
		t.Fatal(err)
	}
	if len(packets) != 3 || packets[0].ID != 14 || packets[1].ID != 14 || packets[2].ID != 393 || len(packets[0].Body) != 215 || packets[0].Body[3+0x47] < 1 || packets[0].Body[3+0x47] > 2 || packets[0].Body[3+0x52] != 0xff || len(packets[2].Body) != 1 || packets[2].Body[0] != 1 {
		t.Fatalf("unseal packets=%+v", packets)
	}
	if balance, err := store.Gold(ctx, role.ID); err != nil || balance != 100 {
		t.Fatal(balance, err)
	}
}
