package main

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
	"encoding/binary"
	"fmt"
)

func purchaseSkillPlan(store *characters.Store, r characters.Role, c catalog.Starter, g catalog.Gameplay, h catalog.Hotbar, current [2][]gamewire.Skill, b []byte) ([2][]gamewire.Skill, []entryPacket, error) {
	request, e := characters.DecodeSkillPurchase(b)
	if e != nil {
		return current, nil, e
	}
	ctx := context.Background()
	state, e := store.EnsureInitial(ctx, r, c)
	if e != nil {
		return current, nil, e
	}
	p, e := c.Profession(r.Profession)
	if e != nil {
		return current, nil, e
	}
	baseTrees, e := entrySkillTrees(p, state, h, characters.SkillLayout{})
	if e != nil {
		return current, nil, e
	}
	base := [2]map[uint16]byte{{}, {}}
	for tree, skills := range baseTrees {
		for _, sk := range skills {
			base[tree][sk.ID] = sk.Level
		}
	}
	learned, points, e := store.PurchaseSkills(ctx, r.ID, request, p, base, g)
	if e != nil {
		return current, nil, e
	}
	state.Learned = learned
	state.RemainingSP = points
	layout := storedSkillLayout(current)
	// A newly learned tree-zero active skill enters the first free current-CN
	// shortcut slot. The client uses 0..5 for the primary row and 198..203 for
	// its extension row; 6..197 are grouped skill-tree slots. Existing learned
	// ranks and every user-moved slot keep their saved placement.
	usedShortcut := map[uint16]bool{}
	known := map[uint16]bool{}
	for _, skill := range current[request.Tree] {
		known[skill.ID] = true
		if isSkillShortcutSlot(skill.Slot) {
			usedShortcut[skill.Slot] = true
		}
	}
	for _, change := range request.Changes {
		if request.Tree != 0 || change.Decrease || known[change.ID] || !p.SkillIsActive(change.ID) {
			continue
		}
		for _, slot := range skillShortcutSlots() {
			if !usedShortcut[slot] {
				layout[request.Tree][change.ID] = slot
				usedShortcut[slot] = true
				break
			}
		}
	}
	next, e := entrySkillTrees(p, state, h, layout)
	if e != nil {
		return current, nil, e
	}
	ack := []byte{1, b[0]}
	ack = binary.LittleEndian.AppendUint16(ack, points[request.Tree])
	ack = binary.LittleEndian.AppendUint16(ack, 0)
	ack = append(ack, byte(len(request.Changes)))
	for _, change := range request.Changes {
		slot := byte(255)
		rank := byte(0)
		for _, sk := range next[request.Tree] {
			if sk.ID == change.ID {
				slot = byte(sk.Slot)
				rank = sk.Level
				break
			}
		}
		ack = append(ack, slot)
		ack = binary.LittleEndian.AppendUint16(ack, change.ID)
		ack = append(ack, rank, 0)
	}
	// 当前 CMD29 应答处理器 0x1456B9FD0 在条目之后固定读三个 u8:最终模式、
	// 附加段 A 标志(非 0 再读 3×(u16,u32,u8))、附加段 B 标志(非 0 再读 u32 数量及
	// 每项 u16,u32,u8,u8)。两个标志必须显式写 0:读包器 0x147243B90 对每次读取都
	// 扣减剩余长度,不足即 "PACKET OVERFLOW" → 客户端发 CMD217 {01 1d…} 并断线。
	// 2026-09-16 v72 实测:1 条改动的应答 13 字节靠 8 对齐填充侥幸够读,3 条改动
	// 23 字节填充到 24 后差 1 字节,客户端学完技能即崩(runtime/diagnostic-v72-*)。
	ack = append(ack, request.FinalMode, 0, 0)
	xp, e := store.TotalExperience(ctx, r.ID)
	if e != nil {
		return current, nil, e
	}
	level := g.Level(xp)
	info, e := gamewire.SkillInfo(level, next, points)
	if e != nil {
		return current, nil, e
	}
	if e = store.SaveSkillLayout(ctx, r.ID, c.Source.Checksum, storedSkillLayout(next)); e != nil {
		return current, nil, fmt.Errorf("skill learned but layout save failed: %w", e)
	}
	return next, []entryPacket{{"skill_purchase_ack", 1, 29, ack}, {"learned_skills_updated", 0, 19, info}, {"skill_points_updated", 0, 37, gamewire.ExperiencePoints(level, xp, points)}}, nil
}
