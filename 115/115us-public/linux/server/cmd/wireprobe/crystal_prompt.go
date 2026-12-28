package main

import (
	"log"

	"dfolan/internal/catalog"
	"dfolan/internal/game/protocol"
	"dfolan/internal/inventory"
)

// 晶体提示文案：P3-02（分解溢出）与 P3-07（邮件领取失败）各一条。
// 通道是 NOTI488 文本弹窗（protocol.TextDialogNotice，客户端 UI2875），
// 不是「+13 公告」用的 NOTI86 广播 —— 86 type1 只播报强化/增幅结果，承载不了任意文本。
// 该通道与 TICKET08「门票不足提示」是同一条，当前仍未取得实机通过记录，
// 只能算候选通道；实机确认前不得在任何交付说明里写成「已验证」。
const (
	crystalPromptDecompText = "晶体材料栏已满，超出部分已自动转存邮件，请在 15 天内领取。"
	crystalPromptMailText   = "材料栏已满，部分附件未能领取，请清理材料栏后重试。"
)

// noteCrystalPrompt 做「晶体已满」提示的节流判定；允许提示时返回 NOTI488 包体。
// 返回 nil 表示本次不提示（未装配、未达水位或仍在节流窗口内）。
func (w *worldSession) noteCrystalPrompt(scene string) []byte {
	if w == nil || w.crystalPrompt == nil {
		return nil
	}
	if !w.crystalPrompt.Allow(w.account) {
		return nil
	}
	text := crystalPromptDecompText
	if scene == "mail" {
		text = crystalPromptMailText
	}
	body, err := protocol.TextDialogNotice(text)
	if err != nil {
		log.Printf("crystal_full_prompt encode_failed scene=%s account=%d role=%d: %v", scene, w.account, w.role.ID, err)
		return nil
	}
	log.Printf("crystal_full_prompt scene=%s account=%d role=%d bytes=%d", scene, w.account, w.role.ID, len(body))
	return body
}

// crystalOverflowAfterDecomp reports whether this disjoint added a crystal into
// a stack that ended above the configured cap. The sweep has already landed the
// amount, so a post-count over cap is exactly the "晶体已满" condition.
func (w *worldSession) crystalOverflowAfterDecomp(rewards []protocol.DisjointRewardEntry, materials inventory.AccountMaterials) bool {
	if w == nil || w.activityEconomy == nil {
		return false
	}
	limit := w.activityEconomy.CrystalCap()
	templates := make(map[uint32]bool, 4)
	for _, tier := range []string{catalog.CrystalTier1, catalog.CrystalTier2, catalog.CrystalTier3, catalog.CrystalTier4} {
		if template, ok := w.activityEconomy.CrystalTier(tier); ok {
			templates[template] = true
		}
	}
	for _, reward := range rewards {
		if !templates[reward.Template] {
			continue
		}
		slot, ok := inventory.AccountMaterialSlot(reward.Template)
		if !ok {
			continue
		}
		if balance := materials.Counts[slot]; balance > limit {
			log.Printf("crystal_overflow_stay scene=decomp template=%d balance=%d cap=%d", reward.Template, balance, limit)
			return true
		}
	}
	return false
}
