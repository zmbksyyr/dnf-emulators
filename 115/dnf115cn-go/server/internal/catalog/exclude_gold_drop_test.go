package catalog

import (
	"path/filepath"
	"testing"
)

// The target PVF marks its Arad Odyssey dungeons with [exclude gold drop].
// Old 115CN 1.1.0 reads this dungeon tag into the drop profile and disables
// the monster gold channel (stage 81 §7.1 hit 4, stage 77 D2 includeGold).
func TestDungeonExcludeGoldDropFlagFromTargetPVF(t *testing.T) {
	const source = "df06c8caaec7ebdc749e2ed907aa4db9445193a0a8f227108ee72447d63fc30d"
	built := filepath.Join("..", "..", "..", "..", "..", "服务端修复", "构建-回填-排除金币掉落-20261222", "catalog")

	loaded := func(name string) Dungeons {
		t.Helper()
		d, err := LoadDungeons(filepath.Join(built, name), source)
		if err != nil {
			t.Skipf("rebuilt catalog %s unavailable: %v", name, err)
		}
		return d
	}
	flagged := func(d Dungeons) (with, without int) {
		for _, dungeon := range d.Dungeons {
			tag := false
			for _, cell := range dungeon.Source.Cells {
				if cell.Type == 3 && cell.Text == "[exclude gold drop]" {
					tag = true
				}
			}
			if tag != dungeon.ExcludeGoldDrop {
				t.Fatalf("dungeon %d exclude=%v but script tag=%v", dungeon.ID, dungeon.ExcludeGoldDrop, tag)
			}
			if dungeon.ExcludeGoldDrop {
				with++
			} else {
				without++
			}
			// Every flagged odyssey row also disables exp; the target data
			// never pairs the gold-only flag with an exp-paying map.
			if dungeon.ExcludeGoldDrop && !dungeon.NoExperience {
				t.Fatalf("odyssey dungeon %d lost its disable-exp companion flag", dungeon.ID)
			}
		}
		return with, without
	}

	odyssey := loaded("odyssey-dungeons.json")
	with, _ := flagged(odyssey)
	if with != 50 {
		t.Fatalf("odyssey dungeons with [exclude gold drop] = %d, want 50", with)
	}
	quest := loaded("quest-dungeons.json")
	if with, _ := flagged(quest); with != 0 {
		t.Fatalf("quest dungeons with [exclude gold drop] = %d, want 0", with)
	}
	tutorial := loaded("tutorial-dungeons.json")
	if with, _ := flagged(tutorial); with != 0 {
		t.Fatalf("tutorial dungeons with [exclude gold drop] = %d, want 0", with)
	}
}
