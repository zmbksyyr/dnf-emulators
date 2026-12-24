package catalog

import (
	"os"
	"strings"
	"testing"
)

// A native text export is an audit fixture only; runtime reads the PVF archive.
func TestPrimerCollectionNativeSourceAndChanges(t *testing.T) {
	raw, err := os.ReadFile("testdata/primercollection.cos")
	if err != nil {
		t.Fatal(err)
	}
	r, err := ParsePrimerCollection(string(raw))
	if err != nil {
		t.Fatal(err)
	}
	if len(r.Groups) != 13 || r.Maximum != 9999 || r.ExchangeTake != 30 || r.ExchangeGive != 9 || len(r.Craft) != 2 {
		t.Fatalf("native rules: %+v", r)
	}
	if g, ok := r.GroupForItem(100401598, true); !ok || g.Piece != 10415215 {
		t.Fatalf("native craft group: %+v %v", g, ok)
	}
	if _, ok := r.GroupForItem(100401596, true); ok {
		t.Fatal("non-craftable member accepted")
	}
	changed := strings.Replace(string(raw), "[exchange rate] 30 9", "[exchange rate] 17 5", 1)
	changed = strings.Replace(changed, "[required piece] 1000", "[required piece] 87", 1)
	r, err = ParsePrimerCollection(changed)
	if err != nil || r.ExchangeTake != 17 || r.ExchangeGive != 5 || r.Craft["epic"].Pieces != 87 {
		t.Fatalf("rules do not follow source: %+v %v", r, err)
	}
	for _, change := range [][2]string{
		{"[max piece] 9999", "[max piece] 0"},
		{"[exchange rate] 30 9", "[exchange rate] 0 9"},
		{"[piece index] 10415215", "[piece index] 10415214"},
		{"[required piece] 1000", "[required piece] 10000"},
		{"[rarity] `epic`", "[rarity] `invented`"},
	} {
		if _, err = ParsePrimerCollection(strings.Replace(string(raw), change[0], change[1], 1)); err == nil {
			t.Fatalf("accepted malformed source %v", change)
		}
	}
}
