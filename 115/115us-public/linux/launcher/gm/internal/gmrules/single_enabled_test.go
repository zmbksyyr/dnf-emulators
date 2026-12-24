package gmrules

import (
	"encoding/json"
	"os"
	"path/filepath"
	"testing"
)

// Every persistence route must expose at most one active rule.
func TestSaveKeepsSingleEnabled(t *testing.T) {
	dir := t.TempDir()
	store := Store{Path: filepath.Join(dir, FileName), CatalogVersion: "catalog"}
	set := NewSet("catalog")
	a, b := Blank("A"), Blank("B")
	a.Enabled, b.Enabled = true, true
	set.Rules = []Rule{a, b}

	saved, err := store.Save(set)
	if err != nil {
		t.Fatalf("保存失败：%v", err)
	}
	enabled := 0
	for _, rule := range saved.Rules {
		if rule.Enabled {
			enabled++
		}
	}
	if enabled != 1 || !saved.Rules[0].Enabled {
		t.Fatalf("保存后应仅首条启用，实际 %d", enabled)
	}
	// 落盘内容也应当保留两条启用
	reloaded, err := store.Load()
	if err != nil {
		t.Fatal(err)
	}
	enabled = 0
	for _, rule := range reloaded.Rules {
		if rule.Enabled {
			enabled++
		}
	}
	if enabled != 1 {
		t.Fatalf("文件里应仅 1 条启用，实际 %d", enabled)
	}
	reloaded.Rules[1].Enabled = true
	saved, err = store.Save(reloaded)
	if err != nil || saved.Rules[0].Enabled || !saved.Rules[1].Enabled {
		t.Fatalf("new activation did not replace previous: %+v %v", saved, err)
	}
	saved.Rules[1].Enabled = false
	saved, err = store.Save(saved)
	if err != nil || saved.Rules[0].Enabled || saved.Rules[1].Enabled {
		t.Fatal("stopping all rules reactivated one")
	}
}

func TestLegacyLoadAndImportsSingleActive(t *testing.T) {
	store := Store{Path: filepath.Join(t.TempDir(), FileName), CatalogVersion: "catalog"}
	a, b := Blank("legacy A"), Blank("legacy B")
	legacy := NewSet("catalog")
	legacy.Rules = []Rule{a, b}
	raw, _ := json.Marshal(legacy)
	if e := os.WriteFile(store.Path, raw, 0600); e != nil {
		t.Fatal(e)
	}
	loaded, e := store.Load()
	if e != nil || !loaded.Rules[0].Enabled || loaded.Rules[1].Enabled {
		t.Fatalf("legacy load %+v %v", loaded, e)
	}
	imported := ExportFile{Format: ExportFormat, SchemaVersion: SchemaVersion, CatalogVersion: "catalog", Rules: []Rule{Blank("import A"), Blank("import B")}}
	data, _ := json.Marshal(imported)
	merged, _, e := store.ImportAppend(loaded, [][]byte{data}, Capabilities{}, ImportOptions{})
	if e != nil {
		t.Fatal(e)
	}
	for i, r := range merged.Rules {
		if r.Enabled != (i == 0) {
			t.Fatal("import replaced active rule or enabled multiple")
		}
	}
	empty := NewSet("catalog")
	merged, _, e = store.ImportAppend(empty, [][]byte{data}, Capabilities{}, ImportOptions{})
	if e != nil || !merged.Rules[0].Enabled || merged.Rules[1].Enabled {
		t.Fatalf("empty import %+v %v", merged, e)
	}
	merged.Rules[0].Enabled = false
	merged.KeepOneEnabled(merged.Rules[0].ID)
	if merged.Rules[0].Enabled || merged.Rules[1].Enabled {
		t.Fatal("preferred disabled rule re-enabled")
	}
}

func TestIntegratedNativeFactorBoundsAndCapabilities(t *testing.T) {
	r := Blank("native field rules")
	r.HPMode = ValueCustom
	r.Percent = 100000
	for _, f := range factorFields(&r) {
		*f.mode = ValueCustom
		*f.percent = 1
	}
	if e := r.Validate(); e != nil {
		t.Fatal(e)
	}
	caps := Capabilities{HP: true, UnlimitedHP: true, Movement: true, Recovery: true, CombatMultipliers: true, MonsterAI: true, MonsterAIExtra: true, BossAI: true, Hitstun: true}
	if warnings := r.unsupported(caps); len(warnings) != 0 {
		t.Fatalf("implemented fields advertised unsupported: %v", warnings)
	}
	if len(FactorSpecs()) != 20 {
		t.Fatal("expected 20 factors plus HP")
	}
	r.HitRecoveryPercent = 0
	r.BossHitRecoveryPercent = 0
	if e := r.Validate(); e != nil {
		t.Fatalf("native zero recovery rejected: %v", e)
	}
	r.SkillCooldownPercent = 0
	if e := r.Validate(); e == nil {
		t.Fatal("zero cooldown acceleration accepted")
	}
}

// TestNormalizeFillsArrayFields 固化「空数组必须落成 [] 而不是 null」：
// 前端按数组用，null 会让渲染直接抛异常（实测过整页"读取失败"）。
func TestNormalizeFillsArrayFields(t *testing.T) {
	rule := Blank("空数组")
	rule.DungeonIDs = nil
	rule.ExcludedIDs = nil
	rule.Normalize()
	if rule.DungeonIDs == nil || rule.ExcludedIDs == nil {
		t.Fatal("归一后两个数组字段都不该为 nil（否则 JSON 里是 null）")
	}
	if len(rule.DungeonIDs) != 0 || len(rule.ExcludedIDs) != 0 {
		t.Fatal("应当是空数组而不是有内容")
	}
}
