package dnfbridge

// op96（打开邮箱）的应答投递编排。
//
// 默认生产路径（list → ACK → list，2026-11-22 RE2/mail-diff 假设）：
//   客户端在收到 **op96 ACK** 时才建窗口/刷新邮箱列表，而且 ACK 建窗时可能清空
//   仓库；class0/0x61 列表 handler 只填仓库、不置 UI 脏标记。所以：
//     op96 请求 → class0/0x61 列表帧（立即, flag=0, 内容不变）
//               → 80ms → op96 ACK（class1, 01 00 00）
//               → 再 100ms → 重发同一份 0x61 列表帧（flag=0）
//   这样无论 ACK 是否清仓，窗口建立之后都会再收到一份列表数据。
//   不补 class0/0x63 报警帧（排除干扰）。
//
// 诊断变体（默认 off）：
//   ackfirst  旧顺序对比：ACK 立即 → 600ms 后列表帧。
//   preopen   进场景 preopen 预填 + op96 走旧 list-first（单次列表 → 80ms ACK）。
//   preopen2  进场景 preopen 预填 + op96 走默认 list→ACK→list。
//   sweep/class1/senderfix：保持原来的同步帧序（字段二分证据依赖固定顺序）。
//
// 连接/角色已失效时静默丢弃延迟帧（只记日志）。

import (
	"context"
	"errors"
	"time"

	"longheng.io/server/internal/modules/dnf/alignedcmd"
	"longheng.io/server/internal/modules/dnf/dnfenum"
	"longheng.io/server/internal/modules/dnf/mail"
)

const (
	// mailboxOpenAckDelayMS 是 list-ack-list 路径里 list1 与 ACK 之间的间隔。
	mailboxOpenAckDelayMS = 80
	// mailboxOpenList2DelayMS 是 ACK 与第二份列表帧之间的间隔。
	mailboxOpenList2DelayMS = 100
	// mailboxOpenListDelayMS 是 ackfirst 诊断变体里 ACK 与列表帧之间的间隔（旧顺序）。
	mailboxOpenListDelayMS = 600
	// mailboxFrameWaitTimeout 是等待会话事件循环执行一帧发送的上限；超过按连接失效丢弃。
	mailboxFrameWaitTimeout = 3 * time.Second
)

var (
	// mailboxOpenAckDelay 是 list1→ACK 的间隔；单测可缩短。
	mailboxOpenAckDelay = mailboxOpenAckDelayMS * time.Millisecond
	// mailboxOpenList2Delay 是 ACK→list2 的间隔；单测可缩短。
	mailboxOpenList2Delay = mailboxOpenList2DelayMS * time.Millisecond
	// mailboxOpenListDelay 是 ackfirst 的 ACK→列表间隔；单测可缩短。
	mailboxOpenListDelay = mailboxOpenListDelayMS * time.Millisecond
)

// errMailboxDeliverSessionGone 表示延迟窗口内角色/连接已换掉；属于静默丢弃。
var errMailboxDeliverSessionGone = errors.New("mailbox delayed delivery session is gone")

// mailboxListFrameSender 发送一帧延迟帧；生产是会话事件循环安全发送，
// 单测注入 mock 记录发出的帧。
type mailboxListFrameSender func(alignedcmd.UpperResponse) error

// op96 应答的投递模式（由临时诊断变体 mailbox_variant 选择）。
const (
	mailboxDeliveryListAckList = "listacklist" // 默认生产路径：list → ACK → list
	mailboxDeliveryListFirst   = "listfirst"   // preopen 诊断：list → ACK（单次列表）
	mailboxDeliveryAckFirst    = "ackfirst"    // 诊断对比：ACK → list（旧顺序）
	mailboxDeliverySync        = "sync"        // sweep/class1/senderfix：原同步帧序
)

// mailboxOpenDeliveryMode 把 mailbox_variant 映射成 op96 投递模式。
func mailboxOpenDeliveryMode(mode string) string {
	switch mode {
	case "sweep", "class1", "senderfix":
		return mailboxDeliverySync
	case "ackfirst":
		return mailboxDeliveryAckFirst
	case "preopen":
		// 旧 list-first 单次列表：与 preopen2 对比 ACK 后补发是否必要。
		return mailboxDeliveryListFirst
	default:
		// off / preopen2 / 未知值都走生产 list→ACK→list。
		return mailboxDeliveryListAckList
	}
}

