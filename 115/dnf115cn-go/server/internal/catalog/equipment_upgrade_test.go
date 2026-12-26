package catalog

import (
	"os"
	"strings"
	"testing"

	"dnflocal/internal/pvf"
)

func TestEquipmentUpgradeCatalogTextTablesSynthetic(t *testing.T) {
	upgradeText := strings.Join([]string{
		`[equipment upgrade group]`,
		`[equipment level] 110`,
		`[upgrade list]`,
		`100051198 100051204`,
		`100061081 100061087`,
		`[/upgrade list]`,
		`[required option exp] 0`,
		`[required item]`,
		`10327283 300`,
		`0 200000`,
		`[/required item]`,
		`[/equipment upgrade group]`,
		`[sacrosanct upgrade group]`,
		`[upgrade list]`,
		`100090732 100081088`,
		`[/upgrade list]`,
		`[required option level] 80`,
		`[required item]`,
		`10361514 1`,
		`[/required item]`,
		`[/sacrosanct upgrade group]`,
	}, "\r\n")
	limitText := "[account limit count] 40\r\n[limit item list]\r\n100090732 100140711\r\n[/limit item list]\r\n"
	levels := []pvf.Token{
		{Type: 3, Text: "[random option level design info]"},
		{Type: 0, Value: 0},
		{Type: 0, Value: 80},
		{Type: 0, Value: 2808799},
		{Type: 0, Value: 81},
		{Type: 0, Value: 2900000},
		{Type: 3, Text: "[/random option level design info]"},
		{Type: 3, Text: "[random option level design info]"},
		{Type: 0, Value: 110},
		{Type: 0, Value: 80},
		{Type: 9, Value: 0x00000001},
		{Type: 9, Value: 0x32a2c0de},
		{Type: 3, Text: "[/random option level design info]"},
	}
	cat, err := parseEquipmentUpgradeCatalog(upgradeText, limitText, levels, &UpgradeTicketCatalog{})
	if err != nil {
		t.Fatalf("parse: %v", err)
	}
	g1, ok := cat.Group(1)
	if !ok || len(g1.Upgrades) != 2 || g1.Upgrades[100051198] != 100051204 || g1.RequiredOptionLevel != 0 ||
		len(g1.Costs) != 2 || g1.Costs[0] != (EquipmentUpgradeCost{Item: 10327283, Count: 300}) ||
		g1.Costs[1] != (EquipmentUpgradeCost{Item: 0, Count: 200000}) {
		t.Fatalf("group1 = %+v", g1)
	}
	g2, ok := cat.Group(2)
	if !ok || g2.Upgrades[100090732] != 100081088 || g2.RequiredOptionLevel != 80 || len(g2.Costs) != 1 || g2.Costs[0].Item != 10361514 {
		t.Fatalf("group2 = %+v", g2)
	}
	if cat.AccountLimit != 40 || len(cat.Limited) != 2 {
		t.Fatalf("limit = %d/%v", cat.AccountLimit, cat.Limited)
	}
	if got := cat.OptionLevel(105, 2808798); got != 0 {
		t.Fatalf("level exp-1 = %d, want 0", got)
	}
	if got := cat.OptionLevel(105, 2808799); got != 80 {
		t.Fatalf("level at threshold = %d, want 80", got)
	}
	if got := cat.OptionLevel(105, 2900000); got != 81 {
		t.Fatalf("level above threshold = %d, want 81", got)
	}
	if got := cat.OptionLevel(110, 0x32a2c0de); got != 0 {
		t.Fatalf("64-bit below threshold = %d, want 0", got)
	}
	if got := cat.OptionLevel(110, 0x0000000132a2c0de); got != 80 {
		t.Fatalf("64-bit at threshold = %d, want 80", got)
	}

	if _, err := parseEquipmentUpgradeCatalog("[equipment upgrade group]\n[upgrade list]\n1 2\n1 3\n[/upgrade list]\n[required item]\n0 1\n[/required item]\n[/equipment upgrade group]\n[sacrosanct upgrade group]\n[upgrade list]\n3 4\n[/upgrade list]\n[required item]\n0 1\n[/required item]\n[/sacrosanct upgrade group]", limitText, levels, &UpgradeTicketCatalog{}); err == nil {
		t.Fatal("duplicate upgrade source accepted")
	}
	if _, err := parseEquipmentUpgradeCatalog(strings.Replace(upgradeText, "[/equipment upgrade group]", "", 1), limitText, levels, &UpgradeTicketCatalog{}); err == nil {
		t.Fatal("unclosed group accepted")
	}
	if _, err := parseEquipmentUpgradeCatalog(upgradeText, "[account limit count] 0\n[limit item list]\n1\n[/limit item list]", levels, &UpgradeTicketCatalog{}); err == nil {
		t.Fatal("zero account limit accepted")
	}
	if _, err := parseEquipmentUpgradeCatalog(upgradeText, limitText, levels[:len(levels)-1], &UpgradeTicketCatalog{}); err == nil {
		t.Fatal("unclosed level curve accepted")
	}
}

