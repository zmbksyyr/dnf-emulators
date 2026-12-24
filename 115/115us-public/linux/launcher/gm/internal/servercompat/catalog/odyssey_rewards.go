package catalog

import (
	"encoding/json"
	"fmt"
	"os"
)

type OdysseyReward struct {
	Template uint32 `json:"template"`
	Amount   uint32 `json:"amount"`
}

type OdysseyChapter struct {
	ID       uint32          `json:"id"`
	Dungeons []uint32        `json:"dungeons"`
	Rewards  []OdysseyReward `json:"rewards"`
}

// 章节来自原版日记；领主礼盒概率是独立的本地运营规则。
type OdysseyRewards struct {
	Source        string              `json:"source"`
	JournalSHA256 string              `json:"journal_sha256"`
	Chapters      []OdysseyChapter    `json:"chapters"`
	Items         map[uint32]LootItem `json:"items"`
	Creation      []OdysseyReward     `json:"creation"`
	Graduation    []OdysseyReward     `json:"graduation"`
	BossBoxes     map[uint32]uint32   `json:"boss_boxes"`
	BossRate      uint32              `json:"boss_rate_per_10000"`
}

func LoadOdysseyRewards(path string, growth *OdysseyGrowth) (*OdysseyRewards, error) {
	b, err := os.ReadFile(path)
	if err != nil {
		return nil, err
	}
	var r OdysseyRewards
	if err = json.Unmarshal(b, &r); err != nil {
		return nil, err
	}
	if growth == nil || r.Source != growth.Source || r.JournalSHA256 != "d4654fa9a50ddd582077f5f7a0a19835ec4fb6b777f032d1a66be7f288eff67e" || len(r.Chapters) != 7 || r.BossRate > 10000 {
		return nil, fmt.Errorf("奥德赛奖励来源或规则无效")
	}
	validate := func(rewards []OdysseyReward) error {
		if len(rewards) == 0 {
			return fmt.Errorf("奥德赛奖励列表为空")
		}
		for _, v := range rewards {
			i, ok := r.Items[v.Template]
			if !ok || i.ID != v.Template || i.Kind != "stackable" || len(i.Script.SHA256) != 64 || v.Amount == 0 {
				return fmt.Errorf("奥德赛奖励物品无效：%d", v.Template)
			}
		}
		return nil
	}
	if err = validate(r.Creation); err != nil {
		return nil, err
	}
	if err = validate(r.Graduation); err != nil {
		return nil, err
	}
	seen := map[uint32]bool{}
	for i, chapter := range r.Chapters {
		if chapter.ID != uint32(i+1) || len(chapter.Dungeons) == 0 {
			return nil, fmt.Errorf("奥德赛章节编号无效")
		}
		if err = validate(chapter.Rewards); err != nil {
			return nil, err
		}
		for _, id := range chapter.Dungeons {
			if seen[id] || growth.ClearLevels[id] == 0 {
				return nil, fmt.Errorf("奥德赛章节副本无效：%d", id)
			}
			seen[id] = true
		}
		if box := r.BossBoxes[chapter.ID]; box != 0 {
			if err = validate([]OdysseyReward{{box, 1}}); err != nil {
				return nil, err
			}
		}
	}
	return &r, nil
}

func (r *OdysseyRewards) StorageCatalog(base LootCatalog) LootCatalog {
	items := make(map[uint32]LootItem, len(base.Items)+len(r.Items))
	for id, item := range base.Items {
		items[id] = item
	}
	for id, item := range r.Items {
		items[id] = item
	}
	base.Items = items
	return base
}
