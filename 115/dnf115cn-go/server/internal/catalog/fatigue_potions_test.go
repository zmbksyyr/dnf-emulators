package catalog

import (
	"dnflocal/internal/pvf"
	"testing"
)

func TestFatiguePotionPolicyComesFromOwnSourceAndRejectsTimedInstances(t *testing.T) {
	c, e := LoadFatiguePotions("../../../data/catalog/fatigue-potions-v112.json", "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07")
	if e != nil {
		t.Fatal(e)
	}
	p := c.Items[10000541]
	if p.Source.SHA256 != "cc7bbbce0ac85ef46ed6d123b5822f1d806fd9398fb1264f21f546c361c15781" || p.Amount != 30 || !p.Village || !p.Dungeon {
		t.Fatal("source rule mismatch")
	}
	changed := p.Source
	changed.Cells = append([]pvf.Token(nil), p.Source.Cells...)
	for i, v := range changed.Cells {
		if v.Text == "[add fatigue]" {
			changed.Cells[i+1].Value = 47
		}
	}
	got, e := ParseFatiguePotion(123, changed)
	if e != nil || got.Amount != 47 {
		t.Fatal("amount hardcoded", got, e)
	}
	changed.Cells = append(changed.Cells, pvf.Token{Type: 3, Text: "[usable period]"}, pvf.Token{Type: 0, Value: 15})
	if _, e = ParseFatiguePotion(123, changed); e == nil {
		t.Fatal("relative expiry accepted without instance creation time")
	}
}
