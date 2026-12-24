package affix

import (
	"os"
	"path/filepath"
	"testing"
)

func TestParseValueMode(t *testing.T) {
	cases := map[string]ValueMode{"": ValueOff, "off": ValueOff, "zero": ValueZero, "level": ValueLevel, "raw": ValueRaw}
	for raw, want := range cases {
		got, err := ParseValueMode(raw)
		if err != nil || got != want {
			t.Fatalf("ParseValueMode(%q) = %v,%v want %v", raw, got, err, want)
		}
	}
	if _, err := ParseValueMode("nope"); err == nil {
		t.Fatal("expected invalid mode error")
	}
}

func TestSetValueModeLevelRequiresTable(t *testing.T) {
	if err := SetValueMode(ValueLevel, nil); err == nil {
		t.Fatal("level without table must fail")
	}
	if _, err := LoadValueLevelTable(filepath.Join(t.TempDir(), "missing.json")); err == nil {
		t.Fatal("missing table must fail")
	}
}

func TestAssignValuesModes(t *testing.T) {
	ResetValueMode()
	t.Cleanup(ResetValueMode)
	slots := []Slot{{Key: 100}, {Key: 200}}

	if err := AssignValues(slots, 0, 1); err != nil {
		t.Fatal(err)
	}
	if slots[0].Value != 0 || slots[1].Value != 0 {
		t.Fatalf("zero mode values: %+v", slots)
	}

	if err := SetValueMode(ValueRaw, nil); err != nil {
		t.Fatal(err)
	}
	if err := AssignValues(slots, 0, 1); err != nil {
		t.Fatal(err)
	}
	if slots[0].Value != 100 || slots[1].Value != 200 {
		t.Fatalf("raw mode values: %+v", slots)
	}

	path := filepath.Join(t.TempDir(), "affix_value_levels.json")
	body := `{"version":1,"rarities":{"0":{"min":11,"max":20}}}`
	if err := os.WriteFile(path, []byte(body), 0o644); err != nil {
		t.Fatal(err)
	}
	table, err := LoadValueLevelTable(path)
	if err != nil {
		t.Fatal(err)
	}
	if err := SetValueMode(ValueLevel, table); err != nil {
		t.Fatal(err)
	}
	if err := AssignSlotValue(&slots[0], 0, newSplitMix64(1)); err != nil || slots[0].Value != 11 {
		t.Fatalf("level mode value: %+v err=%v", slots[0], err)
	}
	if err := AssignSlotValue(&slots[1], 9, newSplitMix64(1)); err == nil {
		t.Fatal("missing rarity must fail")
	}
}

// 交付的 configs/affix_value_levels.json 必须能直接被 level 模式装载。
func TestShippedValueLevelTableLoads(t *testing.T) {
	ResetValueMode()
	t.Cleanup(ResetValueMode)
	table, err := LoadValueLevelTable("../../configs/affix_value_levels.json")
	if err != nil {
		t.Fatalf("shipped value table rejected: %v", err)
	}
	if err := SetValueMode(ValueLevel, table); err != nil {
		t.Fatalf("SetValueMode(level): %v", err)
	}
	if CurrentValueMode() != ValueLevel {
		t.Fatalf("mode = %d, want level", CurrentValueMode())
	}
}

