package catalog

import (
	"strings"
	"testing"
)

// P1 底座自检：四份活动侧配置必须能按现网路径装载，且词缀 key 数量与晶体口径一致。
func TestActivityConfigsLoad(t *testing.T) {
	ec, err := LoadActivityEconomy("../../configs/activity-economy.json")
	if err != nil {
		t.Fatalf("LoadActivityEconomy: %v", err)
	}
	if got := ec.CrystalCap(); got != 1000 {
		t.Fatalf("crystal cap = %d, want 1000", got)
	}
	// crystal.tiers 是唯一权威；旧颜色键 items.black 作为别名仍须指向同一模板。
	if tpl, ok := ec.CrystalTier(CrystalTier1); !ok || tpl != 3033 {
		t.Fatalf("crystal tier t1 = %d/%v, want 3033", tpl, ok)
	}
	if tpl, ok := ec.CrystalItem(CrystalBlack); !ok || tpl != 3033 {
		t.Fatalf("crystal black alias = %d/%v, want 3033", tpl, ok)
	}
	if got, ok := ec.DecompByRarity(8); !ok || got != 35 {
		t.Fatalf("decomp by_rarity[8] = %d/%v, want 35", got, ok)
	}
	if price, ok := ec.Price("P_A06"); !ok || price != 6000 {
		t.Fatalf("P_A06 = %d/%v, want 6000", price, ok)
	}
	if _, ok := ec.Price("P_R07"); ok {
		t.Fatalf("P_R07 must stay undefined")
	}
	if got := ec.HighWater(); got != 900 {
		t.Fatalf("high water = %d, want 900", got)
	}

	pool, err := LoadAffixPool("../../configs/affix_pool_by_position.json")
	if err != nil {
		t.Fatalf("LoadAffixPool: %v", err)
	}
	// §11 的 C2 代表 key 清单定稿前，配置允许留空；此时必须明确「池未就绪」，
	// 启动方据此失败。数据落齐后走下面的强校验（12 部位、每部位 10000）。
	if !pool.Ready() {
		if !strings.Contains(pool.NotReadyReason, "池未就绪") {
			t.Fatalf("not-ready reason = %q, want 池未就绪", pool.NotReadyReason)
		}
	} else {
		if len(pool.Positions) != len(AffixPositions) {
			t.Fatalf("affix positions = %d, want %d", len(pool.Positions), len(AffixPositions))
		}
		for _, position := range AffixPositions {
			built, ok := pool.Pool(position)
			if !ok {
				t.Fatalf("affix position %s missing", position)
			}
			if built.Total != 10000 {
				t.Fatalf("affix position %s total = %d, want 10000", position, built.Total)
			}
			if len(built.Rollable()) == 0 {
				t.Fatalf("affix position %s has no rollable key", position)
			}
		}
	}

	unlocks, err := LoadDungeonUnlocks("../../configs/dungeon_unlocks.json")
	if err != nil {
		t.Fatalf("LoadDungeonUnlocks: %v", err)
	}
	if entry, ok := unlocks.Difficulty(3); !ok || entry.MinLevel != 105 {
		t.Fatalf("abyss gate = %+v/%v, want min_level 105", entry, ok)
	}

	drops, err := LoadDrops65("../../configs/drops_65.json")
	if err != nil {
		t.Fatalf("LoadDrops65: %v", err)
	}
	if len(drops.Dungeons) != 65 {
		t.Fatalf("dungeons = %d, want 65", len(drops.Dungeons))
	}
	if _, ok := drops.Template("终局"); !ok {
		t.Fatalf("final tier template missing")
	}
}
