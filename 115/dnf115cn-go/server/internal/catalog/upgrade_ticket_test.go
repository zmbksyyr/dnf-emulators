package catalog

import (
	"errors"
	"math"
	"os"
	"testing"
	"time"

	"dnflocal/internal/pvf"
)

func loadedUpgradeTicketCatalog(t *testing.T) *UpgradeTicketCatalog {
	t.Helper()
	path := os.Getenv("DNF_AMPLIFY_PVF")
	if path == "" {
		t.Skip("DNF_AMPLIFY_PVF not set")
	}
	archive, err := pvf.LoadArchive(pvf.Options{Path: path, MaxBytes: 2 << 30})
	if err != nil {
		t.Fatalf("load PVF: %v", err)
	}
	cat, err := ImportUpgradeTicketCatalog(archive)
	if err != nil {
		t.Fatalf("ImportUpgradeTicketCatalog: %v", err)
	}
	return cat
}

func TestUpgradeTicketCatalogFromRealPVF(t *testing.T) {
	cat := loadedUpgradeTicketCatalog(t)
	if cat.RowsNormal != 255 || cat.RowsAmplify != 255 {
		t.Fatalf("rows normal=%d amplify=%d, want 255/255", cat.RowsNormal, cat.RowsAmplify)
	}
	if cat.PaidMaterial(UpgradeModeReinforce) != 3037 || cat.PaidMaterial(UpgradeModeAmplify) != 3242 {
		t.Fatalf("paid materials = %d/%d", cat.PaidMaterial(UpgradeModeReinforce), cat.PaidMaterial(UpgradeModeAmplify))
	}
	n10 := cat.NormalSteps[10]
	if n10.Weapon.FailureWeight != 75000 || n10.Weapon.Penalty != 2 || n10.Weapon.Decrease != 3 {
		t.Fatalf("normal row10 weapon = %+v", n10.Weapon)
	}
	if n10.Other.FailureWeight != 75000 || n10.Other.Penalty != 3 || n10.Other.Decrease != 0 {
		t.Fatalf("normal row10 other = %+v", n10.Other)
	}
	a4 := cat.AmplifySteps[4]
	if a4.FailureWeight != 20000 || a4.Penalty != 2 || a4.Decrease != 1 {
		t.Fatalf("amplify row4 = %+v", a4)
	}

	// Fixed rules.
	s7851, err := cat.StackableScript(7851)
	if err != nil {
		t.Fatal(err)
	}
	r7851, err := cat.ParseFixedRule(s7851)
	if err != nil || r7851.Mode != UpgradeModeReinforce || r7851.Level != 1 || r7851.Percent != 100 || r7851.MinEquipment != 0 || r7851.MaxEquipment != math.MaxInt32 {
		t.Fatalf("7851 rule = %+v err=%v", r7851, err)
	}
	s8234, _ := cat.StackableScript(8234)
	r8234, err := cat.ParseFixedRule(s8234)
	if err != nil || r8234.Mode != UpgradeModeAmplify || r8234.Level != 5 || r8234.Percent != 100 {
		t.Fatalf("8234 rule = %+v err=%v", r8234, err)
	}
	s8233, _ := cat.StackableScript(8233)
	if r, err := cat.ParseFixedRule(s8233); err != nil || r.Level != 3 || r.Mode != UpgradeModeAmplify {
		t.Fatalf("8233 rule = %+v err=%v", r, err)
	}

	// Portable rules.
	s2682843, err := cat.StackableScript(2682843)
	if err != nil {
		t.Fatal(err)
	}
	if act, ok := PortableAction(s2682843); !ok || act != "[portable upgrade]" {
		t.Fatalf("2682843 action = %q ok=%v", act, ok)
	}
	st, rule, err := cat.RequirePortableReinforce(s2682843, 0, false, false)
	if err != nil || st.FailureWeight != 0 || st.Penalty != 1 || rule.Mode != UpgradeModeReinforce || rule.Level != 1 || rule.MinEquipment != 70 || rule.MaxEquipment != 85 {
		t.Fatalf("2682843 at +0 = step %+v rule %+v err=%v", st, rule, err)
	}
	s2682844, _ := cat.StackableScript(2682844)
	st, rule, err = cat.RequirePortableReinforce(s2682844, 10, true, false)
	if err != nil || st.Penalty != 2 || st.Decrease != 3 || rule.Level != 11 {
		t.Fatalf("2682844 weapon +10 = step %+v rule %+v err=%v", st, rule, err)
	}
	if _, _, err := cat.RequirePortableReinforce(s2682844, 10, false, false); !errors.Is(err, ErrUpgradeUnsupported) {
		t.Fatalf("unprotected destructive armor +10 err = %v, want unsupported", err)
	}
	s10004748, err := cat.StackableScript(10004748)
	if err != nil {
		t.Fatal(err)
	}
	if act, ok := PortableAction(s10004748); !ok || act != "[portable amplify]" {
		t.Fatalf("10004748 action = %q ok=%v", act, ok)
	}
	st, rule, err = cat.RequirePortableAmplify(s10004748, 3, false)
	if err != nil || st.FailureWeight != 0 || st.Penalty != 1 || rule.Mode != UpgradeModeAmplify || rule.Level != 4 || rule.MinEquipment != 1 || rule.MaxEquipment != 85 {
		t.Fatalf("10004748 at +3 = step %+v rule %+v err=%v", st, rule, err)
	}

	// Old protection rules.
	for _, tc := range []struct {
		id   uint32
		mode UpgradeMode
		ok   bool
	}{{2683432, UpgradeModeReinforce, true}, {2683432, UpgradeModeAmplify, false}, {10007370, UpgradeModeAmplify, true}, {10007370, UpgradeModeReinforce, false}} {
		script, err := cat.StackableScript(tc.id)
		if err != nil {
			t.Fatalf("protection %d: %v", tc.id, err)
		}
		pr, ok, err := cat.ReadProtection(script, tc.mode, 3)
		if err != nil {
			t.Fatalf("protection %d mode %d: %v", tc.id, tc.mode, err)
		}
		if ok != tc.ok || (ok && (pr.Mode != tc.mode || pr.Floor != 0 || pr.Super)) {
			t.Fatalf("protection %d mode %d = %+v ok=%v", tc.id, tc.mode, pr, ok)
		}
	}

	// Target rules and eligibility.
	coat, err := cat.EquipmentRule(100050240)
	if err != nil || coat.Type != "[coat]" || coat.MinimumLevel != 80 || coat.Rarity != 2 {
		t.Fatalf("100050240 rule = %+v err=%v", coat, err)
	}
	pants, err := cat.EquipmentRule(100100171)
	if err != nil || pants.Type != "[pants]" || pants.MinimumLevel != 80 || pants.Rarity != 2 {
		t.Fatalf("100100171 rule = %+v err=%v", pants, err)
	}
	if err := cat.RequireTicketTarget(s7851, r7851, pants); err != nil {
		t.Fatalf("7851 target pants: %v", err)
	}
	if err := cat.RequireTicketTarget(s8234, r8234, coat); err != nil {
		t.Fatalf("8234 target coat: %v", err)
	}
	if err := RequirePortableTargetExtra(s10004748, coat, true); err != nil {
		t.Fatalf("10004748 target coat: %v", err)
	}
	if err := cat.RequireTicketTarget(s8234, r8234, pants); err != nil {
		// Mode1 ticket on non-amplified pants is rejected later by target state,
		// not by the PVF target rules; both are legal target types.
		t.Fatalf("8234 target pants PVF rules: %v", err)
	}
	now := time.Unix(1790000000, 0)
	virtual := make([]byte, 212)
	if err := cat.CheckStackableEligibility(s7851, 85, "[fighter]", 1, virtual, now); err != nil {
		t.Fatalf("7851 eligibility: %v", err)
	}
	if err := cat.CheckStackableEligibility(s2682843, 85, "[fighter]", 1, virtual, now); err != nil {
		t.Fatalf("2682843 eligibility: %v", err)
	}
	if err := cat.CheckStackableEligibility(s10004748, 85, "[fighter]", 1, virtual, now); err != nil {
		t.Fatalf("10004748 eligibility: %v", err)
	}
	expired := make([]byte, 212)
	expired[56] = 1
	if err := cat.CheckStackableEligibility(s7851, 85, "[fighter]", 1, expired, now); err == nil {
		t.Fatal("expired virtual stack state accepted")
	}
	if err := cat.CheckStackableEligibility(s7851, 0, "[fighter]", 1, virtual, now); err == nil {
		t.Fatal("character below minimum level accepted for 7851")
	}
	unknown := Script{Cells: []pvf.Token{
		{Type: 3, Text: "[stackable type]"}, {Type: 6, Text: "[etc]"}, {Type: 0, Value: 1},
		{Type: 3, Text: "[unhandled feature]"},
	}}
	if err := cat.CheckStackableEligibility(unknown, 85, "[fighter]", 1, virtual, now); err == nil {
		t.Fatal("unknown ticket section accepted")
	}
}

