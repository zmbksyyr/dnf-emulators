package catalog

import (
	"encoding/json"
	"fmt"
	"os"
)

const (
	drops65Schema    = "dfo.dungeon.equipment_drop.v1"
	drops65Namespace = "equipment_drop"
	drops65WantCount = 65
)

// DropTemplate 是五套难度模板之一，D_w 顺序与 RarityOrder 对齐。
type DropTemplate struct {
	D_w []int `json:"D_w"`
	Sum int   `json:"sum"`
}

// DungeonDrop 是单张地图的装备掉落参数。
type DungeonDrop struct {
	DungeonID     int     `json:"dungeon_id"`
	Name          string  `json:"name"`
	Tier          string  `json:"tier"`
	Segment       string  `json:"segment"`
	EntryLevel    int     `json:"entry_level"`
	DropGroup     string  `json:"drop_group"`
	Rooms         int     `json:"rooms"`
	IlvlMin       int     `json:"ilvl_min"`
	IlvlMax       int     `json:"ilvl_max"`
	DropEnabled   bool    `json:"drop_enabled"`
	TriggerNormal int     `json:"D_trigger_normal"`
	TriggerElite  int     `json:"D_trigger_elite"`
	BossRolls     int     `json:"D_boss_rolls"`
	FloorDrop     int     `json:"D_floor_drop"`
	CardDrop      int     `json:"D_card_drop"`
	Weights       []int   `json:"D_w"`
	AffixSlots    int     `json:"D_affix_slots"`
	ScalePct      int     `json:"D_scale_pct"`
	ExpectedItems float64 `json:"expected_items_per_run"`
	Note          string  `json:"note"`
}

// Drops65 是 configs/drops_65.json 的运行时形态。命名空间固定为装备掉落，
// 与 activity-economy 的晶体 D_BASE_PER_RUN/D_DIFF/D_TIER 互不覆盖。
type Drops65 struct {
	Schema    string `json:"schema"`
	Namespace string `json:"namespace"`

	RarityOrder     []string         `json:"rarity_order"`
	RarityMap       map[string][]int `json:"rarity_map"`
	ForbiddenRarity []int            `json:"forbidden_standalone_rarity"`

	Defaults struct {
		TriggerNormal int `json:"trigger_normal"`
		TriggerElite  int `json:"trigger_elite"`
		BossRolls     int `json:"boss_rolls"`
		FloorDrop     int `json:"floor_drop"`
		CardDrop      int `json:"card_drop"`
		AffixSlots    int `json:"D_affix_slots"`
		ScalePct      int `json:"D_scale_pct"`
		WeightSum     int `json:"D_w_sum"`
	} `json:"defaults"`

	Templates map[string]DropTemplate `json:"templates"`
	Dungeons  []DungeonDrop           `json:"dungeons"`
}

var drops65Templates = []string{"普通", "噩梦", "地狱", "深渊", "终局"}

// LoadDrops65 读取 65 图掉落参数并逐条自检；数量、权重和、命名空间任一不符即报错。
func LoadDrops65(path string) (*Drops65, error) {
	raw, err := os.ReadFile(path)
	if err != nil {
		return nil, fmt.Errorf("read drops config: %w", err)
	}
	var top map[string]json.RawMessage
	if err := json.Unmarshal(raw, &top); err != nil {
		return nil, fmt.Errorf("decode drops config %s: %w", path, err)
	}
	for _, key := range []string{"D_BASE_PER_RUN", "D_DIFF", "D_TIER"} {
		if _, clash := top[key]; clash {
			return nil, fmt.Errorf("drops config %s: crystal key %s must stay in activity-economy", path, key)
		}
	}
	var doc Drops65
	if err := json.Unmarshal(raw, &doc); err != nil {
		return nil, fmt.Errorf("decode drops config %s: %w", path, err)
	}
	if err := doc.validate(); err != nil {
		return nil, fmt.Errorf("drops config %s: %w", path, err)
	}
	return &doc, nil
}

