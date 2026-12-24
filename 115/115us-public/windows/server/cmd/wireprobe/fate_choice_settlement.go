package main

import (
	"context"
	"fmt"

	"dfolan/internal/database"
	"dfolan/internal/game/protocol"
)

// 命运抉择（活动副本 400001963）的服务端结算。
//
// 这个副本的波次与节点全在客户端跑：服务端只认「进图」和玩家主动放弃（CMD42），
// 打怪过程一帧都不回服务端。2026-10-29 云服一趟 17 分钟实机里收到 784 帧 CMD38
// （USE_SKILL），CMD39/45/46/117 一帧都没有 —— 服务端根本不知道房间清没清。
// 全日志唯一的「打完最后一个节点」信号是 CMD1895（8 字节 04000000 00000000，
// 同一趟只发一次）；它此前未登记，被静默丢弃，客户端发完就停在波次结束画面，
// 玩家只能手动放弃（业主反馈「打完命运抉择卡住」）。
//
// 业主 2026-10-29 定的口径：收到 1895 就把奖励寄到邮箱、发一条公告、再把玩家请回城。
// 这里**不伪造**结算/翻牌帧：本副本的 dgn 把 exp、result board、reward card、gold、
// clear reward 全部关掉了，客户端没有可走的结算链，凭空造帧只会卡在未知状态。
const (
	fateChoiceDungeonID = 400001963
	fateChoiceMailKey   = "fate-choice-clear-v1"
	fateChoiceMailFrom  = "命运抉择"
	fateChoiceMailBody  = "命运抉择通关奖励已送达，请查收。"
	fateChoiceNotice    = "命运抉择已通关：奖励已发送到邮箱，请注意查收。"
	fateChoiceMailIssue = "命运抉择已通关，但奖励邮件投递失败（可能是邮箱已满）。请联系管理员补发。"
	fateChoiceSpace     = 0 // 0 = 普通背包
)

// fateChoiceRewards 取本副本 evt 自己声明的两件奖励：
//
//	[reward storybook] 50052830 1
//	[seven sins clear dungeon reward once] 60000 77000 50052840 1
//
// 服务端没有实装活动的七罪/大天使点数，这里按「通关即发」处理。要换奖励只改这一处。
var fateChoiceRewards = []database.GrantItem{
	{Template: 50052830, Amount: 1},
	{Template: 50052840, Amount: 1},
}

// fateChoiceClear 在 CMD1895 到达时结算一趟命运抉择：邮件发奖（按 RunID 幂等）→
// 新邮件提示 NOTI99 → 公告 NOTI488 → leaveDungeon 的回城链（自带 CMD42 应答）。
//
// 发奖失败（邮箱满等）**不**把玩家留在死图里：照常请离，公告改成补发说明，
// 失败原因进 events 供 GM 核对。
//
// 返回 nil plan 表示「这条 1895 不属于命运抉择」，调用方保持静默 —— 与它此前被
// 丢弃的行为一致，不在别的副本上凭空冒帧。
func (w *worldSession) fateChoiceClear(ctx context.Context, event func(map[string]any)) ([]outboundPacket, error) {
	if w == nil || w.role.ID == 0 || w.activeDungeon == nil {
		return nil, fmt.Errorf("fate choice clear requires owned dungeon")
	}
	if w.activeDungeon.Definition.ID != fateChoiceDungeonID {
		return nil, nil
	}
	if !w.activeDungeon.Loaded {
		return nil, fmt.Errorf("fate choice clear before dungeon loading")
	}
	if w.store == nil {
		return nil, fmt.Errorf("fate choice clear without store")
	}
	assets, e := database.SystemMailAssets(fateChoiceSpace, fateChoiceRewards)
	if e != nil {
		return nil, e
	}
	key := fmt.Sprintf("%s:%d:%s", fateChoiceMailKey, w.role.ID, w.activeDungeon.RunID)
	messageID, applied, mailErr := w.store.CommitSystemMail(ctx, w.role.AccountID, w.role.ID,
		w.role.ConfigVersion, key, "reward-mail-v1", fateChoiceMailFrom, fateChoiceMailBody, assets)
	notice := fateChoiceNotice
	if mailErr != nil {
		notice = fateChoiceMailIssue
	}
	leave, e := w.leaveDungeon()
	if e != nil {
		return nil, e
	}
	plan := leave
	if mailErr == nil {
		if alarm, _, alarmErr := w.mailboxAlarm(ctx); alarmErr == nil {
			plan = append(plan, outboundPacket{"fate_choice_mailbox_alarm", 0, 99, alarm})
		}
	}
	if body, noticeErr := protocol.TextDialogNotice(notice); noticeErr == nil {
		plan = append(plan, outboundPacket{"fate_choice_clear_notice", 0, 488, body})
	}
	if event != nil {
		note := map[string]any{
			"kind": "fate_choice_clear", "character_id": w.role.ID, "dungeon": w.activeDungeon.Definition.ID,
			"run": w.activeDungeon.RunID, "mail_id": messageID, "mail_applied": applied,
			"items": len(fateChoiceRewards), "steps": len(plan),
		}
		if mailErr != nil {
			note["mail_error"] = mailErr.Error()
		}
		event(note)
	}
	return plan, nil
}
