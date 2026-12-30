package dnfbridge

// 装备继承（服务端「红叶特权卡·装备继承」等价实现）+ 成本扣除。
//
// `//equip inherit <源槽> <目标槽> [all]`（也接受 `3:12 3:13` 形式，默认 list=3 穿戴栏）：
//   - 把源装备的 **强化/增幅/锻造/附魔/徽章** 转移到目标装备，目标装备原值被覆盖；
//   - 加 `all` 时额外转移 **品级(quality_seed)**（完整转移）；
//   - 源装备保留（item_id/耐久不动），但被转移的属性清零，变白板；
//   - 成本从 gm-config.json 的 `equipInheritCost` 热读：
//       {"enabled":true,"gold":1000000,"items":[{"itemId":3037,"count":2}]}
//     金币/材料校验→扣除→装备转移 全部在同一个
//     `CharacterAssets.WithinCharacterAssets` 事务里（角色金币 + 背包材料 + 穿戴装备
//     同一事务，失败自动回滚，不存在扣了钱没转移的半成品）；
//   - 成功后向客户端刷新 list3 穿戴栏 + 金币钱包，并写 `game-gm-equip-inherit` 日志。

import (
	"context"
	"encoding/binary"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"sort"
	"strconv"
	"strings"

	dnfrepo "longheng.io/server/internal/modules/dnf/repository"
)

const gmInheritWireSize = 0x77

// gmInheritDefaultMaterialItemID 是默认成本占位材料：无色小晶块（3039，可堆叠材料）。
// GM 后台可通过 /gm/config 的 equipInheritCost.items 改成任意真实材料。
const gmInheritDefaultMaterialItemID = 3039

// gmInheritExtraKeys 是参与继承的 Extra 键（投影优先读 Extra，必须同步搬走/清空）。
var gmInheritExtraKeys = []string{
	"ext_data0", "ext0", "packed_flag_byte", "packed_flag", "packed", "reinforce",
	"value_a", "byte_12", "value_12", "byte_13", "value_13", "value_c",
	"marker_16", "marker16", "value_d", "forge",
	"equipment_emblem_data", "equipment_socket_data",
	"current_equipment_emblem_data", "current_equipment_socket_data",
	"equipment_socket_type", "equipment_jewel_socket_type",
	"tail_data_2f", "raw_data_2f",
}

// gmInheritExtraKeysWithQuality 是 `all` 完整转移时额外的品级键。
var gmInheritExtraKeysWithQuality = []string{"quality_seed", "amount_or_count", "count_or_instance"}

// gmInheritCostItem 是一条材料成本。
type gmInheritCostItem struct {
	ItemID int64 `json:"itemId"`
	Count  int64 `json:"count"`
}

// gmInheritCostConfig 是 gm-config.json 的 equipInheritCost。
type gmInheritCostConfig struct {
	Enabled bool                `json:"enabled"`
	Gold    int64               `json:"gold"`
	Items   []gmInheritCostItem `json:"items"`
}

// gmLoadInheritCost 现读 gm-config.json（热生效）；缺省：开启、100 万金币、无色小晶块×2。
func gmLoadInheritCost() gmInheritCostConfig {
	cost := gmInheritCostConfig{
		Enabled: true,
		Gold:    1000000,
		Items:   []gmInheritCostItem{{ItemID: gmInheritDefaultMaterialItemID, Count: 2}},
	}
	data, _, err := gmReadFirstAvailable(gmGmConfigPath(), "configs/gm-config.json")
	if err != nil {
		return cost
	}
	var raw struct {
		EquipInheritCost *struct {
			Enabled *bool `json:"enabled"`
			Gold    int64 `json:"gold"`
			Items   []struct {
				ItemID int64 `json:"itemId"`
				Count  int64 `json:"count"`
			} `json:"items"`
		} `json:"equipInheritCost"`
	}
	if err := json.Unmarshal(data, &raw); err != nil || raw.EquipInheritCost == nil {
		return cost
	}
	parsed := *raw.EquipInheritCost
	if parsed.Enabled != nil {
		cost.Enabled = *parsed.Enabled
	}
	if parsed.Gold >= 0 {
		cost.Gold = parsed.Gold
	}
	if parsed.Items != nil {
		items := make([]gmInheritCostItem, 0, len(parsed.Items))
		for _, item := range parsed.Items {
			if item.ItemID <= 0 || item.Count <= 0 {
				continue
			}
			items = append(items, gmInheritCostItem{ItemID: item.ItemID, Count: item.Count})
		}
		cost.Items = items
	}
	return cost
}

