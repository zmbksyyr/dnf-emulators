package workflow

import (
	"context"
	"crypto/rand"
	"dfolan/internal/affix"
	"dfolan/internal/crystal"
	"dfolan/internal/database"
	"dfolan/internal/game/protocol"
	"dfolan/internal/inventory"
	"encoding/binary"
	"encoding/json"
	"errors"
	"fmt"
)

// >>> [115US-MOD:affix-reroll-entry] CMD81 一期重铸入口
//
// 只有目标模板恰好声明 4 个 [create random option] 槽位时才走重铸；其余装备完全沿用
// 原生品级逻辑（只改 [6:10] 的品级种子）。开关默认关闭，关闭时本文件行为与改造前一致。

// QualityBoxRerollRules 是 CMD81 重铸入口的启动配置。
type QualityBoxRerollRules struct {
	Enabled bool
	// Slot 是整池重抽的词缀槽位 0..3（CMD81 没有槽位字段，一期固定一个槽位）。
	Slot int
	// Mode 决定一期入口重抽什么："key"（默认，整池重抽 key + value）或
	// "value"（只洗数值、key 原样保留，保底 120 次单槽计数）。
	Mode string
}

// CrystalFee 从账号晶体仓扣一笔费用；source 写入 crystal_ledger 供对账。
type CrystalFee func(ctx context.Context, account int64, template, amount uint32, source string) error

// RerollMetrics 记录 CMD81 重铸结果；reason 为空表示成功。
type RerollMetrics interface {
	RecordRerollResult(reason string)
}

// <<< [115US-MOD:affix-reroll-entry]

// ApplyQualityBox 落库一次 CMD81 物品工具使用：写新种子 + 扣一份材料。
//
// 幂等键沿用连接级 `quality-box:<sha256(传输帧)>`（与打红字同一口径），
// 客户端重发同一帧不会二次扣料。
//
// 重铸开关打开且目标是真 4 槽装备时，改走「整池单槽重铸」：保持 [6:10] 品级种子不变，
// 只重写 +127..142，并从晶体 T3 扣费。其余情况保持原生行为，不扣晶体、不改词缀区。
func (s *WearService) ApplyQualityBox(ctx context.Context, role database.Character, key string, r protocol.ResetItemAttrRequest) (database.Character, inventory.QualityBoxReceipt, error) {
	var out inventory.QualityBoxReceipt
	if s == nil || s.Store == nil || s.Catalog == nil {
		return role, out, fmt.Errorf("装备品级调整需要有效装备目录及角色存档")
	}
	if s.RerollRules.Enabled && s.SpendCrystal != nil {
		saved, receipt, err := s.applyQualityBoxReroll(ctx, role, key, r)
		s.observeReroll(err)
		return saved, receipt, err
	}
	return commitEquipmentEvent(ctx, s.Store, role, key, "quality-box-v1", func(current database.Character) (json.RawMessage, inventory.QualityBoxReceipt, error) {
		return s.WearService.ApplyQualityBox(InventoryRole(current), r)
	})
}

