package main

import (
	"context"
	"crypto/sha256"
	"dfolan/internal/crystal"
	"dfolan/internal/game/protocol"
	"dfolan/internal/inventory"
	"dfolan/internal/workflow"
	"encoding/hex"
	"errors"
	"fmt"
	"time"
)

// CMD81 = ENUM_CMDPACKET_RESET_ITEM_ATTR：用「物品工具」（各类品级箱/万花筒箱）重算装备的品级种子。
//
// ★ 2026-10-26：这条分派以前**整条缺失** —— 客户端点「使用」把 81 发上来，服务端既不回包也不改状态，
// 玩家看到的就是「品级箱点了没反应」（云服反馈 #8，asd123 2026-10-22）。
//
// 协议取证（交付用户更新包/20261021更新包/DFO.exe，ImageBase 0x140000000）：
//   - 发送方 0x145AE9DA0（负载 15 字节、字段顺序见 internal/game/protocol/reset_item_attr.go）
//   - 接收方 0x145292FF0（体首 u8 状态；失败跳转表 0x1452937D4 → 错误码 → dstr）
//   - 种子→品级 0x145A797E0（客户端按装备行 [6:10] 的摇品级，5 档各 20%）
//
// 回包顺序：
//  1. {ack, kind=1, 81, `01|slot|seed|mode`}   ← **必须首包**；不回同 id 包客户端窗口卡在等待态
//  2. id14 增量行：材料那一格（用光时发空行）+ 目标装备行；目标在穿戴栏时整刷穿戴空间
//  3. 名望（品级直接进名望结算）→ appendFameUpdate
//
// mode=2 让客户端弹 dstr 1700「This item has been readjusted.」，玩家能直接看到生效。
func (w *worldSession) applyQualityBox(service *workflow.WearService, p, raw []byte, event func(map[string]any)) ([]outboundPacket, error) {
	if service == nil || w == nil || w.role.ID == 0 || w.activeDungeon != nil {
		return nil, inventory.Refuse(inventory.RefusalItems, "装备品级调整需要已选角色且位于城镇")
	}
	r, err := protocol.DecodeResetItemAttr(p)
	if err != nil {
		return nil, err
	}
	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()
	key := fmt.Sprintf("quality-box:%x", sha256.Sum256(raw))
	saved, out, err := service.ApplyQualityBox(ctx, w.role, key, r)
	if err != nil {
		event(map[string]any{"kind": "quality_box_refused", "character_id": w.role.ID,
			"reason": err.Error(), "slot": r.Slot, "template": r.Template, "list_type": r.ListType,
			"material_slot": r.MaterialSlot, "flag": r.Flag, "request_hex": hex.EncodeToString(p)})
		return nil, err
	}
	w.role = saved
	bag, err := inventory.ReadBag(saved.State)
	if err != nil {
		return nil, err
	}
	rows := equipmentRows(bag, out.Space, out.Slot, out.MaterialSlot)
	plan := []outboundPacket{{"quality_box_ack", 1, protocol.ResetItemAttrOpcode,
		protocol.ResetItemAttrReply(out.Slot, out.Seed, protocol.ResetItemAttrModeReadjusted)}}
	plan, err = appendEquipmentUpdates(plan, saved.State, rows, out.Space,
		"quality_box_inventory", "quality_box_worn")
	if err != nil {
		return plan, err
	}
	event(map[string]any{"kind": "quality_box_committed", "character_id": saved.ID,
		"space": out.Space, "slot": out.Slot, "template": out.Template,
		"seed": out.Seed, "grade": out.Grade,
		"material": out.MaterialTemplate, "material_slot": out.MaterialSlot,
		"material_remaining": out.MaterialRemaining, "material_path": out.MaterialPath,
		"target_rarity": out.TargetRarity, "target_level": out.TargetLevel,
		"allowed_level": []int32{out.AllowedLevelMin, out.AllowedLevelMax},
		"reroll":        out.Reroll, "reroll_slot": out.RerollSlot, "reroll_position": out.RerollPosition,
		"flag": r.Flag, "request_hex": hex.EncodeToString(p)})
	return w.appendFameUpdate(plan, event), nil
}

// qualityBoxRefusalCode 把业务拒绝映射成 CMD81 自己的错误码。
//
// 码表来自 0x145292FF0 的失败跳转表（0x1452937D4）：每个码对应一条 dstr 文案，
// 客户端直接弹那条文案，所以**不能**照抄 CMD80/430 的码表。
func qualityBoxRefusalCode(err error) uint16 {
	switch inventory.RefusalOf(err) {
	case inventory.RefusalMaterials:
		return protocol.ResetItemAttrErrNotEnoughMats
	case inventory.RefusalEquipment:
		return protocol.ResetItemAttrErrNotEquipment
	case inventory.RefusalLimit:
		return protocol.ResetItemAttrErrAlreadySealed
	case inventory.RefusalUnsupported:
		return protocol.ResetItemAttrErrBadTool
	default:
		// 一期重铸入口：晶体 T3 不足要按「材料不足」提示，不能落成「没有可用物品」。
		if errors.Is(err, crystal.ErrInsufficient) {
			return protocol.ResetItemAttrErrNotEnoughMats
		}
		return protocol.ResetItemAttrErrNoItems
	}
}
