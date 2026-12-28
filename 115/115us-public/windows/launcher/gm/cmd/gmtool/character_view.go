package main

import (
	"context"
	"encoding/json"
	"fmt"
	"math"
	"strconv"
	"strings"
)

// characterWornItem 是角色穿戴栏里的一件物品，供前端按部位展示。
type characterWornItem struct {
	Slot        uint16 `json:"slot"`
	Template    uint32 `json:"template"`
	Name        string `json:"name"`
	Type        string `json:"type,omitempty"`
	Rarity      int32  `json:"rarity"`
	RarityLabel string `json:"rarity_label,omitempty"`
	Fame        int64  `json:"fame,omitempty"`
	FameStatus  string `json:"fame_status,omitempty"`
	Group       byte   `json:"group,omitempty"`
	Refine      byte   `json:"refine,omitempty"`
	// Reinforcement 是强化/增幅等级（记录偏移10低5位），仅展示不参与计算。
	Reinforcement byte `json:"reinforcement,omitempty"`
	// Icon 是装备图标的 base64 PNG 数据（data:image/png;base64,...），缺失时为空串。
	Icon string `json:"icon,omitempty"`
}

// characterEquippedData 按国服经典分组返回穿戴栏。
type characterEquippedData struct {
	Equipment []characterWornItem `json:"equipment"` // 武器+防具+首饰+特殊装备（slot 12..25）
	Oath      []characterWornItem `json:"oath"`      // 晶体+誓约核心（slot 36..47）
	Creature  *characterWornItem  `json:"creature"`  // 宠物（slot 26）
	Avatar    []characterWornItem `json:"avatar"`    // 时装（slot 0..11）
}

// wornSlotCategory 按槽位号归类，与国服客户端装备栏分组一致。
// 115 版本无护石系统，slot 33..35 跳过。
func wornSlotCategory(slot uint16) string {
	switch {
	case slot <= 11:
		return "avatar"
	case slot == 12:
		return "equipment"
	case slot >= 13 && slot <= 25:
		return "equipment"
	case slot == 26:
		return "creature"
	case slot >= 36 && slot <= 47:
		return "oath"
	default:
		return ""
	}
}

// characterEquipped 读取角色存档 worn 列表，按装备/誓约/宠物/时装分组返回。
// 115 版本无护石系统，slot 33..35 跳过。
// 名望取每件装备定义里的基础名望（含关联表），强化/附魔/套装等附加名望需服务端
// EquipmentFameBreakdown 才能完整计算，这里不虚构。
func (s *server) characterEquipped(ctx context.Context, account, character int64) (characterEquippedData, error) {
	role, err := s.gmRole(ctx, account, character)
	if err != nil {
		return characterEquippedData{}, fmt.Errorf("读取角色失败：%w", err)
	}
	var state struct {
		Inventory struct {
			Worn []struct {
				Slot     uint16 `json:"slot"`
				Template uint32 `json:"template"`
				Group    byte   `json:"group,omitempty"`
				Record   []byte `json:"record,omitempty"`
				Refine   byte   `json:"refine,omitempty"`
			} `json:"worn"`
		} `json:"inventory"`
	}
	if err = json.Unmarshal(role.State, &state); err != nil {
		return characterEquippedData{}, fmt.Errorf("角色存档格式无效")
	}
	out := characterEquippedData{}
	for _, row := range state.Inventory.Worn {
		if row.Template == 0 || row.Template == math.MaxUint32 {
			continue
		}
		cat := wornSlotCategory(row.Slot)
		if cat == "" {
			continue
		}
		item := characterWornItem{Slot: row.Slot, Template: row.Template, Group: row.Group, Refine: row.Refine}
		if len(row.Record) > 10 {
			item.Reinforcement = row.Record[10] & 31
		}
		if entry, ok := s.index.Get(row.Template); ok {
			item.Name = entry.Name
			item.Type = entry.Type
			item.Rarity = entry.Rarity
			item.RarityLabel = s.index.rarityLabel(entry.Rarity)
			if entry.Kind == "equipment" && s.paths.clientPVF != "" {
				fame := s.itemEquipmentFame(entry, "")
				if fame.Base != nil {
					item.Fame = *fame.Base
				}
				item.FameStatus = fame.Status
			}
			// 装备图标：从 icon-cache 读取，缺失时降级为空串。
			if entry.Kind == "equipment" || entry.Kind == "avatar" {
				if icon, err := s.iconBase64(int64(row.Template)); err == nil {
					if png, ok := icon["png"].(string); ok {
						item.Icon = "data:image/png;base64," + png
					}
				}
			}
		} else {
			item.Name = "物品 " + strconv.FormatUint(uint64(row.Template), 10)
		}
		switch cat {
		case "equipment":
			out.Equipment = append(out.Equipment, item)
		case "oath":
			out.Oath = append(out.Oath, item)
		case "creature":
			c := item
			out.Creature = &c
		case "avatar":
			out.Avatar = append(out.Avatar, item)
		}
	}
	return out, nil
}

