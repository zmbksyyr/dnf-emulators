package tutorial

import (
	"context"
	"dnflocal/internal/gamewire"
	"fmt"
	"time"
)

func (s *Session) Settlement(id uint16, b []byte) ([]Packet, error) {
	if !s.Active || !s.Completed || !s.Loaded || s.Store == nil || s.Gameplay == nil || s.Role == 0 {
		return nil, fmt.Errorf("settlement requires owned completed dungeon")
	}
	switch id {
	case 46:
		if len(b) < 16 || len(b) > 256 {
			return nil, fmt.Errorf("invalid play result request")
		}
		if s.ResultPackets != nil {
			return s.ResultPackets, nil
		}
		// Current client evidence distinguishes ordinary dungeon settlement from
		// tutorial/story quest settlement. Only ordinary dungeon runs enter the
		// card protocol; quest-bound maps continue directly after result display.
		cardsEnabled := s.Normal && s.Dungeon.QuestID == 0 && !s.Gameplay.ClearDisabled(s.Dungeon)
		if cardsEnabled {
			gold, e := s.Gameplay.ClearCardGold(s.Dungeon)
			if e != nil {
				return nil, e
			}
			if s.Run == "" {
				return nil, fmt.Errorf("card completion run missing")
			}
			s.CardGold, e = s.Store.FreezeClearCardGold(context.Background(), s.Role, s.Run, s.Gameplay.Source.Checksum, gold)
			if e != nil {
				return nil, e
			}
			item, e := s.Gameplay.FreeClearCard(s.Dungeon)
			if e != nil {
				return nil, e
			}
			s.CardTemplate, e = s.Store.FreezeClearCard(context.Background(), s.Role, s.Run, s.Gameplay.Source.Checksum, item)
			if e != nil {
				return nil, e
			}
		}
		duration := uint32(0)
		if !s.StartedAt.IsZero() {
			duration = uint32(time.Since(s.StartedAt).Milliseconds())
		}
		gain, e := s.Gameplay.ClearExperience(s.Dungeon)
		if e != nil {
			return nil, e
		}
		key := fmt.Sprintf("tutorial-clear:%s:%d:%d", s.Gameplay.Source.Checksum, s.Role, s.Dungeon.ID)
		if s.Normal {
			key = fmt.Sprintf("dungeon-clear:%s:%d:%d:%s", s.Gameplay.Source.Checksum, s.Role, s.Dungeon.ID, s.Run)
		}
		xp, _, e := s.Store.AddExperience(context.Background(), s.Role, key, uint64(gain), s.Gameplay.Level)
		if e != nil {
			return nil, e
		}
		points, e := s.Store.RemainingSkillPoints(context.Background(), s.Role, s.Gameplay.Level(xp), *s.Gameplay)
		if e != nil {
			return nil, e
		}
		monsterXP, e := s.Store.RunMonsterExperience(context.Background(), s.Role, s.Run)
		if e != nil {
			return nil, e
		}
		if s.QuestExperiencePreview != nil {
			s.QuestPreviewExperience, e = s.QuestExperiencePreview(s.Dungeon.QuestID)
			if e != nil {
				return nil, e
			}
		}
		s.ResultPackets = []Packet{{"tutorial_play_result", 0, 34, gamewire.TutorialPlayResult(s.Actor, duration)}, {"tutorial_result_character", 0, 37, gamewire.ExperiencePoints(s.Gameplay.Level(xp), xp, points)}, {"tutorial_clear_reward", 0, 35, gamewire.ClearRewardWithQuestExperience(gain, s.CardGold, s.CardTemplate, monsterXP, s.QuestPreviewExperience)}}
		return s.ResultPackets, nil
	case 69:
		// 当前客户端结算窗 146e426a0 在结果动画后对所有非教程副本都发送空包 CMD69
		// (只看副本状态 [+0x86c]!=0x45,不看是否任务副本)。其回包处理器 1456a37e0 不读
		// 正文:非 `[event dungeon]`(PVF +0x608)或 `[event dungeon reward type]`(+0x660)
		// 为 0 的副本直接把结果窗切到状态 2(146e65710(win,2),启用底部按钮);
		// 只有事件副本才继续 CMD70/71 翻牌链。之前对任务副本拒绝 CMD69 使客户端
		// 停在等待态,"通关奖励"下方没有任何按钮(2026-09-16 v68 用户实测,DNF-004/030)。
		if s.ResultPackets == nil || len(b) != 0 {
			return nil, fmt.Errorf("card scroll before result")
		}
		s.CardPhase = 1
		return []Packet{{"card_scroll_ack", 1, 69, []byte{1}}}, nil
	case 70:
		// v69 实测(runtime/diagnostic-v69-20260916-005808,剧情副本 9):客户端在 CMD69
		// 应答后仍发 CMD70(应答处理器 1456a37e0 的 145655800/+0x784 分支),CMD70 被拒
		// 则结果窗停在等待态,空格/F12 都不发 CMD72。因此 70/71 对所有已发结果的副本
		// 都按当前 EXE 读取格式应答;不开放翻牌的副本牌面内容为空(金币 0、物品 0),
		// 不冻结、不发放任何奖励。
		if s.CardPhase < 1 || len(b) != 0 {
			return nil, fmt.Errorf("card layout before scroll")
		}
		s.CardPhase = 2
		remaining := uint16(0)
		if s.FatigueLimit >= s.FatigueUsed {
			remaining = s.FatigueLimit - s.FatigueUsed
		}
		return []Packet{{"card_layout", 1, 70, gamewire.TutorialCardLayout(remaining)}}, nil
	case 71:
		if s.CardPhase < 2 || len(b) < 1 || len(b) > 16 {
			return nil, fmt.Errorf("card selection before layout")
		}
		if b[0] > 7 {
			return nil, fmt.Errorf("card selection outside current layout")
		}
		s.CardPhase = 3
		packets, e := s.ClaimCard()
		if e != nil {
			return nil, e
		}
		out := []Packet{{"tutorial_card_selected", 1, 71, gamewire.TutorialSelectedCard(b[0], s.CardGold, s.CardTemplate)}}
		return append(out, packets...), nil
	case 72:
		if s.ResultPackets == nil || len(b) < 2 || len(b) > 16 {
			return nil, fmt.Errorf("invalid result action")
		}
		var packets []Packet
		if s.CardPhase == 2 {
			s.CardPhase = 3
			packets = append(packets, Packet{"tutorial_card_auto_selected", 1, 71, gamewire.TutorialSelectedCard(0, s.CardGold, s.CardTemplate)})
			claimed, e := s.ClaimCard()
			if e != nil {
				return nil, e
			}
			packets = append(packets, claimed...)
		}
		if b[0] == 1 {
			claimed, e := s.ClaimCard()
			if e != nil {
				return nil, e
			}
			// The early-action branch above may already contain the reveal and
			// wallet update. A repeated claim is empty, not a replacement batch.
			packets = append(packets, claimed...)
		}
		return append(packets, Packet{"result_action_ack", 1, 72, []byte{1, b[0], b[1]}}), nil
	}
	return nil, fmt.Errorf("unknown settlement command")
}

