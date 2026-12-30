package dnfbridge

import (
	"fmt"
	"strings"

	"longheng.io/server/internal/modules/dnf/alignedcmd"
	"longheng.io/server/internal/modules/dnf/dnfenum"
	"longheng.io/server/internal/modules/dnf/party"
)

// 本文件移植「参考服务端（台服顺序）队伍修复要点」里**只涉及顺序/条件**的部分。
// 逐条对应关系见交付 README；这里只实现四件事：
//
//  1. 建队/接受邀请/加入队伍的统一回包顺序：
//     先提交成员关系 → 全员 op153（0x0099 实时表）→ 接受通知 op8（0x0008）→
//     全员 op11（0x000b 端点）→ 队伍名单 op9（0x0009）。
//     入队失败时不再提前发 op8；被邀请方不再额外重复一轮名单。
//  2. 委任队长/队长离开后的**独立 host 通知 op26（0x001A，U8 队长槽位）**必须先于名单。
//  3. op12（SET_PARTY_INFO）提交后**只刷新名单**（op153+op9），不再重放 op11 端点握手。
//  4. 名单完整性：权威成员暂时取不到时**整份名单不发**，而不是发一份少了成员的名单。
//
// 一键回退（写入环境变量即回到改动前行为）：
//
//	DNFBRIDGE_PARTY_JOIN_ORDER=legacy          # 入队回包顺序/额外名单回到旧行为
//	DNFBRIDGE_PARTY_HOST_NOTICE=legacy         # 不发 op26
//	DNFBRIDGE_PARTY_SET_INFO_ROSTER_ONLY=legacy # op12 仍重放 op11
//	DNFBRIDGE_PARTY_ROSTER_COMPLETENESS=legacy # 名单取不到成员时按旧行为裁剪
const (
	partyJoinOrderEnv          = "DNFBRIDGE_PARTY_JOIN_ORDER"
	partyHostNoticeEnv         = "DNFBRIDGE_PARTY_HOST_NOTICE"
	partySetInfoRosterOnlyEnv  = "DNFBRIDGE_PARTY_SET_INFO_ROSTER_ONLY"
	partyRosterCompletenessEnv = "DNFBRIDGE_PARTY_ROSTER_COMPLETENESS"
)

const (
	partyJoinOrderValueTw     = "tw"
	partyJoinOrderValueLegacy = "legacy"

	partySwitchValueOn     = "on"
	partySwitchValueLegacy = "legacy"

	partyRosterCompletenessValueFailClosed = "fail_closed"
	partyRosterCompletenessValueLegacy     = "legacy"
)

// partyJoinOrderMode 是 DNFBRIDGE_PARTY_JOIN_ORDER 的归一化取值。
type partyJoinOrderMode int

const (
	// partyJoinOrderTw 是默认档：台服顺序（op153 → op8 → op11 → op9，分轮下发）。
	partyJoinOrderTw partyJoinOrderMode = iota
	// partyJoinOrderLegacy 是改动前行为（逐收件人 op11/op153/op9 + 提前 op8 + 补发名单）。
	partyJoinOrderLegacy
)

func (mode partyJoinOrderMode) String() string {
	if mode == partyJoinOrderLegacy {
		return partyJoinOrderValueLegacy
	}
	return partyJoinOrderValueTw
}

func (mode partyJoinOrderMode) rounds() bool { return mode != partyJoinOrderLegacy }

// readPartyJoinOrderMode 解析 DNFBRIDGE_PARTY_JOIN_ORDER；空/非法值 = tw（默认修复生效）。
func readPartyJoinOrderMode(value string) partyJoinOrderMode {
	if strings.EqualFold(strings.TrimSpace(value), partyJoinOrderValueLegacy) {
		return partyJoinOrderLegacy
	}
	return partyJoinOrderTw
}

func (s *Service) partyJoinOrderMode() partyJoinOrderMode {
	if s == nil {
		return partyJoinOrderTw
	}
	return s.options.partyJoinOrder
}