// gmEquipInherit 是 `//equip inherit <源槽> <目标槽> [all]` 的实现。
func (s *Service) gmEquipInherit(session *gameSession, args []string) string {
	if len(args) < 2 {
		return "[GM] 用法：//equip inherit <源槽> <目标槽> [all]（如 //equip inherit 12 13）"
	}
	sourceList, sourceSlot, err := gmParseEquipmentSlotRef(args[0])
	if err != nil {
		return fmt.Sprintf("[GM] 继承失败：源槽位无效（%v）", err)
	}
	targetList, targetSlot, err := gmParseEquipmentSlotRef(args[1])
	if err != nil {
		return fmt.Sprintf("[GM] 继承失败：目标槽位无效（%v）", err)
	}
	if sourceList != 3 || targetList != 3 {
		return "[GM] 继承失败：目前只支持穿戴栏(list3)装备之间的继承"
	}
	if sourceSlot == targetSlot {
		return "[GM] 继承失败：源槽与目标槽不能是同一格"
	}
	if !gmIsOrdinaryEquipmentSlot(sourceSlot) {
		return fmt.Sprintf("[GM] 继承失败：源槽 %d 不是普通装备槽（仅支持 12..23）", sourceSlot)
	}
	if !gmIsOrdinaryEquipmentSlot(targetSlot) {
		return fmt.Sprintf("[GM] 继承失败：目标槽 %d 不是普通装备槽（仅支持 12..23）", targetSlot)
	}
	transferAll := false
	for _, extra := range args[2:] {
		if strings.EqualFold(strings.TrimSpace(extra), "all") {
			transferAll = true
		}
	}
	cost := gmLoadInheritCost()
	if !cost.Enabled {
		return "[GM] 装备继承已关闭（gm-config.json: equipInheritCost.enabled=false）"
	}
	characterID := selectedCharacterID(session)
	if characterID == 0 {
		return "[GM] 继承失败：没有选中的角色"
	}
	repositories, ok := s.repositoryGroup()
	if !ok || repositories.CharacterAssets == nil {
		return "[GM] 继承失败：角色资产事务不可用"
	}
	catalog, catalogErr := s.currentPVFItemCatalog()
	if catalogErr != nil {
		return fmt.Sprintf("[GM] 继承失败：PVF 物品目录不可用 %v", catalogErr)
	}
	ctx, cancel := context.WithTimeout(context.Background(), createWriteTimeout)
	defer cancel()
	charID := strconv.Itoa(int(characterID))
	var (
		sourceBefore, targetBefore gmEquipmentIdentity
		sourceAfter, targetAfter   gmEquipmentIdentity
		goldAfter                  int64
		materialText               string
	)
	writeErr := repositories.CharacterAssets.WithinCharacterAssets(ctx, charID,
		func(characterRepo dnfrepo.CharacterRepository, inventoryRepo dnfrepo.InventoryRepository, equipmentRepo dnfrepo.EquipmentRepository) error {
			character, characterFound, loadErr := characterRepo.Load(ctx, charID)
			if loadErr != nil {
				return fmt.Errorf("读取角色资产失败: %w", loadErr)
			}
			if !characterFound {
				return fmt.Errorf("角色资产记录不存在")
			}
			inventory, inventoryFound, loadErr := inventoryRepo.Load(ctx, charID)
			if loadErr != nil {
				return fmt.Errorf("读取背包失败: %w", loadErr)
			}
			if !inventoryFound {
				return fmt.Errorf("角色背包记录不存在")
			}
			record, equipmentFound, loadErr := equipmentRepo.Load(ctx, charID)
			if loadErr != nil {
				return fmt.Errorf("读取穿戴表失败: %w", loadErr)
			}
			if !equipmentFound {
				return fmt.Errorf("角色穿戴记录不存在")
			}

			// ---- 1) 装备校验（未改动任何数据）----
			record = dnfrepo.CloneEquipment(record)
			source, sourceOK := record.Entries[gmEquipmentEntryKey(sourceSlot)]
			target, targetOK := record.Entries[gmEquipmentEntryKey(targetSlot)]
			if !sourceOK || source.ItemID <= 0 {
				return fmt.Errorf("源槽 %d 没有装备", sourceSlot)
			}
			if !targetOK || target.ItemID <= 0 {
				return fmt.Errorf("目标槽 %d 没有装备", targetSlot)
			}
			if catalog != nil {
				if definition, resolveErr := catalog.ResolveItem(uint32(target.ItemID)); resolveErr != nil || definition.Kind != dungeonDropItemEquipment {
					return fmt.Errorf("目标槽 %d 不是普通装备", targetSlot)
				}
				if definition, resolveErr := catalog.ResolveItem(uint32(source.ItemID)); resolveErr != nil || definition.Kind != dungeonDropItemEquipment {
					return fmt.Errorf("源槽 %d 不是普通装备", sourceSlot)
				}
			}
			// 用服务端同一套投影把 Extra 覆盖进 0x77 行：源件属性可能只存在 Extra
			// （强化/附魔/徽章），直接读原始 raw 会拿到 0，导致"属性没搬过去"。
			sourceProjected, sourceProjectedOK := currentItemListEntryFromEquipment(source)
			targetProjected, targetProjectedOK := currentItemListEntryFromEquipment(target)
			if !sourceProjectedOK || !targetProjectedOK {
				return fmt.Errorf("装备投影失败，无法继承")
			}
			sourceRaw := append([]byte(nil), sourceProjected.data[:]...)
			targetRaw := append([]byte(nil), targetProjected.data[:]...)
			if binary.LittleEndian.Uint32(sourceRaw[0x02:0x06]) != uint32(source.ItemID) {
				return fmt.Errorf("源槽 %d 投影物品ID不一致，无法继承", sourceSlot)
			}
			if binary.LittleEndian.Uint32(targetRaw[0x02:0x06]) != uint32(target.ItemID) {
				return fmt.Errorf("目标槽 %d 投影物品ID不一致，无法继承", targetSlot)
			}
			targetOriginalSeed := binary.LittleEndian.Uint32(targetRaw[0x06:0x0A])

			// ---- 2) 成本校验（未改动任何数据）----
			gold := character.Stats["gold"]
			if cost.Gold > 0 && gold < cost.Gold {
				return fmt.Errorf("金币不足（需要 %d，当前 %d）", cost.Gold, gold)
			}
			materialCounts := gmInventoryMaterialCounts(inventory)
			for _, item := range cost.Items {
				if available := materialCounts[item.ItemID]; available < item.Count {
					name := gmMaterialName(catalog, item.ItemID)
					return fmt.Errorf("材料不足（需要 %d 个 %s，当前 %d）", item.Count, name, available)
				}
			}

			// ---- 3) 扣费（与转移同一事务）----
			if cost.Gold > 0 {
				character.Stats["gold"] = gold - cost.Gold
				goldAfter = character.Stats["gold"]
				if err := dnfrepo.SaveCharacterFields(ctx, characterRepo, character, dnfrepo.CharacterFieldStats); err != nil {
					return fmt.Errorf("扣除金币失败: %w", err)
				}
			}
			if len(cost.Items) > 0 {
				if err := gmDeductInventoryMaterials(&inventory, cost.Items); err != nil {
					return err
				}
				if err := dnfrepo.SaveInventoryFields(ctx, inventoryRepo, inventory, dnfrepo.InventoryFieldSlots); err != nil {
					return fmt.Errorf("扣除材料失败: %w", err)
				}
			}
			materialText = gmInheritCostText(catalog, cost)

			// ---- 4) 属性转移 ----
			sourceBefore = gmIdentityFromRaw(sourceRaw)
			targetBefore = gmIdentityFromRaw(targetRaw)
			binary.LittleEndian.PutUint32(targetRaw[0x06:0x0A], binary.LittleEndian.Uint32(sourceRaw[0x06:0x0A]))
			if !transferAll {
				binary.LittleEndian.PutUint32(targetRaw[0x06:0x0A], targetOriginalSeed)
			}
			targetRaw[0x0A] = sourceRaw[0x0A]
			copy(targetRaw[0x0E:0x16], sourceRaw[0x0E:0x16])
			copy(targetRaw[0x3C:0x45], sourceRaw[0x3C:0x45])
			sourceRaw[0x0A] = 0
			clear(sourceRaw[0x0E:0x16])
			clear(sourceRaw[0x3C:0x45])
			if transferAll {
				binary.LittleEndian.PutUint32(sourceRaw[0x06:0x0A], 0)
			}
			source.Extra = gmCloneExtra(source.Extra)
			target.Extra = gmCloneExtra(target.Extra)
			keys := append([]string(nil), gmInheritExtraKeys...)
			if transferAll {
				keys = append(keys, gmInheritExtraKeysWithQuality...)
			}
			for _, key := range keys {
				if value, exists := source.Extra[key]; exists && strings.TrimSpace(value) != "" {
					target.Extra[key] = value
				} else {
					delete(target.Extra, key)
				}
				delete(source.Extra, key)
			}
			gmApplyRawAttributesToExtra(&target.Extra, targetRaw, transferAll)
			source.RawEntry = sourceRaw
			target.RawEntry = targetRaw
			record.Entries[gmEquipmentEntryKey(sourceSlot)] = source
			record.Entries[gmEquipmentEntryKey(targetSlot)] = target
			if saveErr := dnfrepo.SaveEquipmentFields(ctx, equipmentRepo, record, dnfrepo.EquipmentFieldEntries); saveErr != nil {
				return fmt.Errorf("保存穿戴表失败: %w", saveErr)
			}
			sourceAfter = gmIdentityFromRaw(sourceRaw)
			targetAfter = gmIdentityFromRaw(targetRaw)
			return nil
		})
	if writeErr != nil {
		s.gmEvent(session, "game-gm-equip-inherit-blocked",
			"source_slot", sourceSlot,
			"target_slot", targetSlot,
			"transfer_all", transferAll,
			"cost_gold", cost.Gold,
			"reason", "transaction_rejected",
			"error", writeErr)
		return fmt.Sprintf("[GM] 继承失败：%v", writeErr)
	}
	// 刷新客户端：金币钱包 + 穿戴栏。
	if cost.Gold > 0 {
		if walletErr := s.sendCarryGoldWallet(session, goldAfter); walletErr != nil {
			s.logWarn("dnfbridge equip inherit gold refresh failed", "char_id", characterID, "error", walletErr)
		}
	}
	if refreshErr := s.sendSelectedEquipmentItemUpdateWithRefresh(session, "gm_equip_inherit", true); refreshErr != nil {
		s.logWarn("dnfbridge equip inherit refresh failed", "char_id", characterID, "error", refreshErr)
	}
	s.gmEvent(session, "game-gm-equip-inherit",
		"source_slot", sourceSlot,
		"target_slot", targetSlot,
		"transfer_all", transferAll,
		"cost_gold", cost.Gold,
		"cost_items", materialText,
		"gold_after", goldAfter,
		"source_identity_before", gmIdentityHex(sourceBefore),
		"source_identity_after", gmIdentityHex(sourceAfter),
		"target_identity_before", gmIdentityHex(targetBefore),
		"target_identity_after", gmIdentityHex(targetAfter))
	detail := "强化/增幅/锻造/附魔/徽章"
	if transferAll {
		detail += "/品级"
	}
	paid := materialText
	if cost.Gold > 0 {
		paid = fmt.Sprintf("金币 %d", cost.Gold)
		if materialText != "" {
			paid += " + " + materialText
		}
	}
	if paid == "" {
		paid = "无"
	}
	return fmt.Sprintf("[GM] 继承成功：已扣 %s；%s 已从槽%d转移到槽%d，源装备已清空", paid, detail, sourceSlot, targetSlot)
}