func TestUpgradeTicketStackableDefFromRealPVF(t *testing.T) {
	cat := loadedUpgradeTicketCatalog(t)
	cases := []struct {
		id    uint32
		kind  string
		limit uint32
	}{
		{7275, "[etc]", 1000},
		{8236, "[etc]", 1000},
		{10165012, "[town and dungeon]", 0},
		{2682843, "[town and dungeon]", 1000},
		{2682844, "[town and dungeon]", 1000},
		{2683432, "[material]", 0},
		{10007370, "[material]", 0},
	}
	for _, tc := range cases {
		def, ok := cat.StackableDef(tc.id)
		if !ok {
			t.Fatalf("StackableDef(%d) not found", tc.id)
		}
		if def.ID != tc.id || !def.Stackable || def.Kind != tc.kind || def.StackLimit != tc.limit {
			t.Fatalf("StackableDef(%d) = kind=%q limit=%d stackable=%v, want kind=%q limit=%d", tc.id, def.Kind, def.StackLimit, def.Stackable, tc.kind, tc.limit)
		}
		if def.Source.Path == "" {
			t.Fatalf("StackableDef(%d) missing source script", tc.id)
		}
	}
	if _, ok := cat.StackableDef(0xfffffff0); ok {
		t.Fatal("unknown template resolved as stackable")
	}
	if lo, hi, ok := StackableSlotRange("[material]"); !ok || lo != 121 || hi != 176 {
		t.Fatalf("material range = %d..%d ok=%v", lo, hi, ok)
	}
	if def, ok := cat.StackableDef(3243); !ok {
		t.Fatal("destruction bonus template 3243 missing")
	} else {
		t.Logf("3243 stackable kind=%q stack_limit=%d effective_limit=%d", def.Kind, def.StackLimit, EffectiveStackLimit(def.StackLimit))
	}
	if def, ok := cat.StackableDef(3244); !ok {
		t.Fatal("destruction bonus template 3244 missing")
	} else {
		t.Logf("3244 stackable kind=%q stack_limit=%d effective_limit=%d", def.Kind, def.StackLimit, EffectiveStackLimit(def.StackLimit))
	}
}

