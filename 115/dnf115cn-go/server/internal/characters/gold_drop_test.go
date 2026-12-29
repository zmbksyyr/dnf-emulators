package characters

import (
	"context"
	"testing"
)

func TestGoldPickupIsDurableAndNotAnInventoryPlaceholder(t *testing.T) {
	ctx := context.Background()
	path := a01TestDBPath(t, "gold.db")
	s, e := Open(path)
	if e != nil {
		t.Fatal(e)
	}
	defer func() { s.Close() }()
	if e = s.OpenGameplay(ctx); e != nil {
		t.Fatal(e)
	}
	if e = s.OpenQuests(ctx); e != nil {
		t.Fatal(e)
	}
	// 钱包表在 2026-09-16 那轮加了 cera、cera_seeded 两列。捡金币的 INSERT 必须能在
	// 加过列的表上工作 —— 不带列名的写法会以"4 列只给 2 个值"失败,表现为"金币不自动捡"。
	if e = s.EnsureCeraWallet(ctx); e != nil {
		t.Fatal(e)
	}
	r, e := s.Create(ctx, "GoldTest", 0, make([]byte, 12))
	if e != nil {
		t.Fatal(e)
	}
	for n := 0; n < 2; n++ {
		balance, e := s.CollectGold(ctx, r.ID, "owned-drop", 17)
		if e != nil || balance != 17 {
			t.Fatal(balance, e)
		}
	}
	s.Close()
	s, e = Open(path)
	if e != nil {
		t.Fatal(e)
	}
	defer func() { s.Close() }()
	balance, e := s.Gold(ctx, r.ID)
	if e != nil || balance != 17 {
		t.Fatal(balance, e)
	}
	items, e := s.Items(ctx, r.ID)
	if e != nil || len(items) != 0 {
		t.Fatal("gold inserted into inventory", items, e)
	}
	if _, e = s.CollectGold(ctx, r.ID, "owned-drop", 18); e == nil {
		t.Fatal("gold replay identity changed")
	}
}
