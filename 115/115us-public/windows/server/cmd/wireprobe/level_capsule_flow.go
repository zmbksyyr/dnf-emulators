package main

import (
	"context"
	"crypto/sha256"
	"dfolan/internal/catalog"
	"dfolan/internal/character"
	"dfolan/internal/game/protocol"
	"dfolan/internal/inventory"
	"fmt"
	"time"
)

func (w *worldSession) useJumpLevelCapsule(ctx context.Context, p, raw []byte, prefix string, event func(map[string]any)) ([]outboundPacket, error) {
	slot, err := protocol.DecodeJumpLevelCapsule(p)
	if err != nil {
		return nil, err
	}
	if w == nil || w.role.ID == 0 || w.role.AccountID != w.account || w.progression == nil || w.loot == nil || w.service == nil || w.characters == nil || prefix == "" || len(raw) == 0 {
		return nil, fmt.Errorf("capsule requires an owned entered character and source catalogs")
	}
	if w.activeDungeon != nil || w.inTutorial || w.odyssey {
		// >>> [115US-MOD:level-capsule] 直升/助推胶囊
		// 诊断：把三个门禁位的真实取值落盘，用来判定「吃胶囊没反应」到底是哪一个条件挡住
		if event != nil {
			event(map[string]any{"kind": "jump_level_capsule_refused", "reason": "mode_gate", "character_id": w.role.ID, "in_dungeon": w.activeDungeon != nil, "in_tutorial": w.inTutorial, "odyssey": w.odyssey, "level": w.level})
		}
		// <<< [115US-MOD:level-capsule]
		return nil, fmt.Errorf("请在普通模式的赛丽亚房间使用胶囊")
	}
	area, ok := w.service.Catalog.Areas[catalog.AreaKey(w.state.Position.Town, w.state.Position.Area)]
	if !ok || w.service.Catalog.Source.Checksum != w.loot.Catalog.Source.Checksum {
		// >>> [115US-MOD:level-capsule] 直升/助推胶囊
		if event != nil {
			event(map[string]any{"kind": "jump_level_capsule_refused", "reason": "source_missing", "character_id": w.role.ID, "area_found": ok, "service_checksum": w.service.Catalog.Source.Checksum, "loot_checksum": w.loot.Catalog.Source.Checksum, "town": w.state.Position.Town, "area": w.state.Position.Area})
		}
		// <<< [115US-MOD:level-capsule]
		return nil, fmt.Errorf("capsule world source missing")
	}
	key := fmt.Sprintf("jump-level-capsule:%s:%x", prefix, sha256.Sum256(raw))
	previousLevel := w.level
	saved, applied, err := w.progression.UseLevelCapsule(ctx, w.role, w.loot.Catalog, slot, area.SeriaReturnWarp, key, time.Now())
	if err != nil {
		// >>> [115US-MOD:level-capsule] 直升/助推胶囊
		// 诊断：服务端拒绝的真实原因（例如角色已经是 115、胶囊无法再增加经验）
		if event != nil {
			event(map[string]any{"kind": "jump_level_capsule_refused", "reason": "progression", "detail": err.Error(), "character_id": w.role.ID, "slot": slot, "level": w.level})
		}
		// <<< [115US-MOD:level-capsule]
		return nil, err
		// >>> [115US-MOD:level-capsule] 直升/助推胶囊
	}
	if event != nil {
		event(map[string]any{"kind": "jump_level_capsule_applied", "character_id": saved.ID, "slot": slot, "before_level": previousLevel, "applied": applied})
		// <<< [115US-MOD:level-capsule]
	}
	saved.WireID = w.role.WireID
	experience, err := character.ExperiencePayload(saved)
	if err != nil {
		return nil, err
	}
	bag, err := inventory.ReadBag(saved.State)
	if err != nil {
		return nil, err
	}
	row := protocol.EmptyOrdinaryItem(slot)
	if owned, ok := bag.RowAt(slot); ok {
		row = owned
	}
	update, err := protocol.InventoryUpdate([][protocol.CurrentItemRecordSize]byte{row})
	if err != nil {
		return nil, err
	}
	w.role, w.level = saved, experience[0]
	// The popup already closes on the native request. Reuse the existing
	// absolute inventory/EXP readers; no speculative CMD507 acknowledgement.
	plan := []outboundPacket{{"升级胶囊库存同步", 0, 14, update}}
	if applied && previousLevel != w.level {
		// >>> [115US-MOD:level-capsule] 直升/助推胶囊
		// 2026-10-21 实机：662 的三段式（mode0旧→NOTI37→mode0新）在玩家客户端不工作，
		// 等级仍停旧值。GM 在线改等级（local_gm.go）验证过的顺序是 NOTI37(新) → mode0(新)。
		// 去掉 mode0(旧) 打底帧，避免 self actor 重建间隙导致 NOTI37 被丢弃。
		if skills, e := w.automaticSkillRefresh(); e == nil {
			plan = append(plan, skills...)
			// <<< [115US-MOD:level-capsule]
		}
	}
	plan = append(plan, outboundPacket{"升级胶囊等级同步", 0, 37, experience})
	if applied && previousLevel != w.level {
		if after, e := w.characters.EntryBasicProbe(saved, w.characters.ChannelContext); e == nil {
			plan = append(plan, outboundPacket{"升级胶囊角色重建", 0, 2, after})
		}
		if worn, e := inventory.WornSpaceUpdate(saved.State); e == nil && len(worn) > 0 {
			plan = append(plan, outboundPacket{"升级胶囊装备外观同步", 0, 14, worn})
		}
		// <<< [115US-MOD:level-capsule]
		if bag.TitleSkin != 0 {
			// Keep the confirmed title-book appearance and applied marker
			// after rebuilding its equipped-title object, as on town entry.
			plan = append(plan, outboundPacket{"升级胶囊称号外观恢复", 1, 560, protocol.TitleAppearanceSuccess(bag.TitleSkin)})
		}
		// [115US-DEL:level-capsule] 删除上游代码: }
		if w.quests != nil {
			available, err := w.availableQuestPayload(ctx)
			if err != nil {
				return nil, err
			}
			plan = append(plan, outboundPacket{"升级胶囊可接任务同步", 0, 21, available})
		}
	}
	if event != nil {
		// >>> [115US-MOD:level-capsule] 直升/助推胶囊
		names := make([]string, 0, len(plan))
		for _, p := range plan {
			names = append(names, fmt.Sprintf("%s(kind=%d,id=%d,len=%d)", p.Name, p.Kind, p.ID, len(p.Payload)))
		}
		event(map[string]any{"kind": "jump_level_capsule_committed", "character_id": saved.ID, "slot": slot, "before_level": previousLevel, "level": w.level, "applied": applied, "packets": names})
		// <<< [115US-MOD:level-capsule]
	}
	return plan, nil
}
