package characters

import (
	"context"
	"path/filepath"
	"testing"
)

func TestEquipmentSwapKeepsBothInstancesAndRejectsStaleReplay(t *testing.T) {
	ctx := context.Background()
	s, e := Open(filepath.Join(t.TempDir(), "swap.sqlite"), Policy{InitialFatigue: 156})
	if e != nil {
		t.Fatal(e)
	}
	defer s.Close()
	r, e := s.Create(ctx, "swap-role", 0, make([]byte, 10))
	if e != nil {
		t.Fatal(e)
	}
	if e = s.OpenGameplay(ctx); e != nil {
		t.Fatal(e)
	}
	bag, e := s.Collect(ctx, r.ID, "swap:bag", 1001, 9)
	if e != nil {
		t.Fatal(e)
	}
	worn, e := s.Collect(ctx, r.ID, "swap:worn", 1002, 8)
	if e != nil {
		t.Fatal(e)
	}
	if _, e = s.MoveItem(ctx, r.ID, 0, worn.Slot, 3, 21, worn.Template); e != nil {
		t.Fatal(e)
	}
	result, e := s.SwapEquipmentSlots(ctx, r.ID, 0, bag.Slot, 3, 21, bag.Template, worn.Template)
	if e != nil {
		t.Fatal(e)
	}
	if !result.DestinationHad || result.SourceMoved.ID != bag.ID || result.SourceMoved.Space != 3 || result.SourceMoved.Slot != 21 || result.DestinationMoved.ID != worn.ID || result.DestinationMoved.Space != 0 || result.DestinationMoved.Slot != bag.Slot {
		t.Fatalf("swap result=%+v", result)
	}
	if _, e = s.SwapEquipmentSlots(ctx, r.ID, 0, bag.Slot, 3, 21, bag.Template, worn.Template); e == nil {
		t.Fatal("stale swap replay accepted")
	}
}

// SwapEquipmentSlots 以存档为事实:某一头的模板号是 0(客户端以为那格空着)时不再拒,
// 照存档里的那件办;报了一个对不上的非 0 号仍拒。
//
// 2026-09-17 实测:空间 1 里三件同模板武器装扮只推了一件给客户端,它以为另外两格是空的,
// 拖动时把空的那一头写成 id=0,于是 44 连拒——用户看到"装扮栏摆不动、装不上"。
func TestEquipmentSwapAcceptsClientBlindEndpoint(t *testing.T) {
	ctx := context.Background()
	s, e := Open(filepath.Join(t.TempDir(), "blind.sqlite"), Policy{InitialFatigue: 156})
	if e != nil {
		t.Fatal(e)
	}
	defer s.Close()
	r, e := s.Create(ctx, "blind-role", 0, make([]byte, 10))
	if e != nil {
		t.Fatal(e)
	}
	if e = s.OpenGameplay(ctx); e != nil {
		t.Fatal(e)
	}
	first, e := s.Collect(ctx, r.ID, "blind:first", 412600241, 8)
	if e != nil {
		t.Fatal(e)
	}
	second, e := s.Collect(ctx, r.ID, "blind:second", 412600242, 8)
	if e != nil {
		t.Fatal(e)
	}
	if _, e = s.MoveItem(ctx, r.ID, 0, first.Slot, 1, 10, first.Template); e != nil {
		t.Fatal(e)
	}
	if _, e = s.MoveItem(ctx, r.ID, 0, second.Slot, 1, 11, second.Template); e != nil {
		t.Fatal(e)
	}
	swapped, e := s.SwapEquipmentSlots(ctx, r.ID, 1, 10, 1, 11, first.Template, 0)
	if e != nil {
		t.Fatalf("client-blind destination rejected: %v", e)
	}
	if !swapped.DestinationHad || swapped.DestinationMoved.Template != second.Template ||
		swapped.DestinationMoved.Space != 1 || swapped.DestinationMoved.Slot != 10 {
		t.Fatalf("client-blind swap returned destination %+v had=%v", swapped.DestinationMoved, swapped.DestinationHad)
	}
	if swapped.SourceMoved.Template != first.Template || swapped.SourceMoved.Space != 1 || swapped.SourceMoved.Slot != 11 {
		t.Fatalf("client-blind swap returned source %+v", swapped.SourceMoved)
	}
	// 交换之后:格 10 是 second,格 11 是 first。源号报对、目标号报错 ⇒ 仍拒。
	if _, e = s.SwapEquipmentSlots(ctx, r.ID, 1, 11, 1, 10, first.Template, 424242); e == nil {
		t.Fatal("mismatched destination template accepted")
	}
	if _, e = s.SwapEquipmentSlots(ctx, r.ID, 1, 11, 1, 10, 999999, 0); e == nil {
		t.Fatal("mismatched source template accepted")
	}
}