// isMailboxOpenAckFrame 判断一帧是否 op96 的成功 ACK（class1/op96）。
func isMailboxOpenAckFrame(response alignedcmd.UpperResponse) bool {
	return response.Classification == 1 && response.MsgID == uint16(dnfenum.CmdPacketMailboxOpen)
}

// isMailboxOpenListFrame 判断一帧是否 op96 的 class0/0x61 列表帧。
func isMailboxOpenListFrame(response alignedcmd.UpperResponse) bool {
	return response.Classification == 0 && response.MsgID == mail.MailboxListNotificationMessageID
}

// splitMailboxOpenDelivery 把 op96 的应答拆成列表帧、ACK 帧与其它帧。
func splitMailboxOpenDelivery(responses []alignedcmd.UpperResponse) (list, ack, other []alignedcmd.UpperResponse) {
	for _, response := range responses {
		switch {
		case isMailboxOpenListFrame(response):
			list = append(list, response)
		case isMailboxOpenAckFrame(response):
			ack = append(ack, response)
		default:
			other = append(other, response)
		}
	}
	return list, ack, other
}

// deliverMailboxListFrames 按原顺序逐帧发送；任一帧失败即停止。
func deliverMailboxListFrames(frames []alignedcmd.UpperResponse, sender mailboxListFrameSender) error {
	for _, frame := range frames {
		if err := sender(frame); err != nil {
			return err
		}
	}
	return nil
}

// waitMailboxDelay 等待一段延迟；ctx 提前结束返回 ctx 错误。
func waitMailboxDelay(ctx context.Context, delay time.Duration) error {
	if delay <= 0 {
		return nil
	}
	timer := time.NewTimer(delay)
	defer timer.Stop()
	if ctx == nil {
		ctx = context.Background()
	}
	select {
	case <-timer.C:
		return nil
	case <-ctx.Done():
		return ctx.Err()
	}
}

// sendMailboxFrameOnSession 把一帧安全地投递到会话事件循环并等待执行结果。
// 角色/连接已失效、事件循环停止或等待超时都返回错误（调用方只记日志、静默丢弃）。
func (s *Service) sendMailboxFrameOnSession(identity boundGameSessionCharacter, frame alignedcmd.UpperResponse) error {
	result := make(chan error, 1)
	postErr := s.tryPostGameSessionCharacterEvent(
		identity.session,
		"mailbox-deliver-frame",
		identity.character,
		identity.generation,
		func() error {
			if !s.boundGameSessionCharacterCurrent(identity) {
				result <- errMailboxDeliverSessionGone
				return errMailboxDeliverSessionGone
			}
			err := s.sendGameUpperRawClassCodec(identity.session, frame.MsgID, frame.Body, frame.Classification, frame.AllowCodec)
			result <- err
			return err
		},
	)
	if postErr != nil {
		return postErr
	}
	ctx := identity.session.ctx
	if ctx == nil {
		ctx = context.Background()
	}
	timer := time.NewTimer(mailboxFrameWaitTimeout)
	defer timer.Stop()
	select {
	case err := <-result:
		return err
	case <-ctx.Done():
		return ctx.Err()
	case <-timer.C:
		return errMailboxDeliverSessionGone
	}
}

// deliverMailboxFramesAfterDelay 等待 delay 后逐帧发送；ctx 提前结束则不发送。
func deliverMailboxFramesAfterDelay(
	ctx context.Context,
	delay time.Duration,
	frames []alignedcmd.UpperResponse,
	send mailboxListFrameSender,
) (delivered bool, err error) {
	if err := waitMailboxDelay(ctx, delay); err != nil {
		return false, err
	}
	if err := deliverMailboxListFrames(frames, send); err != nil {
		return true, err
	}
	return true, nil
}

