package dnfbridge

import (
	"context"
	"errors"
	"fmt"
	"strings"

	"golang.org/x/text/encoding/simplifiedchinese"

	dnfdungeon "longheng.io/server/internal/modules/dnf/dungeon"
	dnfrepo "longheng.io/server/internal/modules/dnf/repository"
)

// 结算页「再次挑战」在发 op72 成功 ACK 之前必须重新核一遍入场条件。
//
// 旧链路：op72 ACK → 退休已完成 runtime → 复用 op16 入场。无邀请函/疲劳不足时
// op16 被拒（{0, reason, 0}），但客户端已经离开结算页且选择器上下文不完整，
// 之后 back-to-village/放弃游戏全部被拒，只能杀进程。当前客户端也不接受
// op72 失败体 {0, reason}（会继续锁住结算菜单）；复测证明服务端按返回城镇的
// 成功体 {1,1,2} 回包并走既有回城链路，才能释放客户端等待状态。这里拦下
// 资源不足后由调用方把本次点击改写为 ReturnTown，不消耗材料、不退休 runtime
// 后继续尝试入场。
//
// 预检只拦会在两次挑战之间发生变化的资源类条件（入场材料、疲劳、每日次数）。
// 预检自身读不到数据（PVF/仓储临时错误等）时放行，交由正式入场链路按原行为处理，
// 不把基础设施错误放大成「无法再次挑战」。

// currentRetryEntryPrecheck 在 op72 成功 ACK 之前返回再次挑战的入场拒绝原因。
// 返回 nil 表示可以继续原有 ACK + 重进流程。
func (s *Service) currentRetryEntryPrecheck(session *gameSession, runtime *runtimeDungeonState) error {
	if s == nil || session == nil || runtime == nil || session.selectedCharacterID == 0 || runtime.Dungeon.ID == 0 {
		return nil
	}
	// 剧情链/卢克普通序列的「再次挑战」实际进入的是下一张图；不同副本的入场
	// 条件不同，不能拿当前图的票/疲劳去拦下一张图，保持原链路。
	if nextDungeonID, _, hasNextStory := s.resolveNextStoryQuestDungeon(runtime); hasNextStory && nextDungeonID != runtime.Dungeon.ID {
		return nil
	}
	if nextLukeID, hasNextLuke, lukeErr := s.resolveCurrentLukeNormalNextDungeon(runtime); lukeErr == nil && hasNextLuke && int64(nextLukeID) != runtime.Dungeon.ID {
		return nil
	}
	ctx, cancel := context.WithTimeout(context.Background(), createWriteTimeout)
	defer cancel()
	character, err := s.dungeonCharacter(ctx, session.selectedCharacterID, session)
	if err != nil {
		s.logGameEvent(session, "game-dungeon-card-retry-precheck-skipped",
			"char_id", session.selectedCharacterID,
			"dungeon_id", runtime.Dungeon.ID,
			"reason", "character_unavailable",
			"error", err)
		return nil
	}
	if err := s.validateDungeonEntryWithTournament(ctx, character, runtime.Dungeon, session); err != nil {
		if currentRetryEntryRefusalError(err) {
			return err
		}
		s.logGameEvent(session, "game-dungeon-card-retry-precheck-skipped",
			"char_id", session.selectedCharacterID,
			"dungeon_id", runtime.Dungeon.ID,
			"reason", "entry_validation_unavailable",
			"error", err)
		return nil
	}
	if s.options.currentClientVersion != "official-24.9" || !currentHellEntryRequiresTickets(runtime) {
		return nil
	}
	if err := s.validateCurrentHellRetryTickets(ctx, character, runtime); err != nil {
		if currentRetryEntryRefusalError(err) {
			return err
		}
		s.logGameEvent(session, "game-dungeon-card-retry-precheck-skipped",
			"char_id", session.selectedCharacterID,
			"dungeon_id", runtime.Dungeon.ID,
			"reason", "hell_ticket_validation_unavailable",
			"error", err)
	}
	return nil
}

