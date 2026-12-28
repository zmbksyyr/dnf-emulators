package catalog

import "testing"

func TestRaidCOSLocalizationDoesNotBlockMonsterRules(t *testing.T) {
	// This layout comes from asrahanmonster.cos: localized tooltip fields
	// coexist with numeric monster identity and coordinates.
	for _, tc := range []struct {
		name string
		id   string
		want uint32
	}{
		{"AsrahanRaid_Dungeon_Fors", "109016288", 109016288},
		{"Changed_Source_Name", "12345", 12345},
	} {
		cells, err := bakalTextTokens("[MONSTERS]\n[MONSTER INFO]\n" +
			"[MONSTER TYPE] `fors`\n[MONSTER INDEX] " + tc.id + "\n" +
			"[POSITION] 780 320\n[TOOLTIP INFO]\n[NAME] <20::" + tc.name + ">\n" +
			"[EXPLAIN] <20::Tooltip_Explain>\n[/TOOLTIP INFO]\n" +
			"[/MONSTER INFO]\n[/MONSTERS]")
		if err != nil {
			t.Fatal(err)
		}
		refs := 0
		for _, cell := range cells {
			if cell.Type == 8 {
				refs++
				if cell.Reference == "" || cell.Text != "" || cell.Value != 0 {
					t.Fatalf("localization reference became content: %+v", cell)
				}
			}
		}
		if refs != 2 {
			t.Fatalf("lost tooltip references: %d", refs)
		}
		rules, err := ParseAsrahanMonsterSource(ScriptRecord{Path: "fixture.cos", SHA256: "fixture", Cells: cells})
		if err != nil {
			t.Fatal(err)
		}
		monster := rules.Monsters["fors"]
		if monster.Template != tc.want || monster.X != 780 || monster.Y != 320 {
			t.Fatalf("monster rules no longer follow source: %+v", monster)
		}
	}
}

func TestRaidCOSRejectsMalformedReferencesAndNonNumericIdentity(t *testing.T) {
	for _, word := range []string{"<20::>", "<20::name", "<bad::name>", "<-1::name>", "unknown"} {
		if _, err := bakalTextTokens("[NAME] " + word); err == nil {
			t.Errorf("accepted invalid token %q", word)
		}
	}
	cells, err := bakalTextTokens("[MONSTERS] [MONSTER INFO] [MONSTER TYPE] `fors` " +
		"[MONSTER INDEX] <20::name> [POSITION] 780 320 [/MONSTER INFO] [/MONSTERS]")
	if err != nil {
		t.Fatal(err)
	}
	if _, err := ParseAsrahanMonsterSource(ScriptRecord{Path: "fixture.cos", SHA256: "fixture", Cells: cells}); err == nil {
		t.Fatal("localized name was accepted as a monster template")
	}
}