// gmInventoryMaterialCounts 统计主背包 list0 里各物品的可消耗数量（跳过账号共享槽）。
func gmInventoryMaterialCounts(inventory dnfrepo.InventoryRecord) map[int64]int64 {
	counts := make(map[int64]int64, len(inventory.Slots))
	for key, stack := range inventory.Slots {
		listText, slotText, ok := strings.Cut(key, ":")
		if !ok || listText != "0" || stack.ItemID <= 0 || stack.Count <= 0 {
			continue
		}
		slot, err := strconv.ParseInt(slotText, 10, 16)
		if err != nil || slot <= 0 || dnfrepo.IsAccountSharedInventorySlot(dnfrepo.MainInventoryListType, int16(slot)) {
			continue
		}
		counts[stack.ItemID] += stack.Count
	}
	return counts
}

// gmDeductInventoryMaterials 从主背包扣材料（按槽位升序），数量为 0 的堆删除。
func gmDeductInventoryMaterials(inventory *dnfrepo.InventoryRecord, items []gmInheritCostItem) error {
	if inventory == nil {
		return fmt.Errorf("背包记录缺失")
	}
	for _, item := range items {
		remaining := item.Count
		keys := make([]string, 0, len(inventory.Slots))
		for key, stack := range inventory.Slots {
			if stack.ItemID != item.ItemID {
				continue
			}
			listText, slotText, ok := strings.Cut(key, ":")
			if !ok || listText != "0" {
				continue
			}
			slot, err := strconv.ParseInt(slotText, 10, 16)
			if err != nil || slot <= 0 || dnfrepo.IsAccountSharedInventorySlot(dnfrepo.MainInventoryListType, int16(slot)) {
				continue
			}
			keys = append(keys, key)
		}
		sort.Strings(keys)
		for _, key := range keys {
			if remaining <= 0 {
				break
			}
			stack := inventory.Slots[key]
			take := stack.Count
			if take > remaining {
				take = remaining
			}
			stack.Count -= take
			remaining -= take
			if stack.Count <= 0 {
				delete(inventory.Slots, key)
				continue
			}
			inventory.Slots[key] = stack
		}
		if remaining > 0 {
			return fmt.Errorf("材料 %d 数量不足", item.ItemID)
		}
	}
	return nil
}

