package dnfbridge

import (
	"os"
	"strconv"
	"strings"
	"time"

	"longheng.io/server/internal/modules/dnf/dnfenum"
)

func guildGameplayModule() gameplayModuleDefinition {
	handlers := map[uint16]func(*Service, *gameSession, []byte) error{
		currentGuildMemberProfileOpcode:                     (*Service).handleCurrentGuildMemberProfile,
		currentGuildMemberRankingOpcode:                     (*Service).handleCurrentGuildMemberRanking,
		currentGuildRankingBoardOpcode:                      (*Service).handleCurrentGuildRankingBoard,
		currentGuildRankingOpcode:                           (*Service).handleCurrentGuildRanking,
		currentGuildHongbaoListOpcode:                       (*Service).handleCurrentGuildHongbaoList,
		currentGuildHongbaoPointsOpcode:                     (*Service).handleCurrentGuildHongbaoPoints,
		currentGuildHongbaoHistoryOpcode:                    (*Service).handleCurrentGuildHongbaoHistory,
		currentGuildMarkOpcode:                              (*Service).handleCurrentGuildMark,
		currentGuildAuraOpcode:                              (*Service).handleCurrentGuildAura,
		currentGuildCargoOpcode:                             (*Service).handleCurrentGuildCargo,
		currentGuildCargoHistoryOpcode:                      (*Service).handleCurrentGuildCargoHistory,
		currentGuildInviteOpcode:                            (*Service).handleCurrentGuildInvitation,
		currentGuildInviteReplyOpcode:                       (*Service).handleCurrentGuildInvitationReply,
		uint16(dnfenum.CmdPacketSetSubGuildMaster):          (*Service).handleCurrentGuildMemberGrade,
		uint16(dnfenum.CmdPacketReqGuildSecede):             (*Service).handleCurrentGuildSecede,
		uint16(dnfenum.CmdPacketBreakGuild):                 (*Service).handleCurrentGuildDisband,
		uint16(dnfenum.CmdPacketChangeGuildGradeName):       (*Service).handleCurrentGuildGradeName,
		uint16(dnfenum.CmdPacketChangeGuildGrade):           (*Service).handleCurrentGuildGradePermissions,
		uint16(dnfenum.CmdPacketSetGuildRecommandChannel):   (*Service).handleCurrentGuildRecommendedChannel,
		uint16(dnfenum.CmdPacketModifyGuildPromoteMsg):      (*Service).handleCurrentGuildSettings,
		uint16(dnfenum.CmdPacketNotifyMessageToGuild):       (*Service).handleCurrentGuildNotice,
		uint16(dnfenum.CmdPacketWriteGuildMemberMemo):       (*Service).handleCurrentGuildMemberMemo,
		uint16(dnfenum.CmdPacketCheckJoinGuild):             (*Service).handleCurrentGuildJoinCheck,
		uint16(dnfenum.CmdPacketRequestJoinGuild):           (*Service).handleCurrentGuildApply,
		uint16(dnfenum.CmdPacketCancelJoinGuild):            (*Service).handleCurrentGuildCancelApply,
		uint16(dnfenum.CmdPacketGuildJoinList):              (*Service).handleCurrentGuildApplicationList,
		uint16(dnfenum.CmdPacketApproveJoinGuild):           (*Service).handleCurrentGuildApprove,
		uint16(dnfenum.CmdPacketDenyJoinGuild):              (*Service).handleCurrentGuildDeny,
		uint16(dnfenum.CmdPacketCallGuildCreateRight):       (*Service).handleCurrentGuildCreate,
		uint16(dnfenum.CmdPacketCheckGuildNameDouble):       (*Service).handleCurrentGuildNameCheck,
		uint16(dnfenum.CmdPacketCheckGuildCreatePromoteMsg): (*Service).handleCurrentGuildPromoterCheck,
		uint16(dnfenum.CmdPacketRequestGuildCreatePermit):   (*Service).handleCurrentGuildCreatePermit,
		uint16(dnfenum.CmdPacketReplyGuildCreatePermit):     (*Service).handleCurrentGuildCreatePermitReply,
		uint16(dnfenum.CmdPacketCancelGuildCreate):          (*Service).handleCurrentGuildCreateCancel,
		uint16(dnfenum.CmdPacketGuildInfo):                  (*Service).handleCurrentGuildInfo,
		uint16(dnfenum.CmdPacketReqGuildMileageHistory):     (*Service).handleCurrentGuildMileageHistory,
		currentGuildAccountIndexOpcode:                      (*Service).handleCurrentGuildAccountList,
		uint16(dnfenum.CmdPacketReqGuildInfoOfMyChars):      (*Service).handleCurrentGuildAccountList,
		currentGuildSearchOpcode:                            (*Service).handleCurrentGuildSearch,
		uint16(dnfenum.CmdPacketReqRecommendGuild):          (*Service).handleCurrentGuildRecommend,
		uint16(dnfenum.CmdPacketReqGuildSerchForJoin):       (*Service).handleCurrentGuildDetail,
		uint16(dnfenum.CmdPacketJoinGuildInfo):              (*Service).handleCurrentGuildApplicationNotice,
	}
	for _, op := range []dnfenum.CmdPacket{dnfenum.CmdPacketGuildMemerList, dnfenum.CmdPacketGuildMemerListNext, dnfenum.CmdPacketGuildAllMemberList, dnfenum.CmdPacketGuildAllMemberListNext} {
		op := uint16(op)
		handlers[op] = func(s *Service, session *gameSession, _ []byte) error {
			return s.handleCurrentGuildMemberListForOpcode(session, op)
		}
	}
	for _, op := range []uint16{currentGuildGradesOpcode, currentGuildGradesNextOpcode} {
		op := op
		handlers[op] = func(s *Service, session *gameSession, _ []byte) error { return s.handleCurrentGuildGrades(session, op) }
	}
	legacy := map[uint16]gameplayHandler{}
	upper := map[uint16]gameplayHandler{}
	for opcode, route := range handlers {
		opcode, route := opcode, route
		run := func(s *Service, session *gameSession, body []byte) error {
			// The selector asks for its empty roster before a character is bound.
			if session.selectedCharacterID == 0 && opcode == uint16(dnfenum.CmdPacketGuildAllMemberList) {
				return s.sendVendorGuildMemberListState(session, "guild_unselected")
			}
			// These display handlers validate the bound owner in the same read
			// snapshot as membership and member identities. Avoid a redundant
			// full character/asset read before that snapshot.
			switch opcode {
			case uint16(dnfenum.CmdPacketGuildMemerList), uint16(dnfenum.CmdPacketGuildMemerListNext),
				uint16(dnfenum.CmdPacketGuildAllMemberList), uint16(dnfenum.CmdPacketGuildAllMemberListNext):
				// 2026-12-01 现场修复：登录瞬间客户端会立刻请求公会名册（op140），
				// 服务端随即下发一帧 8~16 KB 的名册（msg 13）。官方 24.9 客户端此时
				// 世界对象还没建好，解析名册会走 DNF.exe+0x1EC2562 的空指针路径 →
				// 0xC0000005（服务端表现 socket_write 只写一半就阻塞）。
				// 处理：名册回包先让出一个短窗口，等客户端完成进城初始化再发。
				// 需要恢复旧时序时设 DNFBRIDGE_GUILD_ROSTER_DELAY_MS=0。
				if d := guildRosterDelay(); d > 0 {
					s.logGameEvent(session, "game-guild-roster-delayed", "opcode", opcode, "delay_ms", d.Milliseconds())
					time.Sleep(d)
				}
				s.logGameEvent(session, "game-guild-request", "opcode", opcode, "body_len", len(body))
				return route(s, session, body)
			case currentGuildHongbaoListOpcode, currentGuildHongbaoPointsOpcode:
				s.logGameEvent(session, "game-guild-request", "opcode", opcode, "body_len", len(body))
				return route(s, session, body)
			}
			if _, err := s.currentGuildOwnedSelectedCharacter(session); err != nil {
				if opcode == currentGuildHongbaoListOpcode || opcode == currentGuildHongbaoPointsOpcode || opcode == currentGuildHongbaoHistoryOpcode {
					return s.sendCurrentGuildHongbaoFailure(session, opcode)
				}
				if opcode == currentGuildCargoOpcode || opcode == currentGuildCargoHistoryOpcode {
					return s.sendGameUpperFailure(session, opcode, 8)
				}
				if opcode == uint16(dnfenum.CmdPacketSetSubGuildMaster) {
					return s.sendGameUpperFailure(session, opcode, 3)
				}
				if opcode == uint16(dnfenum.CmdPacketNotifyMessageToGuild) || opcode == uint16(dnfenum.CmdPacketWriteGuildMemberMemo) || opcode == uint16(dnfenum.CmdPacketModifyGuildPromoteMsg) {
					return s.sendGameUpperFailure(session, opcode, 34)
				}
				return s.rejectCurrentGuildRequest(session, opcode, body)
			}
			s.logGameEvent(session, "game-guild-request", "opcode", opcode, "body_len", len(body))
			return route(s, session, body)
		}
		legacy[opcode] = func(s *Service, session *gameSession, request gameplayRequest) error {
			return run(s, session, request.Body)
		}
		upper[opcode] = defaultClassGameplayHandler("game-guild-class-rejected", "command_class_mismatch", run)
	}
	upper[currentGuildPurchaseOpcode] = (*Service).handleCurrentGuildPurchase
	upper[currentGuildGuardianOpcode] = (*Service).handleCurrentGuildGuardian
	upper[currentGuildMerchantUpgradeOpcode] = (*Service).handleCurrentGuildMerchantUpgrade
	legacy[currentGuildMerchantUpgradeOpcode] = (*Service).handleCurrentGuildMerchantUpgrade
	upper[currentGuildMerchantPurchaseOpcode] = (*Service).handleCurrentGuildMerchantPurchase
	legacy[currentGuildMerchantPurchaseOpcode] = (*Service).handleCurrentGuildMerchantPurchase
	upper[currentGuildPlacementOpcode] = (*Service).handleCurrentGuildPlacement
	legacy[currentGuildPlacementOpcode] = (*Service).handleCurrentGuildPlacement
	for _, opcode := range []uint16{currentGuildPlacementRemoveOpcode, currentGuildPlacementMoveOpcode} {
		upper[opcode] = (*Service).handleCurrentGuildPlacementChange
		legacy[opcode] = (*Service).handleCurrentGuildPlacementChange
	}
	upper[currentGuildHongbaoIssueOpcode] = (*Service).handleCurrentGuildHongbaoIssue
	legacy[currentGuildHongbaoIssueOpcode] = (*Service).handleCurrentGuildHongbaoIssue
	upper[currentGuildHongbaoClaimOpcode] = (*Service).handleCurrentGuildHongbaoClaim
	legacy[currentGuildHongbaoClaimOpcode] = (*Service).handleCurrentGuildHongbaoClaim
	legacy[currentGuildGuardianOpcode] = (*Service).handleCurrentGuildGuardian
	for _, op := range []uint16{247, 248, 249} {
		upper[op] = (*Service).handleCurrentGuildCargoTransfer
		legacy[op] = (*Service).handleCurrentGuildCargoTransfer
	}
	legacy[currentGuildPurchaseOpcode] = (*Service).handleCurrentGuildPurchase
	upper[currentGuildContractOpcode] = (*Service).handleCurrentGuildContract
	legacy[currentGuildContractOpcode] = (*Service).handleCurrentGuildContract
	upper[currentGuildRefreshOpcode] = (*Service).handleCurrentGuildRefresh
	legacy[currentGuildRefreshOpcode] = (*Service).handleCurrentGuildRefresh
	// Legacy 1345 also owns the login scene-ready boundary; it must remain
	// in handleGameCommandRequest instead of being intercepted here.
	upper[uint16(dnfenum.CmdPacketAgitWarInfo)] = (*Service).handleCurrentGuildWarMissionQuery
	return gameplayModuleDefinition{Name: "guild", LegacyHandlers: legacy, UpperHandlers: upper}
}

// guildRosterDelay 返回公会名册回包前的让出时间（默认 900ms，环境变量可覆盖为 0）。
func guildRosterDelay() time.Duration {
	if v := strings.TrimSpace(os.Getenv("DNFBRIDGE_GUILD_ROSTER_DELAY_MS")); v != "" {
		if n, err := strconv.Atoi(v); err == nil {
			if n <= 0 {
				return 0
			}
			if n > 5000 {
				n = 5000
			}
			return time.Duration(n) * time.Millisecond
		}
	}
	return 900 * time.Millisecond
}
