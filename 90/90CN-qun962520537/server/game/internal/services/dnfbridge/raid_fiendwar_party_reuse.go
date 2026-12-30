package dnfbridge

import (
	"sort"
	"strings"

	"longheng.io/server/internal/modules/dnf/alignedcmd"
)

// 超时空遭遇战「临时队伍复用」—— DNFBRIDGE_FIENDWAR_PARTY_REUSE
//
// # 现场症状（2026-11-27 23:0x，用户口径）
//
// 「每一次团本更新推进进度的时候，所有人都会弹出队友的面板，就像重新组队的时候弹出来的一样。」
//
// # 机制（代码 + 线上日志双向对上）
//
// `raid_fiendwar_encounter.go` 每确认一次遭遇战都会：
//  1. `replaceManagedRuntimeParty(...)` —— 管理器**分配一个全新的队号**建一支临时队伍
//     （函数注释写明 "intentionally does not reuse the caller's synthetic PartyID"）；
//  2. `sendManagedRuntimePartySnapshots(managed)` —— 给每个成员发**完整组队三包**
//     （op11 barrier → op153 → op9，见 `party_formation_order`）。
//
// 客户端把"新队号 + 完整 formation"一律解释成**重新组队**：队伍窗口/队友面板重新弹出，
// 并且会重建对端 UDP 连接（于是又出现"连接中/连接失败"）。
//
// 线上日志证据（正式服 23:09–23:16）：
//
//	party_id 8 → 9 → 10 → 11 → … → 22，十五分钟内递增 14 次；
//	每次都是 `party_snapshot_before_roster`，且 member_count 多为 1~2。
//
// # 本开关
//
// `on`：当**成员集合与队长完全没变**时，复用当前这支临时队伍——
// 不换队号、不发 op11 barrier，只发 op153 + op9 名单刷新（`sendRuntimePartyRosterRefresh`）。
// 只有成员真的进出时才走原来的"重建 + 完整 formation"路径。
//
// 默认 `legacy` = 现行为，一个字节都不改（可一键回退）。
const fiendWarPartyReuseEnv = "DNFBRIDGE_FIENDWAR_PARTY_REUSE"

// fiendWarPartyReuseMode 是 DNFBRIDGE_FIENDWAR_PARTY_REUSE 的归一化取值（零值 = 现行为）。
type fiendWarPartyReuseMode int

const (
	// fiendWarPartyReuseLegacy 是默认档：每次遭遇战都新建队号并重发完整 formation。
	fiendWarPartyReuseLegacy fiendWarPartyReuseMode = iota
	// fiendWarPartyReuseOn 是修复档：成员/队长不变时复用当前临时队伍，只刷名单。
	fiendWarPartyReuseOn
)

func (mode fiendWarPartyReuseMode) String() string {
	if mode == fiendWarPartyReuseOn {
		return "on"
	}
	return "legacy"
}

func (mode fiendWarPartyReuseMode) enabled() bool { return mode == fiendWarPartyReuseOn }

// readFiendWarPartyReuseMode 只认显式打开；其余（含 legacy/空/拼错）一律回到现行为。
func readFiendWarPartyReuseMode(value string) fiendWarPartyReuseMode {
	switch strings.ToLower(strings.TrimSpace(value)) {
	case "on", "1", "true", "yes", "y", "enable", "enabled":
		return fiendWarPartyReuseOn
	default:
		return fiendWarPartyReuseLegacy
	}
}

func (s *Service) fiendWarPartyReuseValue() fiendWarPartyReuseMode {
	if s == nil {
		return fiendWarPartyReuseLegacy
	}
	return s.options.fiendWarPartyReuse
}

// usableCurrentFiendWarParty 找"队长与成员集合都和本次 roster 完全一致"的现存临时队伍。
//
// 判据刻意从严（宁可不复用，也不要复用到错的队伍）：
//   - 队伍必须存在且队号合法；
//   - 队长（roster[0].CharID，与 runtimeRaidGroupPartyState 的取法一致）必须是该队队长；
//   - 成员数相同，且按角色 id 排序后逐项相等。
func (s *Service) usableCurrentFiendWarParty(roster []runtimeRaidMemberState) (alignedcmd.PartyState, bool) {
	if s == nil || len(roster) == 0 || len(roster) > runtimeRaidGroupSize {
		return alignedcmd.PartyState{}, false
	}
	leaderID := roster[0].CharID
	if leaderID == 0 {
		return alignedcmd.PartyState{}, false
	}
	manager := s.runtimePartyManagerForService()
	if manager == nil {
		return alignedcmd.PartyState{}, false
	}
	snapshot, found := manager.SnapshotByUser(leaderID, 0)
	if !found || snapshot.ID == 0 || snapshot.Leader != leaderID {
		return alignedcmd.PartyState{}, false
	}
	if len(snapshot.Members) != len(roster) {
		return alignedcmd.PartyState{}, false
	}
	want := make([]int, 0, len(roster))
	for _, member := range roster {
		if member.CharID == 0 {
			return alignedcmd.PartyState{}, false
		}
		want = append(want, int(member.CharID))
	}
	got := make([]int, 0, len(snapshot.Members))
	for _, member := range snapshot.Members {
		got = append(got, int(member.UserID))
	}
	sort.Ints(want)
	sort.Ints(got)
	for i := range want {
		if want[i] != got[i] {
			return alignedcmd.PartyState{}, false
		}
	}
	return snapshot.StateFor(leaderID), true
}

// refreshCurrentFiendWarPartyRoster 复用档的发送：只发 op153 + op9（名单刷新），
// **不发 op11 barrier**，避免客户端把临时队伍当成"重新组队"。
func (s *Service) refreshCurrentFiendWarPartyRoster(state alignedcmd.PartyState) error {
	var firstErr error
	for _, member := range runtimePartyMembers(state) {
		identity, online := s.onlineGameSessionCharacterSnapshot(member.UserID)
		if !online {
			continue
		}
		if err := s.sendRuntimePartyRosterRefresh(identity.session, state, "fiendwar_party_reuse"); err != nil {
			s.logGameEvent(identity.session, "game-party-roster-refresh-peer-failed",
				"source", "fiendwar_party_reuse",
				"party_id", state.PartyID,
				"receiver_char_id", member.UserID,
				"error", err)
			if firstErr == nil {
				firstErr = err
			}
		}
	}
	return firstErr
}
