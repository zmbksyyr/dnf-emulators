package dnfbridge

import (
	"longheng.io/server/internal/modules/dnf/dnfenum"
	"longheng.io/server/internal/modules/dnf/raid"
)

// C2S op667 ENUM_CMDPACKET_SET_RAID_WAITING（攻坚等待状态）是 official-24.9
// 客户端的真实请求，但本树此前只在 internal/modules/dnf/raid/handler.go 里登记为
// pending（ResponseAllowed=false），客户端发 667 后服务端一个字节都不回，等待室
// 流程悬停。
//
// 客户端证据（DNF.exe，ImageBase 0x400000，与 official-24.9 服务端配套）：
//   - S2C 667 处理器注册点是 0x1FBA12B-0x1FBA137（push 0; push 0x1FB5630;
//     push 0x29B; call 0x25242a0），处理器本体 0x1FB5630。
//   - 0x1FB5630 只消费 class1 外层的公共成功字节：成功字节非 0 时直接返回（无正文
//     读取）；成功字节为 0 时用第二个参数（错误码）选本地化失败文案，0x12/0x13
//     两个码分别取 string id 0xBFB8/0xBFB9。也就是说 **成功 ACK 的正文就是 {1}**，
//     不存在需要回填的业务字段。
//   - 因此"等待状态"的可见投影只能由 0x24F(NOTI591) 下发：mode=2 是对象级
//     元数据刷新（u32 raid_key,u32 mode,metadata object），mode=3 是名册刷新
//     （u32 raid_key,u32 mode,u8 count,member...）。本文件在 ACK 之后立刻补发
//     这两层投影，把此前"没人回包"的等待室流程接回既有 raid owner。
//
// 无攻坚队归属时不再静默：回 class1 失败包（错误码沿用 raid 族通用 3），并用
// 具名事件记录原因，下一次现场日志即可判读。
func (s *Service) handleCurrentRaidSetWaiting(session *gameSession, typ uint16, body []byte) error {
	req, err := raid.DecodeSetWaitingRequest(body)
	if err != nil {
		s.logGameEvent(session, "game-current-raid-waiting-rejected", "type", typ, "reason", "request_decode_rejected", "body_len", len(body))
		return s.sendRaidCommandFailure(session, typ)
	}
	if s == nil || session == nil || !s.currentRaidSessionAuthorized(session) {
		s.logGameEvent(session, "game-current-raid-waiting-rejected", "type", typ, "reason", "authentication_rejected")
		return s.sendRaidCommandFailure(session, typ)
	}
	route, routeSupported := currentRaidRouteForChannel(int(session.channel.Type))
	identity, bound := s.currentRaidLocalIdentity(session)
	// Route 只是客户端上报的当前团本族（0=安徒恩/1=卢克/2=超时空）。它与服务端
	// 频道推导不一致时仍然回包（否则客户端同样悬停），但用 flag/route 具名记录，
	// 便于现场确认 667 的 route 与频道族是否一一对应。
	routeMismatch := !routeSupported || req.RouteRaidType != route

	s.raidMu.Lock()
	state := s.runtimeRaidByMemberLocked(selectedCharacterID(session))
	if !bound || state == nil {
		s.raidMu.Unlock()
		s.logGameEvent(session, "game-current-raid-waiting-rejected", "type", typ,
			"reason", "no_raid_membership", "flag", req.Flag, "route", req.RouteRaidType,
			"route_supported", routeSupported, "route_mismatch", routeMismatch, "bound", bound)
		return s.sendRaidCommandFailure(session, typ)
	}
	// 等待标记按成员落在 raid owner 上。语义（flag=1 等待 / flag=0 取消等待）
	// 来自客户端动作，本层只保存事实；0x24F mode2/mode3 的成员字段没有可证明的
	// waiting 位，因此不臆造线上字节，只在日志里记录。
	memberWaiting := false
	for i := range state.Members {
		if state.Members[i].CharID == identity.character {
			state.Members[i].Waiting = req.Flag != 0
			memberWaiting = state.Members[i].Waiting
			if !routeMismatch {
				s.noteRaidApplicationWaitingLocked(state, identity, memberWaiting)
			}
			break
		}
	}
	snapshot := cloneRuntimeRaidState(*state)
	raidKey := snapshot.RaidKey
	s.raidMu.Unlock()

	// ACK 必须排在 0x24F 之前：客户端先结束"设置等待"本地流程，再用对象/名册刷新
	// 更新等待室。成功 ACK 的形状见文件头注释（正文 {1}）。
	if err := s.sendGameUpperRawClassCodec(session, typ, []byte{1}, 1, true); err != nil {
		return err
	}
	s.logGameEvent(session, "game-current-raid-waiting-set",
		"type", typ, "raid_key", raidKey, "char_id", identity.character,
		"flag", req.Flag, "route", req.RouteRaidType, "waiting", memberWaiting,
		"route_supported", routeSupported, "route_mismatch", routeMismatch,
		"member_count", len(snapshot.Members),
		"notice", "0x24F mode2 metadata then mode3 roster after class1/667 ack")
	if err := s.sendRuntimeRaidMetadata(session, snapshot, 2); err != nil {
		s.logGameEvent(session, "game-current-raid-waiting-notice-failed", "type", typ, "raid_key", raidKey, "stage", "mode2", "error", err)
		return err
	}
	if err := s.broadcastRuntimeRaidRefresh(snapshot); err != nil {
		s.logGameEvent(session, "game-current-raid-waiting-notice-failed", "type", typ, "raid_key", raidKey, "stage", "mode3", "error", err)
		return err
	}
	return nil
}

// currentRaidWaitingCommandKnown 报告 typ 是否属于 667 攻坚等待状态族。
// 放在 raid 命令族的已知命令闸门里：未鉴权的 667 也必须明确失败，不能再掉进
// aligned 模块层的 pending 静默桶。
func currentRaidWaitingCommandKnown(typ uint16) bool {
	return dnfenum.CmdPacket(typ) == dnfenum.CmdPacketSetRaidWaiting
}