// partySwitchMode 是"默认开启、写 legacy/off 关闭"的小开关。
type partySwitchMode int

const (
	partySwitchOn partySwitchMode = iota
	partySwitchLegacy
)

func (mode partySwitchMode) String() string {
	if mode == partySwitchLegacy {
		return partySwitchValueLegacy
	}
	return partySwitchValueOn
}

func (mode partySwitchMode) enabled() bool { return mode != partySwitchLegacy }

func readPartySwitchMode(value string) partySwitchMode {
	switch strings.ToLower(strings.TrimSpace(value)) {
	case "legacy", "off", "false", "0":
		return partySwitchLegacy
	default:
		return partySwitchOn
	}
}

func (s *Service) partyHostNoticeMode() partySwitchMode {
	if s == nil {
		return partySwitchOn
	}
	return s.options.partyHostNotice
}

func (s *Service) partySetInfoRosterOnlyMode() partySwitchMode {
	if s == nil {
		return partySwitchOn
	}
	return s.options.partySetInfoRosterOnly
}

// partyRosterCompletenessMode 是 DNFBRIDGE_PARTY_ROSTER_COMPLETENESS 的归一化取值。
type partyRosterCompletenessMode int

const (
	// partyRosterCompletenessFailClosed 是默认档：成员取不到就整份名单不发。
	partyRosterCompletenessFailClosed partyRosterCompletenessMode = iota
	// partyRosterCompletenessLegacy 是改动前行为（裁剪掉取不到的成员）。
	partyRosterCompletenessLegacy
)

func (mode partyRosterCompletenessMode) String() string {
	if mode == partyRosterCompletenessLegacy {
		return partyRosterCompletenessValueLegacy
	}
	return partyRosterCompletenessValueFailClosed
}

func readPartyRosterCompletenessMode(value string) partyRosterCompletenessMode {
	if strings.EqualFold(strings.TrimSpace(value), partyRosterCompletenessValueLegacy) {
		return partyRosterCompletenessLegacy
	}
	return partyRosterCompletenessFailClosed
}

func (s *Service) partyRosterCompletenessMode() partyRosterCompletenessMode {
	if s == nil {
		return partyRosterCompletenessFailClosed
	}
	return s.options.partyRosterCompleteness
}

// runtimePartyLeaderSlot 给出权威名单里队长所在的**固定槽位**（不是行号）。
// 队长不在名单里时返回 0：调用方必须先确认名单完整，不能拿"第一行"冒充队长。
func runtimePartyLeaderSlot(state alignedcmd.PartyState) byte {
	if state.UserID == 0 {
		return 0
	}
	for _, member := range runtimePartyMembers(state) {
		if member.UserID == state.UserID {
			return member.Slot
		}
	}
	return 0
}

// sendRuntimePartyHostSlotNotice 发送独立 host 通知 op26（class0/0x001A，正文 U8 队长槽位）。
//
// 参考服务端把"谁是队长"从 op9 名单尾字节里**独立**出来：先发 op26 让客户端切 host，
// 再发名单。字节形状：u8 leader slot（见对端文档 N26）。
func (s *Service) sendRuntimePartyHostSlotNotice(
	receiver *gameSession,
	state alignedcmd.PartyState,
	expected *alignedcmd.PartyState,
	source string,
) (bool, error) {
	if s == nil || receiver == nil || !s.partyHostNoticeMode().enabled() {
		return false, nil
	}
	if state.PartyID <= 0 || state.UserID == 0 || len(runtimePartyMembers(state)) == 0 {
		return false, nil
	}
	leaderSlot := runtimePartyLeaderSlot(state)
	body := party.BuildChangePartyHostNotice(leaderSlot)
	s.logGameEvent(receiver, "game-runtime-party-host-notice-send",
		"conn_id", receiver.connID,
		"char_id", receiver.selectedCharacterID,
		"party_id", state.PartyID,
		"leader_char_id", state.UserID,
		"leader_slot", leaderSlot,
		"msg_id", 0x001A,
		"classification", 0,
		"body_len", len(body),
		"source", source,
		"ordering", "host_notice_before_roster")
	return s.sendRetiredPartyPacket(receiver, 0x001A, body, expected, nil, false)
}