func (d *Drops65) validate() error {
	if d.Schema != drops65Schema {
		return fmt.Errorf("schema must be %q, got %q", drops65Schema, d.Schema)
	}
	if d.Namespace != drops65Namespace {
		return fmt.Errorf("namespace must be %q, got %q", drops65Namespace, d.Namespace)
	}
	if len(d.RarityOrder) != 6 {
		return fmt.Errorf("rarity_order must contain 6 entries, got %d", len(d.RarityOrder))
	}
	if len(d.RarityMap) != len(d.RarityOrder) {
		return fmt.Errorf("rarity_map must cover all %d rarities, got %d", len(d.RarityOrder), len(d.RarityMap))
	}
	foundForbidden := false
	for _, rarity := range d.ForbiddenRarity {
		if rarity == 6 {
			foundForbidden = true
		}
	}
	if !foundForbidden {
		return fmt.Errorf("forbidden_standalone_rarity must contain 6")
	}
	if d.Defaults.WeightSum != 10000 {
		return fmt.Errorf("defaults.D_w_sum must be 10000, got %d", d.Defaults.WeightSum)
	}

	if len(d.Templates) != len(drops65Templates) {
		return fmt.Errorf("templates must declare exactly %d tiers, got %d", len(drops65Templates), len(d.Templates))
	}
	for _, tier := range drops65Templates {
		tpl, ok := d.Templates[tier]
		if !ok {
			return fmt.Errorf("templates.%s is required", tier)
		}
		sum, err := checkWeights(tpl.D_w, len(d.RarityOrder))
		if err != nil {
			return fmt.Errorf("templates.%s: %w", tier, err)
		}
		if sum != 10000 {
			return fmt.Errorf("templates.%s weights must sum to 10000, got %d", tier, sum)
		}
		if tpl.Sum != sum {
			return fmt.Errorf("templates.%s.sum must equal weight sum %d, got %d", tier, sum, tpl.Sum)
		}
	}

	if len(d.Dungeons) != drops65WantCount {
		return fmt.Errorf("dungeons must contain %d entries, got %d", drops65WantCount, len(d.Dungeons))
	}
	seen := make(map[int]bool, len(d.Dungeons))
	for i, dung := range d.Dungeons {
		if dung.DungeonID == 0 {
			return fmt.Errorf("dungeons[%d]: dungeon_id must be > 0", i)
		}
		if seen[dung.DungeonID] {
			return fmt.Errorf("dungeons[%d]: duplicate dungeon_id %d", i, dung.DungeonID)
		}
		seen[dung.DungeonID] = true
		if _, ok := d.Templates[dung.Tier]; !ok {
			return fmt.Errorf("dungeons[%d] %d: unknown tier %q", i, dung.DungeonID, dung.Tier)
		}
		if dung.EntryLevel < 1 || dung.EntryLevel > 115 {
			return fmt.Errorf("dungeons[%d] %d: entry_level must be in [1,115], got %d", i, dung.DungeonID, dung.EntryLevel)
		}
		if dung.IlvlMin < 1 || dung.IlvlMax < dung.IlvlMin || dung.IlvlMax > 115 {
			return fmt.Errorf("dungeons[%d] %d: ilvl range must satisfy 1<=min<=max<=115", i, dung.DungeonID)
		}
		sum, err := checkWeights(dung.Weights, len(d.RarityOrder))
		if err != nil {
			return fmt.Errorf("dungeons[%d] %d: %w", i, dung.DungeonID, err)
		}
		if sum != 10000 {
			return fmt.Errorf("dungeons[%d] %d: D_w must sum to 10000, got %d", i, dung.DungeonID, sum)
		}
		if dung.ScalePct < 50 || dung.ScalePct > 150 {
			return fmt.Errorf("dungeons[%d] %d: D_scale_pct must be in [50,150], got %d", i, dung.DungeonID, dung.ScalePct)
		}
		if dung.AffixSlots < 0 || dung.AffixSlots > 4 {
			return fmt.Errorf("dungeons[%d] %d: D_affix_slots must be in [0,4], got %d", i, dung.DungeonID, dung.AffixSlots)
		}
		if dung.TriggerNormal < 0 || dung.TriggerNormal > 10000 ||
			dung.TriggerElite < 0 || dung.TriggerElite > 10000 {
			return fmt.Errorf("dungeons[%d] %d: trigger must be in [0,10000]", i, dung.DungeonID)
		}
		if dung.DropEnabled && (dung.BossRolls < 1 || dung.BossRolls > 10) {
			return fmt.Errorf("dungeons[%d] %d: D_boss_rolls must be in [1,10], got %d", i, dung.DungeonID, dung.BossRolls)
		}
		if dung.FloorDrop < 0 || dung.FloorDrop > 5 || dung.CardDrop < 0 || dung.CardDrop > 5 {
			return fmt.Errorf("dungeons[%d] %d: floor/card drop must be in [0,5]", i, dung.DungeonID)
		}
		if dung.ExpectedItems < 0 {
			return fmt.Errorf("dungeons[%d] %d: expected_items_per_run must be >= 0", i, dung.DungeonID)
		}
	}
	return nil
}

func checkWeights(weights []int, want int) (int, error) {
	if len(weights) != want {
		return 0, fmt.Errorf("D_w must have %d entries, got %d", want, len(weights))
	}
	sum := 0
	for _, w := range weights {
		if w < 0 || w > 10000 {
			return 0, fmt.Errorf("D_w entries must be in [0,10000], got %d", w)
		}
		sum += w
	}
	return sum, nil
}

// Dungeon 返回指定副本的掉落参数。
func (d *Drops65) Dungeon(id int) (DungeonDrop, bool) {
	for _, dung := range d.Dungeons {
		if dung.DungeonID == id {
			return dung, true
		}
	}
	return DungeonDrop{}, false
}

// Template 返回指定难度模板。
func (d *Drops65) Template(tier string) (DropTemplate, bool) {
	tpl, ok := d.Templates[tier]
	return tpl, ok
}