func gmMaterialName(catalog *pvfDungeonDropCatalog, itemID int64) string {
	if catalog != nil && itemID > 0 && itemID <= int64(^uint32(0)) {
		if definition, err := catalog.ResolveItem(uint32(itemID)); err == nil && strings.TrimSpace(definition.Name) != "" {
			return fmt.Sprintf("%s(%d)", definition.Name, itemID)
		}
	}
	return strconv.FormatInt(itemID, 10)
}

// gmInheritCostText 生成成本明细（用于返回文本与日志）。
func gmInheritCostText(catalog *pvfDungeonDropCatalog, cost gmInheritCostConfig) string {
	parts := make([]string, 0, len(cost.Items)+1)
	if cost.Gold > 0 {
		parts = append(parts, fmt.Sprintf("金币 %d", cost.Gold))
	}
	for _, item := range cost.Items {
		parts = append(parts, fmt.Sprintf("%s×%d", gmMaterialName(catalog, item.ItemID), item.Count))
	}
	return strings.Join(parts, " + ")
}

// gmIsOrdinaryEquipmentSlot 判断当前 EXE 的普通装备穿戴槽（12..23；12 武器、14 上衣…
// 23 耳环）。0..11 是装扮槽、24 是守护者盾牌投影、30 是名称装饰卡，均不参与装备继承。
func gmIsOrdinaryEquipmentSlot(slot int16) bool {
	return slot >= 12 && slot <= 23
}