func TestLoadValueLevelTableTiers(t *testing.T) {
	dir := t.TempDir()
	write := func(name, body string) string {
		path := filepath.Join(dir, name)
		if err := os.WriteFile(path, []byte(body), 0o644); err != nil {
			t.Fatal(err)
		}
		return path
	}
	good := `{"version":2,"rarities":{"6":{"min":30,"max":40,"tiers":[
		{"min":30,"max":36,"weight":7600},
		{"min":37,"max":38,"weight":1600},
		{"min":39,"max":39,"weight":500},
		{"min":40,"max":40,"weight":300}]}}}`
	if _, err := LoadValueLevelTable(write("good.json", good)); err != nil {
		t.Fatalf("valid tier table rejected: %v", err)
	}
	bad := map[string]string{
		"gap":       `{"version":2,"rarities":{"6":{"min":30,"max":40,"tiers":[{"min":30,"max":35,"weight":7600},{"min":37,"max":38,"weight":1600},{"min":39,"max":39,"weight":500},{"min":40,"max":40,"weight":300}]}}}`,
		"overlap":   `{"version":2,"rarities":{"6":{"min":30,"max":40,"tiers":[{"min":30,"max":36,"weight":7600},{"min":36,"max":38,"weight":1600},{"min":39,"max":39,"weight":500},{"min":40,"max":40,"weight":300}]}}}`,
		"weights":   `{"version":2,"rarities":{"6":{"min":30,"max":40,"tiers":[{"min":30,"max":36,"weight":7000},{"min":37,"max":38,"weight":1600},{"min":39,"max":39,"weight":500},{"min":40,"max":40,"weight":300}]}}}`,
		"ending":    `{"version":2,"rarities":{"6":{"min":30,"max":40,"tiers":[{"min":30,"max":36,"weight":7600},{"min":37,"max":38,"weight":1600},{"min":39,"max":39,"weight":500},{"min":40,"max":41,"weight":300}]}}}`,
		"count":     `{"version":2,"rarities":{"6":{"min":30,"max":40,"tiers":[{"min":30,"max":36,"weight":9700},{"min":37,"max":40,"weight":300}]}}}`,
		"version":   `{"version":1,"rarities":{"6":{"min":30,"max":40,"tiers":[{"min":30,"max":36,"weight":7600},{"min":37,"max":38,"weight":1600},{"min":39,"max":39,"weight":500},{"min":40,"max":40,"weight":300}]}}}`,
		"zeroWight": `{"version":2,"rarities":{"6":{"min":30,"max":40,"tiers":[{"min":30,"max":36,"weight":7600},{"min":37,"max":38,"weight":1600},{"min":39,"max":39,"weight":0},{"min":40,"max":40,"weight":800}]}}}`,
	}
	for name, body := range bad {
		if _, err := LoadValueLevelTable(write(name+".json", body)); err == nil {
			t.Fatalf("%s table must fail", name)
		}
	}
}

func TestAssignValuesTiersDeterministic(t *testing.T) {
	ResetValueMode()
	t.Cleanup(ResetValueMode)
	path := filepath.Join(t.TempDir(), "affix_value_levels.json")
	body := `{"version":2,"rarities":{"6":{"min":30,"max":40,"tiers":[
		{"min":30,"max":36,"weight":7600},
		{"min":37,"max":38,"weight":1600},
		{"min":39,"max":39,"weight":500},
		{"min":40,"max":40,"weight":300}]}}}`
	if err := os.WriteFile(path, []byte(body), 0o644); err != nil {
		t.Fatal(err)
	}
	table, err := LoadValueLevelTable(path)
	if err != nil {
		t.Fatal(err)
	}
	if err := SetValueMode(ValueLevel, table); err != nil {
		t.Fatal(err)
	}
	draw := func(seed uint64) []Slot {
		slots := []Slot{{Key: 100}, {Key: 200}, {Key: 300}, {Key: 400}}
		if err := AssignValues(slots, 6, seed); err != nil {
			t.Fatal(err)
		}
		return slots
	}
	first, second := draw(42), draw(42)
	for i := range first {
		if first[i] != second[i] {
			t.Fatalf("seed 42 not deterministic: %+v vs %+v", first, second)
		}
		if first[i].Value < 30 || first[i].Value > 40 {
			t.Fatalf("value %d outside [30,40]", first[i].Value)
		}
	}
	if diff := draw(43); diff[0] == first[0] && diff[1] == first[1] && diff[2] == first[2] && diff[3] == first[3] {
		t.Fatal("different seeds should change the draw")
	}
	if err := AssignValues([]Slot{{Key: 1}}, 9, 1); err == nil {
		t.Fatal("missing rarity must fail")
	}
}
