package catalog

import (
	"dnflocal/internal/pvf"
	"testing"
)

func TestWeightedBoxRejectsMultipleGroupsAndUnknownMode(t *testing.T) {
	tag := func(s string) pvf.Token { return pvf.Token{Type: 3, Text: s} }
	num := func(n int32) pvf.Token { return pvf.Token{Type: 0, Value: n} }
	s := Script{Cells: []pvf.Token{tag("[stackable type]"), {Type: 6, Text: "[booster]"}, num(0), tag("[booster info]"), tag("[etc]"), num(1), num(1000), num(10000), num(2), tag("[/etc]"), tag("[/booster info]")}}
	r, e := ParseWeightedBox(1, s)
	if e != nil || len(r.Booster) != 1 || r.Booster[0].Count != 2 {
		t.Fatal(r, e)
	}
	s.Cells[5] = num(2)
	if _, e = ParseWeightedBox(1, s); e == nil {
		t.Fatal("unresolved mode accepted")
	}
	s.Cells[5] = num(1)
	s.Cells = append(s.Cells[:10], tag("[equipment]"), num(1), num(10), num(10000), num(1), tag("[/equipment]"), tag("[/booster info]"))
	if _, e = ParseWeightedBox(1, s); e == nil {
		t.Fatal("partial reward group accepted")
	}
}
