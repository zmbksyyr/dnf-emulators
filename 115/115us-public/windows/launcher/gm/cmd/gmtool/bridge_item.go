package main

import (
	"context"
	"fmt"
	"strconv"
)

// 每次只处理一批，前端能显示确定进度，避免大目录阻塞管道或无限扩张缓存。
func (s *server) bridgeMetadata(ctx context.Context) (any, error) {
	end := min(s.metadataCursor+1500, len(s.index.items))
	for s.metadataCursor < end {
		if err := ctx.Err(); err != nil {
			return nil, err
		}
		item := &s.index.items[s.metadataCursor]
		if item.Kind == "equipment" || item.Kind == "avatar" {
			if s.admin.Awarder.Equipment == nil {
				return nil, fmt.Errorf("完整装备目录未加载")
			}
			definition, err := s.admin.Awarder.Equipment.Definition(item.ID)
			if err != nil {
				return nil, fmt.Errorf("物品 %d 元数据读取失败：%w", item.ID, err)
			}
			item.Type = cellText(definition.Fields["[equipment type]"])
			item.Level = cellInt(definition.Fields["[minimum level]"])
			item.Rarity = -1
			if rarity := definition.Fields["[rarity]"]; len(rarity) == 1 && rarity[0].Type == 0 {
				item.Rarity = rarity[0].Value
			}
			item.RarityLabel = s.index.rarityLabel(item.Rarity)
			item.Jobs = nil
			for _, token := range definition.Fields["[usable job]"] {
				if token.Text != "" {
					item.Jobs = append(item.Jobs, token.Text)
				}
			}
			s.index.applySlot(item, item.Type, item.Level)
		}
		s.metadataCursor++
	}
	return map[string]any{"done": s.metadataCursor, "total": len(s.index.items), "ready": s.metadataCursor == len(s.index.items)}, nil
}

func (s *server) bridgeItem(value string) (any, error) {
	id, err := strconv.ParseUint(value, 10, 32)
	if err != nil || id == 0 {
		return nil, fmt.Errorf("物品 ID 无效")
	}
	item, ok := s.index.Get(uint32(id))
	if !ok {
		return nil, fmt.Errorf("物品不在当前目录")
	}
	out := map[string]any{}
	if item.Kind == "equipment" || item.Kind == "avatar" {
		if s.admin.Awarder.Equipment == nil {
			return nil, fmt.Errorf("装备目录未加载")
		}
		definition, err := s.admin.Awarder.Equipment.Definition(item.ID)
		if err != nil {
			return nil, err
		}
		kind := cellText(definition.Fields["[equipment type]"])
		item.Type = kind
		item.Level = cellInt(definition.Fields["[minimum level]"])
		item.Rarity = -1
		if rarity := definition.Fields["[rarity]"]; len(rarity) == 1 && rarity[0].Type == 0 {
			item.Rarity = rarity[0].Value
		}
		item.RarityLabel = s.index.rarityLabel(item.Rarity)
		s.index.applySlot(&item, kind, item.Level)
		out["jobs"] = definition.Fields["[usable job]"]
		out["advancements"] = definition.Fields["[usable grow type]"]
		out["part"] = kind
	} else {
		entry, ok := s.loot.Items[item.ID]
		if !ok {
			return nil, fmt.Errorf("物品缺少可发放目录定义")
		}
		item.StackLimit = entry.StackLimit
		if item.StackLimit == 0 {
			item.StackLimit = s.admin.Awarder.Rules.MissingStackLimit
		}
	}
	out["item"] = item
	return out, nil
}