// applyQualityBoxReroll 是「先判定、再扣费、成功才写 181B」的重铸编排。
//
// 非 4 槽目标的处理与开关关闭时**完全一致**：回退到原生 commit，不调用任何晶体回调。
func (s *WearService) applyQualityBoxReroll(ctx context.Context, role database.Character, key string, r protocol.ResetItemAttrRequest) (database.Character, inventory.QualityBoxReceipt, error) {
	var out inventory.QualityBoxReceipt
	// 重放的同一帧已经落过账：直接回原回执，不能再扣一次晶体。
	if receipt, err := s.Store.CharacterEventReceipt(ctx, role.AccountID, role.ID, key); err == nil {
		if err = json.Unmarshal(receipt, &out); err != nil {
			return role, out, err
		}
		return role, out, nil
	} else if !errors.Is(err, database.ErrNotFound) {
		return role, out, err
	}

	target, err := s.WearService.QualityBoxRerollTarget(InventoryRole(role), r)
	if err != nil {
		return role, out, err
	}
	position, rerollable := affix.PositionForEquipmentType(target.EquipmentType)
	if !target.FourSlot || !rerollable {
		// 硬保护：不是真 4 槽装备 → 原样走原生品级逻辑，一个字节都不改。
		return commitEquipmentEvent(ctx, s.Store, role, key, "quality-box-v1", func(current database.Character) (json.RawMessage, inventory.QualityBoxReceipt, error) {
			return s.WearService.ApplyQualityBox(InventoryRole(current), r)
		})
	}
	if s.RerollRules.Slot < 0 || s.RerollRules.Slot >= affix.SlotCount {
		return role, out, fmt.Errorf("重铸槽位 %d 超出 0..%d", s.RerollRules.Slot, affix.SlotCount-1)
	}
	switch s.RerollRules.Mode {
	case "", "key":
	case "value":
		// 2026-11-10 断电：181B 不承载词缀数值。拒绝发生在读取保底与扣费之前，
		// 玩家点「数值重铸」只会得到“不可用”，不会扣 T3、不会改 181B。
		return role, out, affix.ErrValueRerollUnavailable
	default:
		return role, out, fmt.Errorf("未知的重铸模式 %q（只支持 key|value）", s.RerollRules.Mode)
	}
	slots, err := affix.RerollSlot(affixRerollSeed(), position, affix.ReadSlots(&target.Before), s.RerollRules.Slot, "", target.Rarity)
	if err != nil {
		return role, out, err
	}
	record := target.Before
	// 只写被重抽的那一槽（id + value 共 4 字节），其余三槽与品级种子保持原样。
	if err = affix.WriteSlot(&record, s.RerollRules.Slot, slots[s.RerollRules.Slot]); err != nil {
		return role, out, err
	}
	target.RerollSlot, target.RerollPosition = s.RerollRules.Slot, position

	// 先扣费；扣费失败时 181 字节记录与箱子数量都不动。
	if err = s.SpendCrystal(ctx, role.AccountID, affix.RerollTier3, affix.RerollCost, crystal.SourceReroll); err != nil {
		return role, out, err
	}
	saved, receipt, err := commitEquipmentEvent(ctx, s.Store, role, key, "quality-box-reroll-v1", func(current database.Character) (json.RawMessage, inventory.QualityBoxReceipt, error) {
		return s.WearService.CommitQualityBoxReroll(InventoryRole(current), r, target, record)
	})
	if err != nil {
		// 已扣费但落库失败：退回本次费用，保持账实一致。
		if s.RefundCrystal != nil {
			if refundErr := s.RefundCrystal(ctx, role.AccountID, affix.RerollTier3, affix.RerollCost, crystal.SourceRerollRefund); refundErr != nil {
				return role, out, fmt.Errorf("%w（退回 %d 个 T3 也失败：%v）", err, affix.RerollCost, refundErr)
			}
		}
		return role, out, err
	}
	return saved, receipt, nil
}

// applyQualityBoxValueReroll 是「只洗数值、不动 key」的分支。
//
// 保底计数是单槽的：每个 (角色, 装备实例, 槽位) 一行，命中顶档清零、未命中 +1。
// 计数在 181B 写入的同一个事务里更新，重启/重登不会把保底清零。
func (s *WearService) applyQualityBoxValueReroll(ctx context.Context, role database.Character, key string, r protocol.ResetItemAttrRequest, target inventory.QualityBoxRerollTarget, position string) (database.Character, inventory.QualityBoxReceipt, error) {
	var out inventory.QualityBoxReceipt
	slot := s.RerollRules.Slot
	pity, err := s.Store.EquipmentAffixPity(ctx, role.ID, target.ItemUID, slot)
	if err != nil {
		return role, out, err
	}
	record := target.Before
	charge := func(ctx context.Context, account int64, template, amount uint32) error {
		return s.SpendCrystal(ctx, account, template, amount, crystal.SourceReroll)
	}
	_, top, err := affix.RerollValueAndApply(ctx, charge, role.AccountID, affixRerollSeed(), &record, slot, target.Rarity, pity)
	if err != nil {
		return role, out, err
	}
	target.RerollSlot, target.RerollPosition = slot, position
	nextPity := pity + 1
	if top {
		nextPity = 0
	}
	saved, receipt, err := s.commitQualityBoxValueReroll(ctx, role, key, r, target, record, pity, nextPity)
	if err != nil {
		// 已扣费但落库失败：退回本次费用，保持账实一致。
		if s.RefundCrystal != nil {
			if refundErr := s.RefundCrystal(ctx, role.AccountID, affix.RerollTier3, affix.ValueRerollCost, crystal.SourceRerollRefund); refundErr != nil {
				return role, out, fmt.Errorf("%w（退回 %d 个 T3 也失败：%v）", err, affix.ValueRerollCost, refundErr)
			}
		}
		return role, out, err
	}
	return saved, receipt, nil
}

