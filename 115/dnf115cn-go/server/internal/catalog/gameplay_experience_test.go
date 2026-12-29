package catalog

import (
	"dnflocal/internal/pvf"
	"testing"
)

func testMonsterExpCells(valueAt func(level int) int32) []pvf.Token {
	cells := make([]pvf.Token, 0, 600)
	for level := 1; level <= 300; level++ {
		cells = append(cells, pvf.Token{Type: 0, Value: int32(level)}, pvf.Token{Type: 0, Value: valueAt(level)})
	}
	return cells
}

func TestMonsterExperienceCurveParsesRealValuesAndIndex(t *testing.T) {
	cells := testMonsterExpCells(func(level int) int32 {
		switch level {
		case 1:
			return 30
		case 2:
			return 60
		case 3:
			return 72
		case 300:
			return 64906
		}
		return int32(100 + level)
	})
	curve, err := parseMonsterExperienceCurve(cells)
	if err != nil {
		t.Fatal(err)
	}
	if len(curve) != 300 || curve[1] != 30 || curve[2] != 60 || curve[3] != 72 || curve[300] != 64906 {
		t.Fatalf("curve values=%v", curve)
	}
	g := Gameplay{MonsterExperience: curve}
	if got := g.OrdinaryExperience(0); got != 0 {
		t.Fatalf("level0 experience=%d", got)
	}
	if got := g.OrdinaryExperience(1); got != 30 {
		t.Fatalf("level1 experience=%d", got)
	}
	if got := g.OrdinaryExperience(255); got != 355 {
		t.Fatalf("level255 experience=%d", got)
	}
}

func TestMonsterExperienceCurveRejectsMalformedTables(t *testing.T) {
	good := testMonsterExpCells(func(level int) int32 { return int32(level) })
	cases := []struct {
		name   string
		mutate func([]pvf.Token) []pvf.Token
	}{
		{"short", func(c []pvf.Token) []pvf.Token { return c[:599] }},
		{"long", func(c []pvf.Token) []pvf.Token { return append(c, pvf.Token{Type: 0, Value: 1}) }},
		{"wrong-level", func(c []pvf.Token) []pvf.Token { c[0].Value = 2; return c }},
		{"zero-value", func(c []pvf.Token) []pvf.Token { c[1].Value = 0; return c }},
		{"negative-value", func(c []pvf.Token) []pvf.Token { c[599].Value = -1; return c }},
		{"float-cell", func(c []pvf.Token) []pvf.Token { c[3] = pvf.Token{Type: 2, Number: 30}; return c }},
	}
	for _, tc := range cases {
		t.Run(tc.name, func(t *testing.T) {
			if _, err := parseMonsterExperienceCurve(tc.mutate(append([]pvf.Token(nil), good...))); err == nil {
				t.Fatal("malformed curve accepted")
			}
		})
	}
}