// deliverAfterList1 在 list1 已由调用方发出后，完成默认 list→ACK→list 投递的
// 后半段：等 ackDelay 发 ACK，成功后再等 list2Delay 重发列表帧。
// 参数化延迟便于单测；生产用 mailboxOpenAckDelay / mailboxOpenList2Delay。
func deliverAfterList1(
	ctx context.Context,
	ackFrames []alignedcmd.UpperResponse,
	list2Frames []alignedcmd.UpperResponse,
	ackDelay time.Duration,
	list2Delay time.Duration,
	send mailboxListFrameSender,
) (ackOK bool, list2OK bool, err error) {
	if delivered, sendErr := deliverMailboxFramesAfterDelay(ctx, ackDelay, ackFrames, send); sendErr != nil || !delivered {
		return false, false, sendErr
	}
	if delivered, sendErr := deliverMailboxFramesAfterDelay(ctx, list2Delay, list2Frames, send); sendErr != nil || !delivered {
		return true, false, sendErr
	}
	return true, true, nil
}

// sendMailboxOpenResponses 是 op96 的应答投递入口（替代直接 sendAlignedUpperResponses）。
func (s *Service) sendMailboxOpenResponses(session *gameSession, result alignedcmd.Result) error {
	switch mailboxOpenDeliveryMode(mail.MailboxVariantMode()) {
	case mailboxDeliverySync:
		return s.sendAlignedUpperResponses(session, result)
	case mailboxDeliveryAckFirst:
		return s.sendMailboxOpenAckFirst(session, result)
	case mailboxDeliveryListFirst:
		return s.sendMailboxOpenListFirst(session, result)
	default:
		return s.sendMailboxOpenListAckList(session, result)
	}
}

// sendMailboxOpenListAckList 是默认生产路径：立即发 0x61，80ms 后 ACK，再 100ms 后重发 0x61。
func (s *Service) sendMailboxOpenListAckList(session *gameSession, result alignedcmd.Result) error {
	list, ack, other := splitMailboxOpenDelivery(result.UpperResponses)
	immediate := append(append([]alignedcmd.UpperResponse(nil), other...), list...)
	if len(immediate) > 0 {
		immediateResult := result
		immediateResult.UpperResponses = immediate
		if err := s.sendAlignedUpperResponses(session, immediateResult); err != nil {
			return err
		}
	}
	if len(ack) == 0 && len(list) == 0 {
		return nil
	}
	identity, current := s.boundGameSessionCharacterSnapshot(session)
	if !current {
		s.logMailboxDeliverListAckList("ok", "fail", "fail")
		return nil
	}
	s.scheduleListAckList(identity, ack, list)
	return nil
}

// scheduleListAckList 在 list1 已同步发出后起 goroutine：80ms ACK、再 100ms 重发 list2。
func (s *Service) scheduleListAckList(identity boundGameSessionCharacter, ackFrames, listFrames []alignedcmd.UpperResponse) {
	ackCopy := append([]alignedcmd.UpperResponse(nil), ackFrames...)
	listCopy := append([]alignedcmd.UpperResponse(nil), listFrames...)
	go func() {
		ctx := identity.session.ctx
		if ctx == nil {
			ctx = context.Background()
		}
		ackOK, list2OK, err := deliverAfterList1(
			ctx,
			ackCopy,
			listCopy,
			mailboxOpenAckDelay,
			mailboxOpenList2Delay,
			func(frame alignedcmd.UpperResponse) error {
				return s.sendMailboxFrameOnSession(identity, frame)
			},
		)
		s.logMailboxDeliverListAckList("ok", okState(ackOK), okState(list2OK))
		if err != nil {
			s.logWarn("dnfbridge mailbox list-ack-list failed", "char_id", identity.character, "error", err)
		}
	}()
}

// sendMailboxOpenListFirst 是 preopen 诊断对比路径：立即发 0x61，80ms 后 ACK（单次列表）。
func (s *Service) sendMailboxOpenListFirst(session *gameSession, result alignedcmd.Result) error {
	list, ack, other := splitMailboxOpenDelivery(result.UpperResponses)
	immediate := append(append([]alignedcmd.UpperResponse(nil), other...), list...)
	if len(immediate) > 0 {
		immediateResult := result
		immediateResult.UpperResponses = immediate
		if err := s.sendAlignedUpperResponses(session, immediateResult); err != nil {
			return err
		}
	}
	if len(ack) == 0 {
		return nil
	}
	identity, current := s.boundGameSessionCharacterSnapshot(session)
	if !current {
		s.logMailboxDeliverListFirst("fail")
		return nil
	}
	s.scheduleListFirstAck(identity, ack)
	return nil
}