// commitQualityBoxValueReroll 把 181B 写入与保底计数更新放进同一个角色事务：
// 复核目标未变、复核计数仍是扣费前读到的值，二者任一不符都取消本次重铸。
func (s *WearService) commitQualityBoxValueReroll(ctx context.Context, role database.Character, key string, r protocol.ResetItemAttrRequest, target inventory.QualityBoxRerollTarget, record [protocol.CurrentItemRecordSize]byte, pityBefore, pityAfter int) (database.Character, inventory.QualityBoxReceipt, error) {
	var out inventory.QualityBoxReceipt
	slot := s.RerollRules.Slot
	saved, _, err := s.Store.CommitCharacterEventTx(ctx, role.AccountID, role.ID, role.ConfigVersion, key, "quality-box-reroll-value-v1",
		func(tx *database.Tx, current database.Character) (json.RawMessage, json.RawMessage, error) {
			stored, err := tx.EquipmentAffixPity(ctx, target.ItemUID, slot)
			if err != nil {
				return nil, nil, err
			}
			if stored != pityBefore {
				return nil, nil, fmt.Errorf("词缀保底计数在扣费与写入之间发生变化（%d -> %d），已取消本次重铸", pityBefore, stored)
			}
			next, receipt, err := s.WearService.CommitQualityBoxReroll(InventoryRole(current), r, target, record)
			if err != nil {
				return nil, nil, err
			}
			if err = tx.SetEquipmentAffixPity(ctx, target.ItemUID, slot, pityAfter); err != nil {
				return nil, nil, err
			}
			encoded, err := json.Marshal(receipt)
			if err != nil {
				return nil, nil, err
			}
			out = receipt
			return next, encoded, nil
		})
	if err != nil {
		return role, out, err
	}
	receipt, err := s.Store.CharacterEventReceipt(ctx, role.AccountID, role.ID, key)
	if err != nil {
		return role, out, err
	}
	if err = json.Unmarshal(receipt, &out); err != nil {
		return role, out, err
	}
	return saved, out, nil
}

// observeReroll 把一次 CMD81 的结果写入日聚合。失败原因只区分对运维有意义的
// 三类：余额不足 / 没有可抽 key / 其它错误。
func (s *WearService) observeReroll(err error) {
	if s == nil || s.AffixMetrics == nil {
		return
	}
	reason := ""
	switch {
	case err == nil:
	case errors.Is(err, crystal.ErrInsufficient):
		reason = "insufficient"
	case errors.Is(err, affix.ErrNoRerollCandidate):
		reason = "no_candidate"
	default:
		reason = "error"
	}
	s.AffixMetrics.RecordRerollResult(reason)
}

// affixRerollSeed 给词缀抽取一个独立随机种子；同一个种子 + 同一份当前词缀得到同一结果。
func affixRerollSeed() uint64 {
	var b [8]byte
	if _, err := rand.Read(b[:]); err != nil {
		return uint64(binary.LittleEndian.Uint32([]byte{1, 2, 3, 4}))
	}
	return binary.LittleEndian.Uint64(b[:])
}
