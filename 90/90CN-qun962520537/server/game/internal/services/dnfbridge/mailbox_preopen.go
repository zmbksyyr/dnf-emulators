package dnfbridge

// 诊断变体 preopen（admin action mailbox_variant -> "preopen"，默认 off）：
//
// RE2（2026-11-22）：客户端 0x61 列表 handler 只填邮箱仓库、不置 UI 脏标记；UI 重建
// 只在收到置脏帧（op96 ACK / 0x63 报警 / op95 ACK）后发生。preopen 在玩家登录 /
// 切换场景完成时，先把当前邮箱内容以生产 writer 构造成一页 class0/0x61（flag=0）
// 主动推给客户端，把仓库预填好；之后玩家开邮箱时 op96 ACK 一置脏，UI 就能直接
// 重建出列表。这是备用验证项，不改变默认生产路径。

import (
	"context"
	"strconv"

	"longheng.io/server/internal/modules/dnf/dnfenum"
	"longheng.io/server/internal/modules/dnf/mail"
)

// pushPreopenMailboxList 在场景就绪时按诊断变体预填邮箱仓库；非 preopen/preopen2 时立即返回。
func (s *Service) pushPreopenMailboxList(session *gameSession, source string) {
	if session == nil {
		return
	}
	switch mail.MailboxVariantMode() {
	case "preopen", "preopen2":
	default:
		return
	}
	identity, current := s.boundGameSessionCharacterSnapshot(session)
	if !current {
		return
	}
	go func() {
		repos, ok := s.repositoryGroup()
		if !ok || repos.Mailbox == nil {
			return
		}
		ctx, cancel := context.WithTimeout(context.Background(), createWriteTimeout)
		defer cancel()
		charID := strconv.Itoa(int(identity.character))
		result, err := mail.NewOwner(repos).Open(ctx, charID)
		if err != nil {
			s.logWarn("dnfbridge mailbox preopen list load failed",
				"char_id", identity.character, "source", source, "error", err)
			return
		}
		// op96 的 PVF 类型解析器：拿不到时退回 nil（无附件邮件行宽不受影响）。
		resolver, _ := s.alignedMailboxItemResolverForCommand(dnfenum.CmdPacketMailboxOpen)
		body, err := mail.BuildMailboxListNotificationPage(result.Mails, result.NotLoaded, result.ObservedAt, resolver)
		if err != nil {
			s.logWarn("dnfbridge mailbox preopen list build failed",
				"char_id", identity.character, "source", source, "error", err)
			return
		}
		if err := s.tryPostGameSessionCharacterEvent(
			identity.session,
			"mailbox-preopen-list",
			identity.character,
			identity.generation,
			func() error {
				if !s.boundGameSessionCharacterCurrent(identity) {
					return nil
				}
				return s.sendGameUpperRawClassCodec(identity.session, mail.MailboxListNotificationMessageID, body, 0, true)
			},
		); err != nil {
			return
		}
		s.logInfo("mailbox-preopen-list-sent",
			"char_id", identity.character,
			"rows", len(result.Mails),
			"body_len", len(body),
			"source", source)
	}()
}
