package catalog

import (
	"bytes"
	"dfolan/internal/catalog/pvf"
	"encoding/json"
	"os"
	"path/filepath"
	"reflect"
	"testing"
)

func TestApplyDungeonDropInfoOverlayOnlyTouchesWhitelist(t *testing.T) {
	const doc = `{
		"source": {"checksum": "overlay-must-not-be-used"},
		"maximum_grade": 150,
		"dungeon_drop_info": {
			"2": [{"grade": "epic", "dungeon_type": "dgn_normal", "drop_group": 20050, "rate_list": {"normal": [1000000]}}],
			"9": [{"grade": "epic", "dungeon_type": "dgn_normal", "drop_group": 20081, "rate_list": {"normal": [1000000]}}]
		}
	}`
	path := filepath.Join(t.TempDir(), "loot.level150.json")
	if err := os.WriteFile(path, []byte(doc), 0o600); err != nil {
		t.Fatal(err)
	}
	keep := []DungeonDropRateEntry{{Grade: "unique", DropGroup: 7, RateList: map[string][]uint32{"normal": {1}}}}
	c := LootCatalog{DungeonDropInfo: map[uint32][]DungeonDropRateEntry{2: keep, 7: keep}}
	beforeSource := c.Source

	applied, err := ApplyDungeonDropInfoOverlay(&c, path, map[uint32]bool{2: true, 3: true})
	if err != nil {
		t.Fatal(err)
	}
	if applied != 1 {
		t.Fatalf("applied %d, want 1 (only id 2 is both allowed and present)", applied)
	}
	if got := c.DungeonDropInfo[2]; len(got) != 1 || got[0].DropGroup != 20050 {
		t.Fatalf("whitelisted dungeon not overlaid: %+v", got)
	}
	if !reflect.DeepEqual(c.DungeonDropInfo[7], keep) {
		t.Fatalf("non-whitelisted dungeon changed: %+v", c.DungeonDropInfo[7])
	}
	if _, ok := c.DungeonDropInfo[9]; ok {
		t.Fatal("overlay entry outside the 65-id whitelist was applied")
	}
	if !reflect.DeepEqual(c.Source, beforeSource) {
		t.Fatalf("overlay must not touch Source checksum: %+v -> %+v", beforeSource, c.Source)
	}
}

// 默认关的等价性证明：空路径不得读取文件、不得改动 catalog 任何字段。
// 用 JSON 摘要对照整份 catalog（map 是引用类型，直接比较结构看不出原地修改）。
func TestApplyDungeonDropInfoOverlayEmptyPathIsNoop(t *testing.T) {
	info := make(map[uint32][]DungeonDropRateEntry, 65)
	allowed := make(map[uint32]bool, 65)
	for i := 0; i < 65; i++ {
		id := uint32(100005000 + i)
		info[id] = []DungeonDropRateEntry{{Grade: "unique", DropGroup: uint32(20049 + i%12), RateList: map[string][]uint32{"normal": {1}}}}
		allowed[id] = true
	}
	c := LootCatalog{
		DungeonDropInfo: info,
		MaximumGrade:    150,
		Source:          pvf.ArchiveSnapshot{Checksum: "pvf-snapshot"},
	}
	before, err := json.Marshal(&c)
	if err != nil {
		t.Fatal(err)
	}
	applied, err := ApplyDungeonDropInfoOverlay(&c, "", allowed)
	if err != nil || applied != 0 {
		t.Fatalf("disabled overlay applied %d entries, err=%v", applied, err)
	}
	after, err := json.Marshal(&c)
	if err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(before, after) {
		t.Fatalf("disabled overlay changed the PVF catalog\nbefore: %s\nafter:  %s", before, after)
	}
}

// 路径即开关：给了路径就必须读；读不到要报错拒绝启动，不能静默跳过。
func TestApplyDungeonDropInfoOverlayExplicitPathIsRead(t *testing.T) {
	c := LootCatalog{DungeonDropInfo: map[uint32][]DungeonDropRateEntry{2: {{Grade: "unique", DropGroup: 7}}}}
	missing := filepath.Join(t.TempDir(), "not-there.json")
	if _, err := ApplyDungeonDropInfoOverlay(&c, missing, map[uint32]bool{2: true}); err == nil {
		t.Fatal("explicit overlay path must be read; a missing file has to fail startup")
	}
}
