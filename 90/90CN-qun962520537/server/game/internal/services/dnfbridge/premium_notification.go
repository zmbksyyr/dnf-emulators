package dnfbridge

import (
	"context"
	"fmt"

	"longheng.io/server/internal/modules/dnf/alignedcmd"
	"longheng.io/server/internal/modules/dnf/premium"
	dnfrepo "longheng.io/server/internal/modules/dnf/repository"
)

// queuePremiumRefreshForOnlineRecipient 把“账号契约已被外部 GM 进程改写”这一事实
// 投影给在线角色：重新从仓储加载账号，下发黑钻激活通知（class0/NOTI 0x42，
// wire type 56），刷新疲劳状态与魔王契约明细。离线角色无需处理——下次选角时
// 选角/进城镇引导会按 DB 重新投影。
//
// 背景：CDK 兑换的黑钻由 GM 进程直接写 dnf_account_metadata 的
// premium_expire_17（账号级，角色共享），只改库不会主动推包；在线客户端要等
// 重新登录才看到黑钻与疲劳变化。本管理动作只读 + 发包，不写任何持久化状态，
// 因此可以反复调用（幂等）。
func (s *Service) queuePremiumRefreshForOnlineRecipient(characterID uint16) (bool, error) {
	identity, online := s.onlineGameSessionCharacterSnapshot(characterID)
	if !online {
		return false, nil
	}
	err := s.tryPostGameSessionCharacterEvent(identity.session, "premium-refresh", identity.character, identity.generation, func() error {
		if !s.boundGameSessionCharacterCurrent(identity) {
			return nil
		}
		ctx, cancel := context.WithTimeout(context.Background(), createWriteTimeout)
		defer cancel()
		repositories, ok := s.repositoryGroup()
		if !ok || repositories.Account == nil {
			return fmt.Errorf("premium repositories are unavailable")
		}
		account, found, err := repositories.Account.Load(ctx, s.accountIDForSession(identity.session))
		if err != nil {
			return fmt.Errorf("load premium account state: %w", err)
		}
		if !found {
			account = dnfrepo.AccountRecord{}
		}
		now := s.gameplayNow().UTC()
		if premium.Active(account, premium.TypeBlackDiamond, now) {
			remaining := premium.ExpireAt(account, premium.TypeBlackDiamond) - now.Unix()
			if remaining < 0 {
				remaining = 0
			}
			if err := s.sendGameUpperRawClassCodec(
				identity.session,
				currentPremiumActivatedMsgID,
				buildCurrentPremiumActivatedBody(premium.TypeBlackDiamond, remaining),
				0,
				true,
			); err != nil {
				return fmt.Errorf("send black diamond activation: %w", err)
			}
			if err := s.sendAlignedPostAction(
				identity.session,
				alignedcmd.Result{Operation: "admin_notify_premium"},
				alignedcmd.PostActionRefreshFatigueState,
			); err != nil {
				return fmt.Errorf("refresh fatigue after black diamond: %w", err)
			}
		}
		if err := s.sendCurrentPremiumServiceState(identity.session, "admin_notify_premium"); err != nil {
			return fmt.Errorf("send premium service state: %w", err)
		}
		return nil
	})
	return true, err
}
