package dnfbridge

import "longheng.io/server/internal/modules/dnf/party"

// 选角绑定后的"残留队伍"自愈（2026-12-14）。
//
// 角色选角进城后，服务端可能持续推送失败
// （admin wallet/message notification deferred 每分钟重试），客户端黑屏卡住。
// 原因方向：运行时队伍管理器仍持有该角色，但记录的 SessionGeneration 属于
// 已经消失的旧会话；新会话绑定后没有任何人把它摘掉，客户端拿到旧队伍状态就卡住。
//
// 规则：
//   - 只在该角色当前会话的代际与管理器记录不一致、且旧代际没有活会话时处理；
//   - 团本（有 raid 状态）保留掉线重连宽限，不在这里强拆；
//   - 清理复用现成的 repairManagedRuntimePartyLeave（按角色无条件离队），
//     广播/中继/投影行为与正常离队完全一致。

func (s *Service) selfHealStaleRuntimePartyMembership(session *gameSession) {
	if s == nil || session == nil {
		return
	}
	identity, current := s.boundGameSessionCharacterSnapshot(session)
	if !current || identity.character == 0 {
		return
	}
	manager := s.runtimePartyManagerForService()
	if manager == nil {
		return
	}
	snapshot, found := manager.SnapshotByUser(identity.character, 0)
	if !found {
		return
	}
	stale := false
	for _, member := range snapshot.Members {
		if member.UserID != identity.character {
			continue
		}
		if member.SessionGeneration == identity.generation {
			return
		}
		// 旧会话仍然活着：属于同角色双连接/交接，不要抢。
		if previous, online := s.onlineGameSession(identity.character); online && previous != nil && previous.characterGeneration == member.SessionGeneration {
			return
		}
		stale = true
		break
	}
	if !stale {
		return
	}
	s.raidMu.Lock()
	raid := s.runtimeRaidByMemberLocked(identity.character)
	s.raidMu.Unlock()
	if raid != nil {
		s.logInfo("dnfbridge login party self-heal",
			"char_id", identity.character, "generation", identity.generation,
			"party_id", snapshot.ID, "stale_generation", partyStaleGeneration(snapshot, identity.character),
			"action", "skipped", "reason", "raid_grace_kept")
		return
	}
	state, result, removed := s.repairManagedRuntimePartyLeave(identity)
	s.logInfo("dnfbridge login party self-heal",
		"char_id", identity.character, "generation", identity.generation,
		"party_id", snapshot.ID, "stale_generation", partyStaleGeneration(snapshot, identity.character),
		"action", "leave", "removed", removed, "reason", result.Reason,
		"remaining_members", len(state.Members))
}

func partyStaleGeneration(snapshot party.RuntimePartySnapshot, userID uint16) uint64 {
	for _, member := range snapshot.Members {
		if member.UserID == userID {
			return member.SessionGeneration
		}
	}
	return 0
}