// sendRuntimePartyHostNoticeToMembers 在一次已提交的 host 变化之后，给**存续成员**逐个发 op26。
//
// 只在队长真的换人时调用（previousLeader 为新旧不同）；普通队员离开不会再发 op26。
func (s *Service) sendRuntimePartyHostNoticeToMembers(
	state alignedcmd.PartyState,
	previousLeader uint16,
	source string,
) error {
	if s == nil || !s.partyHostNoticeMode().enabled() {
		return nil
	}
	if state.PartyID <= 0 || state.UserID == 0 || previousLeader == 0 || previousLeader == state.UserID {
		return nil
	}
	for _, member := range runtimePartyMembers(state) {
		identity, online := s.onlineGameSessionCharacterSnapshot(member.UserID)
		if !online || identity.session == nil {
			continue
		}
		memberState := state
		if _, err := s.sendRuntimePartyHostSlotNotice(identity.session, memberState, &memberState, source); err != nil {
			s.logGameEvent(identity.session, "game-runtime-party-host-notice-failed",
				"party_id", state.PartyID,
				"receiver_char_id", member.UserID,
				"leader_char_id", state.UserID,
				"error", err,
				"source", source)
		}
	}
	return nil
}

// queueDetachedPartyHostNotice 是"返回选角/断线"路径上的异步宿主通知：每个存续成员进
// **自己的**事件队列，先于同一成员的名单任务入队，因此同一连接上 op26 一定先到。
//
// 队列任务在真正执行时再次核对角色代际与当前名单（过期任务直接丢弃），
// 所以即使第一条通知因为队列满被丢掉，后一条有效名单任务仍会携带最新的队长槽位。
func (s *Service) queueDetachedPartyHostNotice(
	previousLeader uint16,
	next alignedcmd.PartyState,
	source string,
) {
	if s == nil || !s.partyHostNoticeMode().enabled() {
		return
	}
	if next.PartyID <= 0 || next.UserID == 0 || previousLeader == 0 || previousLeader == next.UserID {
		return
	}
	for _, member := range runtimePartyMembers(next) {
		identity, online := s.onlineGameSessionCharacterSnapshot(member.UserID)
		if !online || identity.session == nil {
			continue
		}
		expected := next
		if err := s.queueDetachedPartyProjection(identity, expected, func() error {
			_, err := s.sendRuntimePartyHostSlotNotice(identity.session, expected, &expected, source)
			return err
		}); err != nil {
			s.logGameEvent(identity.session, "game-runtime-party-host-notice-deferred",
				"party_id", next.PartyID,
				"leader_char_id", next.UserID,
				"error", err,
				"source", source)
		}
	}
}

