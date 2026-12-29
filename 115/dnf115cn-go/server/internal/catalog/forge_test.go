package catalog

import (
	"os"
	"sync"
	"testing"
	"time"

	"dnflocal/internal/pvf"
)

var forgeTestCatalog struct {
	once sync.Once
	cat  *ForgeCatalog
	err  error
}

func loadedForgeCatalog(t *testing.T) *ForgeCatalog {
	t.Helper()
	path := os.Getenv("DNF_AMPLIFY_PVF")
	if path == "" {
		t.Skip("DNF_AMPLIFY_PVF not set")
	}
	forgeTestCatalog.once.Do(func() {
		archive, err := pvf.LoadArchive(pvf.Options{Path: path, MaxBytes: 2 << 30})
		if err != nil {
			forgeTestCatalog.err = err
			return
		}
		forgeTestCatalog.cat, forgeTestCatalog.err = ImportForgeCatalog(archive)
	})
	if forgeTestCatalog.err != nil {
		t.Fatalf("ImportForgeCatalog: %v", forgeTestCatalog.err)
	}
	return forgeTestCatalog.cat
}

func nearly(a, b float32) bool {
	d := float64(a - b)
	return d > -1e-5 && d < 1e-5
}

func TestForgeCatalogRealPVFTable(t *testing.T) {
	cat := loadedForgeCatalog(t)
	if cat.Maximum != 8 || len(cat.Levels) != 8 {
		t.Fatalf("maximum=%d levels=%d, want 8/8", cat.Maximum, len(cat.Levels))
	}
	wantWeights := []int{10000, 5000, 5000, 3000, 3000, 1500, 1500, 750}
	wantMaterial := []float32{1, 1.11, 1.21, 1.32, 1.42, 1.53, 1.63, 1.74}
	for i, lv := range cat.Levels {
		if lv.SuccessWeight != wantWeights[i] {
			t.Fatalf("level %d success=%d want=%d", i, lv.SuccessWeight, wantWeights[i])
		}
		if !nearly(lv.MaterialWeight, wantMaterial[i]) {
			t.Fatalf("level %d material=%v want=%v", i, lv.MaterialWeight, wantMaterial[i])
		}
	}
	if cat.GradeMaterials[47].Item != 3326 || cat.GradeMaterials[47].BaseCount != 24 {
		t.Fatalf("grade47 material=%+v", cat.GradeMaterials[47])
	}
	if cat.ModernMaterials[96].Item != 3326 || cat.ModernMaterials[96].BaseCount != 51 {
		t.Fatalf("modern grade96 material=%+v", cat.ModernMaterials[96])
	}
	wantRarity := []float32{0.4, 0.7, 1.0, 1.25, 1.4, 1.1, 1.3, 1.4, 1.4}
	wantModern := []float32{0.4, 0.7, 1.4, 1.4, 1.4, 1.1, 1.4, 1.4, 1.4}
	if len(cat.RarityWeights) != len(wantRarity) || len(cat.ModernRarityWeights) != len(wantModern) {
		t.Fatalf("rarity lens = %d/%d", len(cat.RarityWeights), len(cat.ModernRarityWeights))
	}
	for i := range wantRarity {
		if !nearly(cat.RarityWeights[i], wantRarity[i]) || !nearly(cat.ModernRarityWeights[i], wantModern[i]) {
			t.Fatalf("rarity weights %d = %v/%v", i, cat.RarityWeights[i], cat.ModernRarityWeights[i])
		}
	}
}

func TestForgeCatalogRealPVFWeaponQuote(t *testing.T) {
	cat := loadedForgeCatalog(t)
	rule, err := cat.EquipmentForgeRule(104030195)
	if err != nil {
		t.Fatal(err)
	}
	if rule.Type != "[weapon]" || rule.MinimumLevel != 45 || rule.Rarity != 2 || rule.Grade != 47 || !rule.AllowsWeapon {
		t.Fatalf("104030195 rule = %+v", rule)
	}
	if ok, err := cat.AllowsWeapon(104030195); err != nil || !ok {
		t.Fatalf("AllowsWeapon(104030195)=%v err=%v", ok, err)
	}
	if ok, err := cat.AllowsWeapon(100050240); err != nil || ok {
		t.Fatalf("AllowsWeapon(coat)=%v err=%v", ok, err)
	}
	wantCount := []uint32{24, 26, 29, 31, 34, 36, 39, 41}
	wantWeight := []int{10000, 5000, 5000, 3000, 3000, 1500, 1500, 750}
	for level := 0; level < 8; level++ {
		q, err := cat.Quote(rule, level)
		if err != nil {
			t.Fatalf("quote level %d: %v", level, err)
		}
		if q.Item != 3326 || q.Count != wantCount[level] || q.SuccessWeight != wantWeight[level] {
			t.Fatalf("quote level %d = %+v", level, q)
		}
	}
	if _, err := cat.Quote(rule, 8); err == nil {
		t.Fatal("quote at maximum accepted")
	}
	if _, err := cat.Quote(ForgeEquipmentRule{Template: 100050240, Type: "[coat]", MinimumLevel: 80, Rarity: 2, Grade: 50}, 0); err == nil {
		t.Fatal("non-weapon quote accepted")
	}
}