func TestPaidUpgradeDestructionBonusFromRealPVF(t *testing.T) {
	cat := loadedUpgradeTicketCatalog(t)
	rare := EquipmentRule{Rarity: 2, MinimumLevel: 40}
	if item, count, err := cat.DestructionBonus(UpgradeModeReinforce, 10, rare); err != nil || item != 3243 || count != 0 {
		t.Fatalf("normal rare level10 = %d x %d err=%v, want 3243 x 0", item, count, err)
	}
	if item, count, err := cat.DestructionBonus(UpgradeModeReinforce, 11, rare); err != nil || item != 3243 || count != 1 {
		t.Fatalf("normal rare level11 = %d x %d err=%v, want 3243 x 1", item, count, err)
	}
	if item, count, err := cat.DestructionBonus(UpgradeModeReinforce, 12, rare); err != nil || item != 3243 || count != 4 {
		t.Fatalf("normal rare level12 = %d x %d err=%v, want 3243 x 4", item, count, err)
	}
	if item, count, err := cat.DestructionBonus(UpgradeModeAmplify, 11, rare); err != nil || item != 3244 || count != 1 {
		t.Fatalf("amplify rare level11 = %d x %d err=%v, want 3244 x 1", item, count, err)
	}
	if item, count, err := cat.DestructionBonus(UpgradeModeAmplify, 12, rare); err != nil || item != 3244 || count != 4 {
		t.Fatalf("amplify rare level12 = %d x %d err=%v, want 3244 x 4", item, count, err)
	}
	// MinimumLevel gate: 39 gets count 0, 40 applies the formula.
	belowGate := EquipmentRule{Rarity: 2, MinimumLevel: 39}
	if item, count, err := cat.DestructionBonus(UpgradeModeReinforce, 15, belowGate); err != nil || item != 3243 || count != 0 {
		t.Fatalf("below minimum-level gate = %d x %d err=%v, want 3243 x 0", item, count, err)
	}
	if item, count, err := cat.DestructionBonus(UpgradeModeReinforce, 15, rare); err != nil || item != 3243 || count != 25 {
		t.Fatalf("at minimum-level gate = %d x %d err=%v, want 3243 x 25", item, count, err)
	}
	// Rarity weights and float32 truncation: epic=1.5 -> 1.5 truncates to 1,
	// 4*1.5=6; common/uncommon default weight 0.
	epic := EquipmentRule{Rarity: 4, MinimumLevel: 100}
	if item, count, err := cat.DestructionBonus(UpgradeModeReinforce, 11, epic); err != nil || item != 3243 || count != 1 {
		t.Fatalf("epic level11 = %d x %d err=%v, want 3243 x 1", item, count, err)
	}
	if item, count, err := cat.DestructionBonus(UpgradeModeReinforce, 12, epic); err != nil || item != 3243 || count != 6 {
		t.Fatalf("epic level12 = %d x %d err=%v, want 3243 x 6", item, count, err)
	}
	common := EquipmentRule{Rarity: 0, MinimumLevel: 100}
	if item, count, err := cat.DestructionBonus(UpgradeModeReinforce, 15, common); err != nil || item != 3243 || count != 0 {
		t.Fatalf("common level15 = %d x %d err=%v, want 3243 x 0", item, count, err)
	}
	if _, _, err := cat.DestructionBonus(UpgradeMode(2), 12, rare); err == nil {
		t.Fatal("invalid destruction mode accepted")
	}
}