// gmParseEquipmentSlotRef 解析 `<slot>` 或 `<list>:<slot>`，默认 list=3。
func gmParseEquipmentSlotRef(value string) (byte, int16, error) {
	value = strings.TrimSpace(value)
	if value == "" {
		return 0, 0, fmt.Errorf("空槽位")
	}
	list := byte(3)
	slotText := value
	if left, right, ok := strings.Cut(value, ":"); ok {
		parsed, err := strconv.ParseUint(strings.TrimSpace(left), 10, 8)
		if err != nil {
			return 0, 0, err
		}
		list = byte(parsed)
		slotText = right
	}
	slot, err := strconv.ParseInt(strings.TrimSpace(slotText), 10, 16)
	if err != nil || slot < 0 {
		return 0, 0, fmt.Errorf("槽位 %q 无效", value)
	}
	return list, int16(slot), nil
}

func gmCloneExtra(extra map[string]string) map[string]string {
	out := make(map[string]string, len(extra)+4)
	for key, value := range extra {
		out[key] = value
	}
	return out
}

// gmIdentityFromRaw 从 0x77 原始行解析出与 identity_hex 同构的属性指纹。
func gmIdentityFromRaw(raw []byte) gmEquipmentIdentity {
	var identity gmEquipmentIdentity
	if len(raw) != gmInheritWireSize {
		return identity
	}
	identity.ItemID = binary.LittleEndian.Uint32(raw[0x02:0x06])
	identity.QualitySeed = binary.LittleEndian.Uint32(raw[0x06:0x0A])
	identity.ExtData = raw[0x0A]
	identity.Durability = binary.LittleEndian.Uint16(raw[0x0B:0x0D])
	identity.SealFlag = raw[0x0D]
	identity.ValueA = binary.LittleEndian.Uint32(raw[0x0E:0x12])
	identity.Byte12 = raw[0x12]
	identity.Byte13 = raw[0x13]
	identity.Marker16 = binary.LittleEndian.Uint16(raw[0x14:0x16])
	copy(identity.EmblemData[:], raw[0x3C:0x45])
	return identity
}

