package inventory

import (
	"longheng.io/server/internal/modules/dnf/alignedcmd"
	dnfequip "longheng.io/server/internal/modules/dnf/equip"
)

// The owner reports committed endpoints, including a redirected unequip
// destination. Project only inventory rows; worn state has separate actor
// senders and must never be treated as an empty inventory slot.
func equipmentMoveInventorySlotRefreshes(move dnfequip.MoveResult) []alignedcmd.ItemSlotRefresh {
	if !move.Changed {
		return nil
	}
	var rows []alignedcmd.ItemSlotRefresh
	appendRow := func(list byte, slot int16) {
		if slot < 0 || (list != listTypeMain && list != listTypeAvatar && list != listTypePersonalCargo && list != listTypeGuildMedal) {
			return
		}
		for _, row := range rows {
			if row.ListType == list && row.SlotIndex == slot {
				return
			}
		}
		rows = append(rows, alignedcmd.ItemSlotRefresh{ListType: list, SlotIndex: slot})
	}
	appendRow(move.SourceListType, move.SourceSlotIndex)
	appendRow(move.DestinationListType, move.DestinationSlotIndex)
	return rows
}

// equipmentMutationWornSlot 返回一次已提交移动里落在穿戴容器（list3 / wire list17）的
// 那一侧槽位；两侧都不是穿戴端点时返回 -1。
func equipmentMutationWornSlot(move dnfequip.MoveResult) int16 {
	if move.SourceListType == listTypeEquipment || move.SourceListType == listTypeActorWornAlt {
		return move.SourceSlotIndex
	}
	if move.DestinationListType == listTypeEquipment || move.DestinationListType == listTypeActorWornAlt {
		return move.DestinationSlotIndex
	}
	return -1
}

// appendEquipmentSlotRefresh 去重追加一条 list3 刷新行（wire list17 归一化成 list3：
// 客户端的已穿戴容器只有 list3 一种 0x77 行格式）。
func appendEquipmentSlotRefresh(rows []alignedcmd.ItemSlotRefresh, slot int16) []alignedcmd.ItemSlotRefresh {
	if slot < 0 {
		return rows
	}
	for _, row := range rows {
		if row.ListType == listTypeEquipment && row.SlotIndex == slot {
			return rows
		}
	}
	return append(rows, alignedcmd.ItemSlotRefresh{ListType: listTypeEquipment, SlotIndex: slot})
}

// equipmentSwallowedClaimRollbackRefreshes 回答"op19 被判定 noop（窗口复述 / mirror /
// 身份闸门等吞掉）后，ACK 之后要补哪两条**权威单格回滚**行"。
//
// 为什么需要它（2026-11-22 现场，char3 conn=样例会话28 09:48:50）：吞掉路径只回
// moveValue=0 的 ACK + mode0 外观，**没有任何 list3/list0 单格行**。客户端已经把装备
// 从穿戴槽乐观移走并塞进请求点名的背包格；服务端 noop 后既不纠正 list3，也不清掉那个
// 背包格 ⇒ 客户端"身上没有、背包也没有"（幽灵），直到重登才恢复。
//
// 口径（按**仓储真实状态**回滚，不照抄请求）：
//   - 穿戴端点（list3 / wire 17）⇒ 刷新 list3 该槽；仓储里穿着 ⇒ 物品行，仓储为空
//     （worn_slot_stale_claim 分支）⇒ 空行（item=0xFFFFFFFF）；
//   - 背包端点（list0/1/2/38）⇒ 刷新该 list 该格；仓储为空 ⇒ 空行，有物品 ⇒ 物品行。
//
// 行内容由 dnfbridge.sendSelectedIncrementalItemSlotRefreshes 从仓储构建
// （与 buildCurrentItemUpdateBody 同源），所以这里只给坐标，不复制/不发明协议。
func equipmentSwallowedClaimRollbackRefreshes(cmd Command) []alignedcmd.ItemSlotRefresh {
	var rows []alignedcmd.ItemSlotRefresh
	appendRow := func(list byte, slot int16) {
		if slot < 0 {
			return
		}
		switch list {
		case listTypeActorWornAlt:
			list = listTypeEquipment
		case listTypeMain, listTypeAvatar, listTypePersonalCargo, listTypeEquipment, listTypeGuildMedal:
		default:
			return
		}
		for _, row := range rows {
			if row.ListType == list && row.SlotIndex == slot {
				return
			}
		}
		rows = append(rows, alignedcmd.ItemSlotRefresh{ListType: list, SlotIndex: slot})
	}
	appendRow(cmd.SourceListType, cmd.SourceSlotIndex)
	appendRow(cmd.DestinationListType, cmd.DestinationSlotIndex)
	return rows
}
