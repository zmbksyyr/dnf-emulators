package catalog

import (
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

func writeAffixPoolDoc(t *testing.T, doc affixPoolDoc) string {
	t.Helper()
	raw, err := json.Marshal(doc)
	if err != nil {
		t.Fatal(err)
	}
	path := filepath.Join(t.TempDir(), "affix_pool_by_position.json")
	if err := os.WriteFile(path, raw, 0o644); err != nil {
		t.Fatal(err)
	}
	return path
}

// fullAffixDoc 生成 12 部位齐全、每部位合计 10000 的最小合法文档；
// mutate 可在校验前按部位改写。
func fullAffixDoc(mutate func(*affixPoolDoc)) affixPoolDoc {
	doc := affixPoolDoc{Version: 1, Positions: map[string]affixPositionDoc{}}
	for _, position := range AffixPositions {
		doc.Positions[position] = affixPositionDoc{Families: []affixFamilyDoc{{
			Family: "f",
			Keys:   []affixKeyDoc{{Key: 1, Weight: 10000}},
		}}}
	}
	if mutate != nil {
		mutate(&doc)
	}
	return doc
}

func TestAffixPoolEmptyMeansNotReady(t *testing.T) {
	pool, err := LoadAffixPool(writeAffixPoolDoc(t, affixPoolDoc{Version: 1, Positions: map[string]affixPositionDoc{}}))
	if err != nil {
		t.Fatalf("empty pool must not be a hard error: %v", err)
	}
	if pool.Ready() {
		t.Fatal("empty pool must not be ready")
	}
	if !strings.Contains(pool.NotReadyReason, "池未就绪") {
		t.Fatalf("reason = %q, want 池未就绪", pool.NotReadyReason)
	}
}

func TestAffixPoolFamilyShortfallNamesPositionAndFamily(t *testing.T) {
	doc := fullAffixDoc(func(d *affixPoolDoc) {
		d.Positions["jacket"] = affixPositionDoc{Families: []affixFamilyDoc{{
			Family: "damage",
			Keys:   []affixKeyDoc{{Key: 10, Weight: 9999}},
		}}}
	})
	_, err := LoadAffixPool(writeAffixPoolDoc(t, doc))
	if err == nil {
		t.Fatal("族内合计少 1 必须作为配置错误失败，不能降级启动")
	}
	for _, want := range []string{"部位=jacket", "族=damage", "差值=-1"} {
		if !strings.Contains(err.Error(), want) {
			t.Fatalf("error = %q, want %q", err.Error(), want)
		}
	}
}

func TestAffixPoolMissingOrEmptyFileMeansNotReady(t *testing.T) {
	missing := filepath.Join(t.TempDir(), "affix_pool_by_position.json")
	pool, err := LoadAffixPool(missing)
	if err != nil {
		t.Fatalf("文件缺失属于部署问题，应降级而不是硬失败：%v", err)
	}
	if pool.Ready() || !strings.Contains(pool.NotReadyReason, "池文件缺失") {
		t.Fatalf("missing file reason = %q", pool.NotReadyReason)
	}

	empty := filepath.Join(t.TempDir(), "affix_pool_by_position.json")
	if err = os.WriteFile(empty, nil, 0o644); err != nil {
		t.Fatal(err)
	}
	pool, err = LoadAffixPool(empty)
	if err != nil {
		t.Fatalf("空文件属于部署问题，应降级而不是硬失败：%v", err)
	}
	if pool.Ready() || !strings.Contains(pool.NotReadyReason, "池文件为空") {
		t.Fatalf("empty file reason = %q", pool.NotReadyReason)
	}

	// 坏 JSON 是配置错误，必须硬失败 —— 与缺失/为空分开。
	broken := filepath.Join(t.TempDir(), "affix_pool_by_position.json")
	if err = os.WriteFile(broken, []byte("{"), 0o644); err != nil {
		t.Fatal(err)
	}
	if _, err = LoadAffixPool(broken); err == nil {
		t.Fatal("坏 JSON 必须硬失败")
	}
}

func TestAffixPoolRejectsInvalidStructure(t *testing.T) {
	cases := []struct {
		name string
		doc  affixPoolDoc
		want string
	}{
		{
			name: "family over three keys",
			doc: fullAffixDoc(func(d *affixPoolDoc) {
				d.Positions["jacket"] = affixPositionDoc{Families: []affixFamilyDoc{{
					Family: "damage",
					Keys: []affixKeyDoc{
						{Key: 10, Weight: 2500}, {Key: 11, Weight: 2500},
						{Key: 12, Weight: 2500}, {Key: 13, Weight: 2500},
					},
				}}}
			}),
			want: "每族最多 3 个 key",
		},
		{
			name: "element over five keys",
			doc: fullAffixDoc(func(d *affixPoolDoc) {
				d.Positions["jacket"] = affixPositionDoc{Families: []affixFamilyDoc{{
					Family: "element",
					Keys: []affixKeyDoc{
						{Key: 40015, Weight: 1667}, {Key: 40016, Weight: 1667},
						{Key: 40017, Weight: 1667}, {Key: 40018, Weight: 1667},
						{Key: 40026, Weight: 1667}, {Key: 40027, Weight: 1665},
					},
				}}}
			}),
			want: "element 族最多 5 个 key",
		},
		{
			name: "weapon element over six keys",
			doc: fullAffixDoc(func(d *affixPoolDoc) {
				d.Positions["weapon"] = affixPositionDoc{Families: []affixFamilyDoc{{
					Family: "element",
					Keys: []affixKeyDoc{
						{Key: 581, Weight: 1428}, {Key: 40015, Weight: 1428},
						{Key: 40016, Weight: 1428}, {Key: 40017, Weight: 1428},
						{Key: 40018, Weight: 1428}, {Key: 40026, Weight: 1430},
						{Key: 40027, Weight: 1430},
					},
				}}}
			}),
			want: "weapon 的 element 族最多 6 个 key",
		},
		{
			name: "negative key weight",
			doc: fullAffixDoc(func(d *affixPoolDoc) {
				d.Positions["belt"] = affixPositionDoc{Families: []affixFamilyDoc{{
					Family: "hp",
					Keys:   []affixKeyDoc{{Key: 20, Weight: 10001}, {Key: 21, Weight: -1}},
				}}}
			}),
			want: "权重必须非负",
		},
		{
			name: "position total mismatch",
			doc: fullAffixDoc(func(d *affixPoolDoc) {
				d.Positions["shoes"] = affixPositionDoc{Families: []affixFamilyDoc{{
					Family: "speed",
					Keys:   []affixKeyDoc{{Key: 30, Weight: 9998}},
				}}}
			}),
			want: "差值=-2",
		},
		{
			name: "unknown position",
			doc: fullAffixDoc(func(d *affixPoolDoc) {
				d.Positions["hat"] = affixPositionDoc{Families: []affixFamilyDoc{{
					Family: "f",
					Keys:   []affixKeyDoc{{Key: 1, Weight: 10000}},
				}}}
			}),
			want: "未知部位",
		},
		{
			name: "duplicate key inside position",
			doc: fullAffixDoc(func(d *affixPoolDoc) {
				d.Positions["ring"] = affixPositionDoc{Families: []affixFamilyDoc{
					{Family: "a", Keys: []affixKeyDoc{{Key: 40, Weight: 5000}}},
					{Family: "b", Keys: []affixKeyDoc{{Key: 40, Weight: 5000}}},
				}}
			}),
			want: "key 40 已在族 a 中出现",
		},
		{
			name: "cdr on illegal position",
			doc: fullAffixDoc(func(d *affixPoolDoc) {
				d.Positions["jacket"] = affixPositionDoc{Families: []affixFamilyDoc{{
					Family: "cdr",
					Keys:   []affixKeyDoc{{Key: 1301, Weight: 10000}},
				}}}
			}),
			want: "cdr 族只允许出现在 weapon/pants",
		},
		{
			name: "missing position",
			doc: fullAffixDoc(func(d *affixPoolDoc) {
				delete(d.Positions, "earring")
			}),
			want: "部位缺失",
		},
	}
	for _, tc := range cases {
		t.Run(tc.name, func(t *testing.T) {
			_, err := LoadAffixPool(writeAffixPoolDoc(t, tc.doc))
			if err == nil {
				t.Fatalf("want error containing %q, got nil", tc.want)
			}
			if !strings.Contains(err.Error(), tc.want) {
				t.Fatalf("error = %q, want %q", err.Error(), tc.want)
			}
			if !strings.Contains(err.Error(), "部位=") || !strings.Contains(err.Error(), "族=") || !strings.Contains(err.Error(), "差值=") {
				t.Fatalf("error must carry 部位/族/差值: %q", err.Error())
			}
		})
	}
}

// D-41：element 族单列上限 5（补回 40015 火 / 40016 水 / 40018 暗），其余族仍 ≤3；
// weapon 的 element 因 581 复合键单列上限 6；真实配置必须同时满足。
func TestAffixPoolElementFamilyFromConfig(t *testing.T) {
	pool, err := LoadAffixPool("../../configs/affix_pool_by_position.json")
	if err != nil {
		t.Fatal(err)
	}
	if !pool.Ready() {
		t.Fatalf("pool not ready: %q", pool.NotReadyReason)
	}
	for _, position := range AffixPositions {
		built, ok := pool.Pool(position)
		if !ok {
			t.Fatalf("%s pool missing", position)
		}
		limit := affixElementFamilyMaxKeys
		required := []uint16{40015, 40016, 40017, 40018, 40026}
		if position == "weapon" {
			limit = affixWeaponElementFamilyMaxKeys
			required = append(required, 581)
		}
		var element *AffixFamilyPool
		for i := range built.Families {
			family := &built.Families[i]
			if family.Family == "element" {
				element = family
				continue
			}
			if len(family.Keys) > affixFamilyMaxKeys {
				t.Fatalf("%s 的 %s 族 %d 个 key，非 element 族上限 %d",
					position, family.Family, len(family.Keys), affixFamilyMaxKeys)
			}
		}
		if element == nil {
			t.Fatalf("%s 缺 element 族", position)
		}
		if len(element.Keys) > limit {
			t.Fatalf("%s element 族 %d 个 key，上限 %d",
				position, len(element.Keys), limit)
		}
		has := make(map[uint16]bool, len(element.Keys))
		for _, key := range element.Keys {
			has[key.Key] = true
		}
		for _, key := range required {
			if !has[key] {
				t.Fatalf("%s element 族缺 key %d", position, key)
			}
		}
	}
}

func TestAffixPoolZeroWeightExcludedFromRoll(t *testing.T) {
	doc := fullAffixDoc(func(d *affixPoolDoc) {
		d.Positions["weapon"] = affixPositionDoc{Families: []affixFamilyDoc{{
			Family: "damage",
			Keys:   []affixKeyDoc{{Key: 44001, Weight: 10000}, {Key: 44012, Weight: 0}},
		}}}
	})
	pool, err := LoadAffixPool(writeAffixPoolDoc(t, doc))
	if err != nil {
		t.Fatal(err)
	}
	if !pool.Ready() {
		t.Fatalf("twelve complete positions must be ready: %q", pool.NotReadyReason)
	}
	weapon, ok := pool.Pool("weapon")
	if !ok {
		t.Fatal("weapon pool missing")
	}
	rollable := weapon.Rollable()
	if len(rollable) != 1 || rollable[0].Key != 44001 {
		t.Fatalf("zero-weight key must be excluded from roll: %+v", rollable)
	}
	if _, ok := weapon.KeyWeight[44012]; ok {
		t.Fatal("zero-weight key leaked into KeyWeight")
	}
}

// C2 裁决：CDR 固定 800，只在 weapon(1301)/pants(50007) 出现且必须可 roll。
func TestAffixPoolCDRRollableFromConfig(t *testing.T) {
	pool, err := LoadAffixPool("../../configs/affix_pool_by_position.json")
	if err != nil {
		t.Fatal(err)
	}
	if !pool.Ready() {
		t.Fatalf("pool not ready: %q", pool.NotReadyReason)
	}
	for position, key := range map[string]uint16{"weapon": 1301, "pants": 50007} {
		built, ok := pool.Pool(position)
		if !ok {
			t.Fatalf("%s pool missing", position)
		}
		var found *AffixKeyWeight
		rollable := built.Rollable()
		for i := range rollable {
			if rollable[i].Key == key {
				found = &rollable[i]
				break
			}
		}
		if found == nil {
			t.Fatalf("%s rollable must contain cdr key %d", position, key)
		}
		if found.Weight != 800 {
			t.Fatalf("%s cdr key %d weight = %d, want 800", position, key, found.Weight)
		}
	}
	for _, position := range AffixPositions {
		if position == "weapon" || position == "pants" {
			continue
		}
		built, _ := pool.Pool(position)
		for _, family := range built.Families {
			if family.Family == "cdr" {
				t.Fatalf("%s must not carry cdr family", position)
			}
		}
	}
}