// sendManagedRuntimePartyJoinSnapshotsTw 是"建队/接受邀请/加入队伍"的台服回包顺序：
//
//	轮 1：全员 op153（实时表，按收件人自己的权威名单）
//	轮 2：接受通知 op8（只给邀请方；成员关系**已提交**）
//	轮 3：全员 op11（端点表）
//	轮 4：每人自己的 op9 名单（+ 同区域队友 op9 投影）
//
// acceptNotice 为 nil 时跳过轮 2（直接加入 op705 没有 op8）。
// 返回值只反映 initiator 那条连接的写错误，其余成员失败只记日志：
// 成员关系已提交，单个队友写失败不能把这次加入变成失败。
func (s *Service) sendManagedRuntimePartyJoinSnapshotsTw(
	initiator *gameSession,
	state alignedcmd.PartyState,
	acceptNotice func() error,
	source string,
) error {
	if s == nil || state.PartyID <= 0 || state.PartyID >= int(^uint16(0)) {
		return nil
	}
	manager := s.runtimePartyManagerForService()
	snapshot, found := manager.SnapshotByID(uint16(state.PartyID))
	if !found {
		return fmt.Errorf("runtime party %d is no longer current", state.PartyID)
	}
	order := s.partyFormationOrder()
	type joinReceiver struct {
		identity boundGameSessionCharacter
	}
	receivers := make([]joinReceiver, 0, len(snapshot.Members))
	for _, member := range snapshot.Members {
		identity, online := s.onlineGameSessionCharacterSnapshot(member.UserID)
		if !online || identity.session == nil || identity.generation != member.SessionGeneration {
			continue
		}
		receivers = append(receivers, joinReceiver{identity: identity})
	}
	if len(receivers) == 0 {
		return nil
	}
	report := func(identity boundGameSessionCharacter, stage string, err error) {
		if err == nil {
			return
		}
		if initiator != nil && identity.session == initiator {
			return
		}
		s.logGameEvent(identity.session, "game-party-join-round-peer-failed",
			"party_id", snapshot.ID,
			"receiver_char_id", identity.character,
			"leader_char_id", snapshot.Leader,
			"stage", stage,
			"error", err,
			"source", source)
	}
	// 轮 1：全员实时表 op153（必须先于 op8/op11/op9）。
	for _, receiver := range receivers {
		memberState := snapshot.StateFor(receiver.identity.character)
		if err := s.sendRuntimePartyRealtimeInfoLocal(receiver.identity.session, memberState); err != nil {
			report(receiver.identity, "op153_realtime_info", err)
			if initiator != nil && receiver.identity.session == initiator {
				return err
			}
		}
	}
	// 轮 2：接受通知 op8。放在成员关系提交之后：入队失败时这条通知根本不会出现。
	if acceptNotice != nil {
		if err := acceptNotice(); err != nil {
			return err
		}
	}
	// 轮 3：全员端点表 op11。
	for _, receiver := range receivers {
		memberState := snapshot.StateFor(receiver.identity.character)
		if _, err := s.sendRuntimePartyPeerEndpointInfo(receiver.identity.session, memberState, order); err != nil {
			report(receiver.identity, "op11_peer_endpoints", err)
			if initiator != nil && receiver.identity.session == initiator {
				return err
			}
		}
	}
	// 轮 4：每人自己的权威名单 op9 + 同区域队友那条 op9 投影。
	batch := newPartyFrameCharacterBatch(s)
	for _, receiver := range receivers {
		memberState := snapshot.StateFor(receiver.identity.character)
		sent, err := s.sendCurrentPartyActorFrameProjection(
			receiver.identity.session,
			receiver.identity.session,
			memberState,
			order.phase2Source(),
			batch,
		)
		if err != nil {
			report(receiver.identity, "op9_roster", err)
			if initiator != nil && receiver.identity.session == initiator {
				return err
			}
			continue
		}
		if !sent {
			continue
		}
		if err := s.broadcastCurrentPartyActorProjection(receiver.identity.session, memberState, order.areaPeerSource()); err != nil {
			report(receiver.identity, "op9_area_peer", err)
		}
	}
	// M1 兼容：op9 之后再补一次 op11（默认 off，不影响默认包序）。
	if s.partyPeerEndpointsAfterRoster().repeats() {
		for _, receiver := range receivers {
			memberState := snapshot.StateFor(receiver.identity.character)
			if err := s.sendRuntimePartyPeerEndpointsAfterRoster(
				receiver.identity.session,
				memberState,
				nil,
				s.partyPeerEndpointsAfterRoster(),
			); err != nil {
				report(receiver.identity, "op11_after_roster", err)
			}
		}
	}
	s.sendDungeonPartyFrameRoster(state, "runtime_party_snapshot_dungeon_roster")
	s.sendCurrentPartyCrossSceneProfiles(snapshot)
	return nil
}

// currentClientPartyCommandOpcodeName 仅用于日志：把 S2C 数字包号写成可读名。
// （S2C 与 C2S 共用同一张 cmdpacket 表的名字，这里只取名字、不改变路由。）
func currentClientPartyCommandOpcodeName(msgID uint16) string {
	return dnfenum.CmdPacketName(msgID)
}
