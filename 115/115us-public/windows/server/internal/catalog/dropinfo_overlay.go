package catalog

import (
	"encoding/json"
	"fmt"
	"os"
)

// dropInfoOverlayDoc 只投影 loot.level150.json 里的 dungeon_drop_info。
//
// 本文件是 PVF 三表之外的历史导出快照；运行期只借它补齐 65 张新图的
// 「副本 → 掉落组」索引，其余字段（DropGroups/Items/Rules/MaximumGrade）
// 一律继续取 PVF，避免两套来源各说各话。
type dropInfoOverlayDoc struct {
	DungeonDropInfo map[uint32][]DungeonDropRateEntry `json:"dungeon_drop_info"`
}

// ApplyDungeonDropInfoOverlay 用 overlay 里的条目替换 allowed 中副本的
// DungeonDropInfo。allowed 之外的副本保持 PVF 原样，catalog 的其它字段也
// 一律不动。
//
// 特别注意：Source（PVF 归档快照）不在覆盖范围内。启动流程用
// Source.Checksum 与 characters/背包目录做版本一致性校验，overlay 若参与
// checksum 会让校验必然失败。
//
// path 为空时完全不生效，回退只需清空开关，无需重新编译。
func ApplyDungeonDropInfoOverlay(c *LootCatalog, path string, allowed map[uint32]bool) (int, error) {
	if c == nil || path == "" || len(allowed) == 0 {
		return 0, nil
	}
	raw, err := os.ReadFile(path)
	if err != nil {
		return 0, fmt.Errorf("read dungeon drop info overlay: %w", err)
	}
	var doc dropInfoOverlayDoc
	if err := json.Unmarshal(raw, &doc); err != nil {
		return 0, fmt.Errorf("decode dungeon drop info overlay %s: %w", path, err)
	}
	if len(doc.DungeonDropInfo) == 0 {
		return 0, fmt.Errorf("dungeon drop info overlay %s: no dungeon_drop_info entries", path)
	}
	applied := 0
	for id, entries := range doc.DungeonDropInfo {
		if !allowed[id] || len(entries) == 0 {
			continue
		}
		if c.DungeonDropInfo == nil {
			c.DungeonDropInfo = make(map[uint32][]DungeonDropRateEntry, len(allowed))
		}
		c.DungeonDropInfo[id] = entries
		applied++
	}
	return applied, nil
}