// validateCurrentHellRetryTickets 纯读校验深渊派对/地狱派对的门票替代组；
// 真正扣票仍由入场提交阶段的 consumeCurrentHellPartyGroupEntry 原子执行。
func (s *Service) validateCurrentHellRetryTickets(ctx context.Context, character dnfrepo.CharacterRecord, runtime *runtimeDungeonState) error {
	table, _, err := s.dungeonWorldMap()
	if err != nil {
		return err
	}
	area, found := table.FindAreaByDungeon(runtime.Dungeon.ID)
	if !found {
		return fmt.Errorf("hell ticket area unavailable")
	}
	alternatives, err := currentHellPartyTicketAlternatives(area, runtime.Dungeon)
	if err != nil {
		return err
	}
	repos, ok := s.repositoryGroup()
	if !ok || repos.Inventory == nil {
		return dnfdungeon.ErrOwnerUnavailable
	}
	bag, found, err := repos.Inventory.Load(ctx, character.CharacterID)
	if err != nil {
		return err
	}
	if !found || bag.CharacterID != character.CharacterID {
		return dnfdungeon.ErrEntryItemConsumeInsufficient
	}
	_, err = dnfdungeon.EpicEntryItems(bag, alternatives, s.gameplayNow())
	return err
}

// currentRetryEntryRefusalError 只把资源不足类入场拒绝视为「确定不能再次挑战」。
func currentRetryEntryRefusalError(err error) bool {
	return errors.Is(err, dnfdungeon.ErrEntryRequiredItemMissing) ||
		errors.Is(err, dnfdungeon.ErrEntryItemConsumeInsufficient) ||
		errors.Is(err, dnfdungeon.ErrEntryFatigueExhausted) ||
		errors.Is(err, dnfdungeon.ErrDailyEntryLimit)
}

func formatCurrentRetryEntryBlockedNotice(dungeonName string, err error) string {
	name := strings.TrimSpace(dungeonName)
	if name == "" {
		name = "地下城"
	}
	switch {
	case errors.Is(err, dnfdungeon.ErrEntryRequiredItemMissing), errors.Is(err, dnfdungeon.ErrEntryItemConsumeInsufficient):
		return fmt.Sprintf("【%s】入场材料不足，无法再次挑战。", name)
	case errors.Is(err, dnfdungeon.ErrEntryFatigueExhausted):
		return fmt.Sprintf("【%s】疲劳值不足，无法再次挑战。", name)
	case errors.Is(err, dnfdungeon.ErrDailyEntryLimit):
		return fmt.Sprintf("【%s】今日入场次数已达上限，无法再次挑战。", name)
	default:
		return fmt.Sprintf("【%s】当前不满足入场条件，无法再次挑战。", name)
	}
}

// sendCurrentRetryEntryBlockedNotice 用既有区域系统公告通道把拒绝原因发给玩家。
func (s *Service) sendCurrentRetryEntryBlockedNotice(session *gameSession, runtime *runtimeDungeonState, err error) {
	if s == nil || session == nil || err == nil {
		return
	}
	text := formatCurrentRetryEntryBlockedNotice(s.multiEpicDungeonDisplayName(runtime), err)
	if strings.TrimSpace(text) == "" {
		return
	}
	encoded, encodeErr := simplifiedchinese.GBK.NewEncoder().Bytes([]byte(text))
	if encodeErr != nil {
		s.logGameEvent(session, "game-dungeon-card-retry-notice-encode-failed", "error", encodeErr)
		return
	}
	if sendErr := s.sendGameUpperRawClass(session, currentAreaChatNotifyOpcode, buildBroadcastSystemNoticeBody(encoded), 0); sendErr != nil {
		s.logGameEvent(session, "game-dungeon-card-retry-notice-send-failed", "error", sendErr)
	}
}
