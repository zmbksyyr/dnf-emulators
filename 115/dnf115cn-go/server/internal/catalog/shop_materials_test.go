package catalog

import (
	"dnflocal/internal/pvf"
	"testing"
)

func TestShopMaterialPairsAndRealDanjinCost(t *testing.T) {
	shops, e := LoadShops("../../../data/catalog/shops-v118.json", "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07")
	if e != nil {
		t.Fatal(e)
	}
	v, e := shops.Item(15, 2, 3, 490711329)
	if e != nil || len(v.PurchaseMaterials) != 1 || v.PurchaseMaterials[0].Template != 490708135 || v.PurchaseMaterials[0].Amount != 1 {
		t.Fatal(v, e)
	}
	s := Script{Cells: []pvf.Token{{Type: 3, Text: "[need material]"}, {Type: 0, Value: 12}, {Type: 0, Value: 2}, {Type: 0, Value: 13}, {Type: 0, Value: 3}}}
	v2, e := ShopMaterialCost(s)
	if e != nil || len(v2) != 2 {
		t.Fatal(v2, e)
	}
	s.Cells = s.Cells[:len(s.Cells)-1]
	if _, e = ShopMaterialCost(s); e == nil {
		t.Fatal("truncated cost accepted")
	}
}
