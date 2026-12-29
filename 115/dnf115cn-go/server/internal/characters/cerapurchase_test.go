package characters

import (
	"context"
	"path/filepath"
	"testing"
)

// 请求排布来自 2026-09-16 用户真实购买捕获(明文 64 字节):条目数 1、支付方式 0、
// 商品号 106976。尾部多余字节是固定缓冲残留,不参与解析。
var capturedCeraPurchase = []byte{
	0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0xff, 0xe0,
	0xa1, 0x01, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00,
	0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
	0x00, 0xff, 0xff, 0x00, 0x00, 0x00, 0x00, 0x02,
	0x00, 0x00, 0x00, 0xff, 0xff, 0x00, 0x00, 0x00,
	0x00, 0x31, 0x00, 0x00, 0x00, 0xff, 0xff, 0x00,
	0x00, 0x00, 0x00, 0x0c, 0x00, 0x00, 0x00, 0xff,
	0xff, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
}

func TestDecodeCeraPurchaseReadsTheCapturedRequest(t *testing.T) {
	raw := capturedCeraPurchase
	if len(raw) != 64 {
		t.Fatalf("fixture is %d bytes, want the captured 64", len(raw))
	}
	p, e := DecodeCeraPurchase(raw)
	if e != nil {
		t.Fatal(e)
	}
	if p.PaymentMode != 0 {
		t.Fatalf("payment mode = %d, want 0 (Cera)", p.PaymentMode)
	}
	if len(p.Items) != 1 || p.Items[0].CommodityID != 106976 {
		t.Fatalf("items = %+v, want commodity 106976", p.Items)
	}
}

// 支付方式只受理实测过的 0(点券);条目数/长度不合的请求一律拒绝。
func TestDecodeCeraPurchaseRefusesForeignRequests(t *testing.T) {
	good := capturedCeraPurchase
	if _, e := DecodeCeraPurchase(good[:18]); e == nil {
		t.Fatal("a short request must be refused")
	}
	other := append([]byte(nil), good...)
	other[2] = 9
	if _, e := DecodeCeraPurchase(other); e == nil {
		t.Fatal("a row count that does not fit the body must be refused")
	}
	mode := append([]byte(nil), good...)
	mode[4] = 3
	if _, e := DecodeCeraPurchase(mode); e == nil {
		t.Fatal("an unsourced payment mode must be refused")
	}
	noCommodity := append([]byte(nil), good...)
	noCommodity[7], noCommodity[8], noCommodity[9], noCommodity[10] = 0, 0, 0, 0
	if _, e := DecodeCeraPurchase(noCommodity); e == nil {
		t.Fatal("a row without a commodity must be refused")
	}
}

// 扣点券与落物品在同一事务里:余额不足整笔回滚(钱不扣、东西不发)。
func TestPurchaseWithCeraIsAtomic(t *testing.T) {
	ctx := context.Background()
	s, e := Open(filepath.Join(t.TempDir(), "cera.db"))
	if e != nil {
		t.Fatal(e)
	}
	t.Cleanup(func() { s.Close() })
	if e = s.OpenGameplay(ctx); e != nil {
		t.Fatal(e)
	}
	if e = s.OpenQuests(ctx); e != nil {
		t.Fatal(e)
	}
	// 建列只发生在初始化/脚本里,请求路径不跑 DDL(见 openCeraWallet 的注释)。
	if e = s.EnsureCeraWallet(ctx); e != nil {
		t.Fatal(e)
	}
	role, e := s.Create(ctx, "CeraBuyer", 16, make([]byte, 12))
	if e != nil {
		t.Fatal(e)
	}
	if _, e = s.Cera(ctx, role.ID, 5000); e != nil {
		t.Fatal(e)
	}
	// 只补一次初值:买过东西之后,再读不能把配置里的初值又盖回去。
	if again, e := s.Cera(ctx, role.ID, 9999); e != nil || again != 5000 {
		t.Fatalf("seeding must happen once: got %d err %v", again, e)
	}
	place := ItemPlacement{Template: 2680314, Stackable: true, StackLimit: 100, SlotMin: 121, SlotMax: 176}
	after, granted, e := s.PurchaseWithCera(ctx, role.ID, 2280, "cerashop:test", place, 1)
	if e != nil {
		t.Fatal(e)
	}
	if after != 2720 {
		t.Fatalf("cera after = %d, want 2720", after)
	}
	if granted.Slot < 121 || granted.Slot > 176 {
		t.Fatalf("granted slot = %d, outside the material page", granted.Slot)
	}
	if _, _, e = s.PurchaseWithCera(ctx, role.ID, 999999, "cerashop:test2", place, 1); e == nil {
		t.Fatal("an unaffordable purchase must be refused")
	}
	var cera uint32
	if cera, e = s.StoredCera(ctx, role.ID); e != nil {
		t.Fatal(e)
	}
	if cera != 2720 {
		t.Fatalf("a refused purchase changed the balance to %d", cera)
	}
}