func TestForgeCatalogRealPVFFixtureTickets(t *testing.T) {
	cat := loadedForgeCatalog(t)
	fixedScript, err := cat.StackableScript(490027244)
	if err != nil {
		t.Fatal(err)
	}
	if !ForgeHasFixedTicket(fixedScript) {
		t.Fatal("490027244 not detected as fixed forging ticket")
	}
	fixed, err := cat.ParseFixedForgingTicket(fixedScript)
	if err != nil {
		t.Fatal(err)
	}
	if fixed.Level != 8 || fixed.Percent != 100 || fixed.Weight != 10000 {
		t.Fatalf("fixed rule = %+v", fixed)
	}
	weaponRule, err := cat.EquipmentForgeRule(104030195)
	if err != nil {
		t.Fatal(err)
	}
	if err := CheckFixedTicketTarget(fixedScript, fixed, weaponRule); err != nil {
		t.Fatalf("fixed target: %v", err)
	}
	if err := cat.CheckConsumableEligibility(fixedScript, true, 115, "[gunner]", 0, 1, make([]byte, 212), testForgeNow()); err != nil {
		t.Fatalf("fixed eligibility: %v", err)
	}

	portableScript, err := cat.StackableScript(490026597)
	if err != nil {
		t.Fatal(err)
	}
	if ForgeHasFixedTicket(portableScript) || !ForgeIsPortable(portableScript) {
		t.Fatal("490026597 not detected as portable forge")
	}
	for level, wantWeight := range map[int]int{0: 10000, 1: 5000, 7: 750} {
		pr, perr := cat.ParsePortableForging(portableScript, level)
		if perr != nil {
			t.Fatalf("portable at %d: %v", level, perr)
		}
		if int(pr.Level) != level+1 || pr.Weight != wantWeight || pr.MinEquipment != 1 || pr.MaxEquipment != 100 {
			t.Fatalf("portable at %d = %+v", level, pr)
		}
	}
	if _, err := cat.ParsePortableForging(portableScript, 8); err == nil {
		t.Fatal("portable at max accepted")
	}
	pr0, _ := cat.ParsePortableForging(portableScript, 0)
	if err := CheckPortableTarget(portableScript, pr0, weaponRule, "[gunner]", 0); err != nil {
		t.Fatalf("portable target: %v", err)
	}
	if err := cat.CheckConsumableEligibility(portableScript, false, 115, "[gunner]", 0, 1, make([]byte, 212), testForgeNow()); err != nil {
		t.Fatalf("portable eligibility: %v", err)
	}
}

func TestForgeCatalogRejectInvalidScripts(t *testing.T) {
	cat := &ForgeCatalog{
		Maximum: 8,
		Levels:  make([]ForgeLevel, 8),
	}
	cat.Levels[0] = ForgeLevel{SuccessWeight: 10000, MaterialWeight: 1}
	cat.Levels[7] = ForgeLevel{SuccessWeight: 750, MaterialWeight: 1.74}
	if _, err := cat.ParseFixedForgingTicket(Script{}); err == nil {
		t.Fatal("empty fixed ticket accepted")
	}
	badFixed := Script{Cells: []pvf.Token{
		{Type: 3, Text: forgeFixedTicketTag},
		{Type: 0, Value: 8}, {Type: 0, Value: 100}, {Type: 6, Text: "fixed"}, {Type: 0, Value: -1},
	}}
	if _, err := cat.ParseFixedForgingTicket(badFixed); err != nil {
		t.Fatalf("valid synthetic fixed rejected: %v", err)
	}
	badFixed.Cells[1].Value = 9
	if _, err := cat.ParseFixedForgingTicket(badFixed); err == nil {
		t.Fatal("fixed ticket above maximum accepted")
	}
	if _, err := cat.ParsePortableForging(Script{}, 0); err == nil {
		t.Fatal("empty portable accepted")
	}
	badPortable := Script{Cells: []pvf.Token{
		{Type: 3, Text: "[action type]"},
		{Type: 6, Text: PortableForgeAction}, {Type: 0, Value: 3}, {Type: 0, Value: 2},
	}}
	if _, err := cat.ParsePortableForging(badPortable, 0); err == nil {
		t.Fatal("portable range 3..2 accepted")
	}
	badPortable.Cells[2].Value = 3
	badPortable.Cells[3].Value = 7
	if _, err := cat.ParsePortableForging(badPortable, 8); err == nil {
		t.Fatal("portable outside level range accepted")
	}
	if _, err := parseForgeMaterials([]pvf.Token{{Type: 0, Value: 47}, {Type: 0, Value: 3326}}); err == nil {
		t.Fatal("truncated material rows accepted")
	}
	if _, err := parseForgeWeights([]pvf.Token{{Type: 2, Number: -1}}); err == nil {
		t.Fatal("negative rarity weight accepted")
	}
}

func testForgeNow() time.Time { return time.Unix(1790000000, 0).UTC() }