func TestPaidUpgradeDestructionColorlessFromRealPVF(t *testing.T) {
	cat := loadedUpgradeTicketCatalog(t)
	for _, tc := range []struct {
		id    uint32
		kind  string
		limit uint32
	}{
		{3037, "[material]", 0},
		{3243, "[material]", 0},
		{3244, "[material]", 0},
	} {
		def, ok := cat.StackableDef(tc.id)
		if !ok {
			t.Fatalf("StackableDef(%d) not found", tc.id)
		}
		if !def.Stackable || def.Kind != tc.kind || def.StackLimit != tc.limit {
			t.Fatalf("StackableDef(%d) = stackable=%v kind=%q limit=%d, want %q limit %d", tc.id, def.Stackable, def.Kind, def.StackLimit, tc.kind, tc.limit)
		}
		if got := EffectiveStackLimit(def.StackLimit); got != 1000000 {
			t.Fatalf("EffectiveStackLimit(%d) = %d, want 1000000", tc.id, got)
		}
		lo, hi, ok := StackableSlotRange(def.Kind)
		if !ok || lo != 121 || hi != 176 {
			t.Fatalf("StackableSlotRange(%q) = %d..%d ok=%v, want 121..176", def.Kind, lo, hi, ok)
		}
	}
	// Rare (rarity 2) coat 100050240: [value]=59040, [minimum level]=80 in
	// group 0..115, multiplier 0.07, base 150 -> floor(59040*0.07/150)=27.
	rare, err := cat.DestructionColorless(100050240)
	if err != nil || rare.Template != 3037 || rare.Count != 27 {
		t.Fatalf("DestructionColorless(100050240) = %+v err=%v, want 3037 x 27", rare, err)
	}
	// Epic (rarity 4) coat 100050920: minimum level 100 also falls in group
	// 0..115, multiplier 1.80; the real PVF value yields floor(...)=1424.
	epic, err := cat.DestructionColorless(100050920)
	if err != nil || epic.Template != 3037 || epic.Count != 1424 {
		t.Fatalf("DestructionColorless(100050920) = %+v err=%v, want 3037 x 1424", epic, err)
	}
	coat, err := cat.EquipmentRule(100050240)
	if err != nil {
		t.Fatalf("EquipmentRule(100050240): %v", err)
	}
	epicRule, err := cat.EquipmentRule(100050920)
	if err != nil {
		t.Fatalf("EquipmentRule(100050920): %v", err)
	}
	for _, tc := range []struct {
		name  string
		mode  UpgradeMode
		level byte
		rule  EquipmentRule
		item  uint32
		count uint32
	}{
		{"rare normal +11", UpgradeModeReinforce, 11, coat, 3243, 1},
		{"rare normal +12", UpgradeModeReinforce, 12, coat, 3243, 4},
		{"rare amplify +11", UpgradeModeAmplify, 11, coat, 3244, 1},
		{"rare amplify +12", UpgradeModeAmplify, 12, coat, 3244, 4},
		{"epic normal +12", UpgradeModeReinforce, 12, epicRule, 3243, 6},
		{"epic amplify +12", UpgradeModeAmplify, 12, epicRule, 3244, 6},
	} {
		item, count, err := cat.DestructionBonus(tc.mode, tc.level, tc.rule)
		if err != nil || item != tc.item || count != tc.count {
			t.Fatalf("%s DestructionBonus = %d x %d err=%v, want %d x %d", tc.name, item, count, err, tc.item, tc.count)
		}
	}
	if _, err := cat.DestructionColorless(0xfffffff0); err == nil {
		t.Fatal("unknown template DestructionColorless did not fail")
	}
}