func loadedEquipmentUpgradeCatalog(t *testing.T) *EquipmentUpgradeCatalog {
	t.Helper()
	path := os.Getenv("DNF_AMPLIFY_PVF")
	if path == "" {
		t.Skip("DNF_AMPLIFY_PVF not set")
	}
	archive, err := pvf.LoadArchive(pvf.Options{Path: path, MaxBytes: 2 << 30})
	if err != nil {
		t.Fatalf("load PVF: %v", err)
	}
	base, err := ImportUpgradeTicketCatalog(archive)
	if err != nil {
		t.Fatalf("ImportUpgradeTicketCatalog: %v", err)
	}
	cat, err := ImportEquipmentUpgradeCatalog(archive, base)
	if err != nil {
		t.Fatalf("ImportEquipmentUpgradeCatalog: %v", err)
	}
	return cat
}

func TestEquipmentUpgradeCatalogFromRealPVF(t *testing.T) {
	cat := loadedEquipmentUpgradeCatalog(t)
	g1, ok := cat.Group(1)
	if !ok || len(g1.Upgrades) != 1731 {
		t.Fatalf("mode1 upgrades=%d ok=%v, want 1731", len(g1.Upgrades), ok)
	}
	if len(g1.Costs) != 2 || g1.Costs[0] != (EquipmentUpgradeCost{Item: 10327283, Count: 300}) || g1.Costs[1] != (EquipmentUpgradeCost{Item: 0, Count: 200000}) {
		t.Fatalf("mode1 costs=%+v", g1.Costs)
	}
	if g1.RequiredExperience != 0 || g1.RequiredOptionLevel != 0 {
		t.Fatalf("mode1 requirements exp=%d level=%d", g1.RequiredExperience, g1.RequiredOptionLevel)
	}
	g2, ok := cat.Group(2)
	if !ok || len(g2.Upgrades) != 467 {
		t.Fatalf("mode2 upgrades=%d ok=%v, want 467", len(g2.Upgrades), ok)
	}
	if len(g2.Costs) != 1 || g2.Costs[0] != (EquipmentUpgradeCost{Item: 10361514, Count: 1}) {
		t.Fatalf("mode2 costs=%+v", g2.Costs)
	}
	if g2.RequiredOptionLevel != 80 || g2.RequiredExperience != 0 {
		t.Fatalf("mode2 requirements exp=%d level=%d", g2.RequiredExperience, g2.RequiredOptionLevel)
	}
	if cat.AccountLimit != 40 || len(cat.Limited) != 236 {
		t.Fatalf("limit=%d len=%d, want 40/236", cat.AccountLimit, len(cat.Limited))
	}
	if cat.OptionLevel(105, 2808798) >= 80 || cat.OptionLevel(105, 2808799) != 80 {
		t.Fatalf("key0 lv80 boundaries = %d/%d", cat.OptionLevel(105, 2808798), cat.OptionLevel(105, 2808799))
	}
	if cat.OptionLevel(110, 849380757) >= 80 || cat.OptionLevel(110, 849380758) != 80 {
		t.Fatalf("key110 lv80 boundaries = %d/%d", cat.OptionLevel(110, 849380757), cat.OptionLevel(110, 849380758))
	}
	plain, ok := cat.Equipment(100090732)
	if !ok || plain.Rule.Type != "[coat]" || plain.Rule.MinimumLevel != 105 || plain.IsNotNewRandomOption || len(plain.Jobs) == 0 {
		t.Fatalf("100090732 equipment=%+v ok=%v", plain, ok)
	}
	exception, ok := cat.Equipment(404030142)
	if !ok || exception.Rule.Type != "[weapon]" || !exception.IsNotNewRandomOption {
		t.Fatalf("404030142 equipment=%+v ok=%v", exception, ok)
	}
	if kind, ok := cat.StackableKind(10327283); !ok || kind != "[material]" {
		t.Fatalf("10327283 stackable kind=%q ok=%v", kind, ok)
	}
	if kind, ok := cat.StackableKind(10361514); !ok || kind != "[material]" {
		t.Fatalf("10361514 stackable kind=%q ok=%v", kind, ok)
	}
}