// characterFameData 返回角色名望总值与各部位名望明细。
// 总值为各穿戴件基础名望之和（不含强化/附魔/套装/誓约真理等附加项，
// 那些需要服务端 EquipmentFameBreakdown 才能完整计算）。
type characterFameData struct {
	Total   int64                      `json:"total"`
	Source  string                     `json:"source"`
	Items   []characterFameItem        `json:"items"`
	Note    string                     `json:"note"`
}

type characterFameItem struct {
	Slot     uint16 `json:"slot"`
	Template uint32 `json:"template"`
	Name     string `json:"name"`
	Fame     int64  `json:"fame"`
	Status   string `json:"status"`
}

func (s *server) characterFame(ctx context.Context, account, character int64) (characterFameData, error) {
	equipped, err := s.characterEquipped(ctx, account, character)
	if err != nil {
		return characterFameData{}, err
	}
	out := characterFameData{Source: s.loot.Source.Checksum}
	all := append([]characterWornItem{}, equipped.Equipment...)
	all = append(all, equipped.Oath...)
	all = append(all, equipped.Avatar...)
	if equipped.Creature != nil {
		all = append(all, *equipped.Creature)
	}
	for _, item := range all {
		if item.Fame <= 0 {
			continue
		}
		out.Total += item.Fame
		out.Items = append(out.Items, characterFameItem{
			Slot: item.Slot, Template: item.Template, Name: item.Name,
			Fame: item.Fame, Status: item.FameStatus,
		})
	}
	out.Note = "基础名望合计（强化/增幅/附魔/套装/誓约真理等附加名望以服务端实时计算为准）"
	return out, nil
}

// bridgeCharacterEquipped 处理云端调用，校验账号与角色归属。
func (s *server) bridgeCharacterEquipped(ctx context.Context, body json.RawMessage) (any, error) {
	var req struct {
		Account   int64 `json:"account"`
		Character int64 `json:"character"`
	}
	if err := json.Unmarshal(body, &req); err != nil || req.Account <= 0 || req.Character <= 0 {
		return nil, fmt.Errorf("角色穿戴请求参数无效")
	}
	data, err := s.characterEquipped(ctx, req.Account, req.Character)
	if err != nil {
		return nil, err
	}
	art := s.characterArt(ctx, req.Account, req.Character)
	return map[string]any{
		"equipment":       data.Equipment,
		"oath":            data.Oath,
		"creature":        data.Creature,
		"avatar":          data.Avatar,
		"face":            art.Face,
		"portrait":        art.Portrait,
		"portrait_source": art.Source,
		"awakening":       art.Awakening,
	}, nil
}

// bridgeCharacterFame 处理云端调用，返回名望明细。
func (s *server) bridgeCharacterFame(ctx context.Context, body json.RawMessage) (any, error) {
	var req struct {
		Account   int64 `json:"account"`
		Character int64 `json:"character"`
	}
	if err := json.Unmarshal(body, &req); err != nil || req.Account <= 0 || req.Character <= 0 {
		return nil, fmt.Errorf("名望请求参数无效")
	}
	data, err := s.characterFame(ctx, req.Account, req.Character)
	if err != nil {
		return nil, err
	}
	return data, nil
}

// rarityLabel 包装 index 的稀有度标签，缺失时返回空串。
func (s *server) rarityLabel(rarity int32) string {
	if s.index == nil {
		return ""
	}
	return strings.TrimSpace(s.index.rarityLabel(rarity))
}