func (s *Session) cardsEnabled() bool {
	return s.Normal && s.Dungeon.QuestID == 0 && s.Gameplay != nil && !s.Gameplay.ClearDisabled(s.Dungeon)
}

func (s *Session) ClaimCard() ([]Packet, error) {
	if s.CardClaimed || s.CardTemplate == 0 && s.CardGold == 0 {
		return nil, nil
	}
	var packets []Packet
	if s.CardGold > 0 {
		balance, e := s.Store.CollectGold(context.Background(), s.Role, "clear-card-gold:"+s.Run, s.CardGold)
		if e != nil {
			return nil, e
		}
		packets = append(packets, Packet{"clear_card_gold_committed", 0, 14, gamewire.ItemList(0, []gamewire.ItemRecord{gamewire.GoldRecord(balance)}, false)})
	}
	if s.CardTemplate == 0 {
		s.CardClaimed = true
		return packets, nil
	}
	def, ok := s.Gameplay.Items[s.CardTemplate]
	if !ok || def.Stackable {
		return nil, fmt.Errorf("clear card item absent from source equipment")
	}
	stored, e := s.Store.Collect(context.Background(), s.Role, "clear-card:"+s.Run, s.CardTemplate, def.Durability)
	if e != nil {
		return nil, e
	}
	s.CardClaimed = true
	return append(packets, Packet{"clear_card_item_committed", 0, 14, gamewire.ItemList(0, []gamewire.ItemRecord{gamewire.StoredItemRecord(stored)}, false)}), nil
}