// scheduleListFirstAck 在列表帧已同步发出后起 goroutine：80ms 后补发 op96 ACK。
func (s *Service) scheduleListFirstAck(identity boundGameSessionCharacter, ackFrames []alignedcmd.UpperResponse) {
	copied := append([]alignedcmd.UpperResponse(nil), ackFrames...)
	go func() {
		ctx := identity.session.ctx
		if ctx == nil {
			ctx = context.Background()
		}
		delivered, sendErr := deliverMailboxFramesAfterDelay(ctx, mailboxOpenAckDelay, copied, func(frame alignedcmd.UpperResponse) error {
			return s.sendMailboxFrameOnSession(identity, frame)
		})
		if delivered && sendErr == nil {
			s.logMailboxDeliverListFirst("ok")
			return
		}
		s.logMailboxDeliverListFirst("fail")
		if sendErr != nil {
			s.logWarn("dnfbridge mailbox list-first ack failed", "char_id", identity.character, "error", sendErr)
		}
	}()
}

// sendMailboxOpenAckFirst 是诊断变体 ackfirst：先 ACK，600ms 后再发列表帧（旧顺序）。
func (s *Service) sendMailboxOpenAckFirst(session *gameSession, result alignedcmd.Result) error {
	list, ack, other := splitMailboxOpenDelivery(result.UpperResponses)
	immediate := append(append([]alignedcmd.UpperResponse(nil), other...), ack...)
	if len(immediate) > 0 {
		immediateResult := result
		immediateResult.UpperResponses = immediate
		if err := s.sendAlignedUpperResponses(session, immediateResult); err != nil {
			return err
		}
	}
	if len(list) == 0 {
		return nil
	}
	identity, current := s.boundGameSessionCharacterSnapshot(session)
	if !current {
		s.logMailboxDeliverAckFirst("fail")
		return nil
	}
	s.scheduleAckFirstList(identity, list)
	return nil
}

// scheduleAckFirstList 在 ACK 已同步发出后起 goroutine：600ms 后发列表帧（旧顺序诊断）。
func (s *Service) scheduleAckFirstList(identity boundGameSessionCharacter, listFrames []alignedcmd.UpperResponse) {
	copied := append([]alignedcmd.UpperResponse(nil), listFrames...)
	go func() {
		ctx := identity.session.ctx
		if ctx == nil {
			ctx = context.Background()
		}
		delivered, sendErr := deliverMailboxFramesAfterDelay(ctx, mailboxOpenListDelay, copied, func(frame alignedcmd.UpperResponse) error {
			return s.sendMailboxFrameOnSession(identity, frame)
		})
		if delivered && sendErr == nil {
			s.logMailboxDeliverAckFirst("ok")
			return
		}
		s.logMailboxDeliverAckFirst("fail")
		if sendErr != nil {
			s.logWarn("dnfbridge mailbox ackfirst list failed", "char_id", identity.character, "error", sendErr)
		}
	}()
}

func okState(ok bool) string {
	if ok {
		return "ok"
	}
	return "fail"
}

// logMailboxDeliverListAckList 记录默认 list→ACK→list 三条投递的结果。
func (s *Service) logMailboxDeliverListAckList(list1, ack, list2 string) {
	s.logInfo("mailbox-deliver-list-ack-list",
		"list1", list1,
		"ack", ack,
		"list2", list2,
		"ack_delayed_ms", mailboxOpenAckDelayMS,
		"list2_delayed_ms", mailboxOpenList2DelayMS)
}

// logMailboxDeliverListFirst 记录 preopen 对比路径（单次列表 → ACK）的投递结果。
func (s *Service) logMailboxDeliverListFirst(state string) {
	s.logInfo("mailbox-deliver-list-first",
		"list_sent", state,
		"ack_delayed_ms", mailboxOpenAckDelayMS)
}

// logMailboxDeliverAckFirst 记录诊断变体 ackfirst 的投递结果。
func (s *Service) logMailboxDeliverAckFirst(state string) {
	s.logInfo("mailbox-deliver-ackfirst",
		"sent", state,
		"list_delayed_ms", mailboxOpenListDelayMS)
}
