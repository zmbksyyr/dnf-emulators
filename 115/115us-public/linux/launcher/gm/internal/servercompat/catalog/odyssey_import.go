package catalog

import (
	"dfolauncher/gm/internal/servercompat/catalog/pvf"
	"fmt"
)

// ImportOdysseyGrowth 供 GM 读取当前成长与解锁规则，不装配游戏发奖策略。
func ImportOdysseyGrowth(a *pvf.Archive, idx *ItemIndex) (*OdysseyGrowth, error) {
	definition, err := ResolveScript(a, "contents/2026/aradodyssey/etc/aradodyssey.etc")
	if err != nil {
		return nil, err
	}
	r := OdysseyGrowth{Source: a.Snapshot().Checksum, Definition: definition, Items: map[uint32]ScriptRecord{}}
	graduate, err := sectionRewardTemplate(definition.Cells, "[complete reward info]")
	if err != nil {
		return nil, err
	}
	wanted := []uint32{graduate}
	cells := sectionCells(definition.Cells, "[reward info]")
	for i := 1; i < len(cells); i += 2 {
		if cells[i].Type == 0 && cells[i].Value > 0 {
			wanted = append(wanted, uint32(cells[i].Value))
		}
	}
	for _, id := range wanted {
		entry, ok := idx.Items[id]
		if !ok || entry.Kind != "stackable" {
			return nil, fmt.Errorf("奥德赛奖励 %d 缺少堆叠物源定义", id)
		}
		script, err := ResolveScript(a, entry.Path)
		if err != nil {
			return nil, err
		}
		r.Items[id] = script
	}
	return finalizeOdysseyGrowth(r, "")
}