// gmApplyRawAttributesToExtra 把 raw 里的继承属性写成 Extra 投影键，确保客户端读到新值。
func gmApplyRawAttributesToExtra(extra *map[string]string, raw []byte, withQuality bool) {
	if extra == nil || len(raw) != gmInheritWireSize {
		return
	}
	target := *extra
	if target == nil {
		target = make(map[string]string, 8)
		*extra = target
	}
	if value := raw[0x0A]; value != 0 {
		target["ext_data0"] = strconv.Itoa(int(value))
		target["reinforce"] = strconv.Itoa(int(value & 0x1F))
	} else {
		delete(target, "ext_data0")
		delete(target, "reinforce")
	}
	if value := binary.LittleEndian.Uint32(raw[0x0E:0x12]); value != 0 {
		target["value_a"] = strconv.FormatUint(uint64(value), 10)
	} else {
		delete(target, "value_a")
	}
	if value := raw[0x12]; value != 0 {
		target["byte_12"] = strconv.Itoa(int(value))
	} else {
		delete(target, "byte_12")
	}
	if value := raw[0x13]; value != 0 {
		target["byte_13"] = strconv.Itoa(int(value))
	} else {
		delete(target, "byte_13")
	}
	if value := binary.LittleEndian.Uint16(raw[0x14:0x16]); value != 0 {
		target["marker_16"] = strconv.Itoa(int(value))
	} else {
		delete(target, "marker_16")
	}
	if count := raw[0x3C]; count > 0 && count <= 2 {
		target["equipment_emblem_data"] = hex.EncodeToString(raw[0x3C:0x45])
	} else {
		delete(target, "equipment_emblem_data")
	}
	if withQuality {
		if seed := binary.LittleEndian.Uint32(raw[0x06:0x0A]); seed != 0 {
			target["quality_seed"] = strconv.FormatUint(uint64(seed), 10)
		} else {
			delete(target, "quality_seed")
		}
	}
}
