package dnfbridge

// 组队/攻坚队状态下禁用内辅「顺图」（2026-11-27）。
//
// 背景：内辅「顺图」走 /api/assist -> gmTeleport*，把**操作者自己**
// 直接送到相邻房间（跳过清怪/过图前置）。单人刷图这是纯加速；但玩家一旦处于
// 队伍（2 人及以上）或攻坚队（2 人及以上）中，顺图只搬动自己一个，会让队友
// 留在原房间、队伍房间槽位/演出与各端画面全部对不上，属于玩家侧"组队之后仍可
// 顺图"的越权体验。因此本档在顺图执行前做一次只读判定：组队/攻坚队 -> 拒绝并给
// 中文提示；单人（含"只有自己 1 人的队伍/单人攻坚"）保持原行为。
//
// 判定数据源（不新增轮询、不新开缓存）：
//   - 普通队伍：runtimePartyStateForSession —— 优先读中央 RuntimePartyManager 的
//     权威名单（副本内辅助 socket/替换 socket 的本地投影可能过期），管理器没有该
//     角色时才回退会话本地投影。成员数 = len(runtimePartyMembers(state))。
//   - 攻坚队：runtimeRaidForMember —— raidMu 内部的只读快照，成员数 = len(Members)。
//
// 开关/回滚：env DNFBRIDGE_ASSIST_SHUNTU_PARTY_BLOCK
//   - 缺省/on/1/true：启用"组队状态拒绝顺图"（默认）；
//   - off/0/false/no/disable：关闭本条规则，恢复旧行为（无需改代码，重启游戏服生效）。
//
// 只拦「顺图」，不影响同一 assist 通道的 pick / sss / disjoint / exclear；也不拦
// 客户端 op45 的正常过图（那是游戏原生玩法，不在本规则范围）。

import "strings"

const (
	// gmAssistShuntuPartyBlockEnv 是"组队状态禁用顺图"的运行时开关（默认开启）。
	gmAssistShuntuPartyBlockEnv = "DNFBRIDGE_ASSIST_SHUNTU_PARTY_BLOCK"
	// 拒绝原因：写进 game-shuntu-blocked 审计日志的 reason 字段。
	gmShuntuPartyBlockReasonParty = "party_active"
	gmShuntuPartyBlockReasonRaid  = "raid_active"
)

// gmAssistShuntuPartyBlockEnabled 报告"组队状态禁用顺图"规则当前是否生效。
// 显式的 off/0/false/no/disable 视为回滚开关；其余值（含缺省）一律生效。
func gmAssistShuntuPartyBlockEnabled() bool {
	switch strings.ToLower(strings.TrimSpace(envString(gmAssistShuntuPartyBlockEnv, ""))) {
	case "off", "0", "false", "no", "disable", "disabled":
		return false
	default:
		return true
	}
}

// gmShuntuGroupState 是顺图前置判定用的只读组队快照。
type gmShuntuGroupState struct {
	Blocked   bool
	Reason    string
	PartyID   int
	PartySize int
	RaidKey   uint32
	RaidSize  int
}

// gmShuntuGroupSnapshot 读取当前会话的普通队伍与攻坚队状态。
//
// 普通队伍只在成员数 > 1 时拒绝：只建了队（1 人）还没人加入时玩家仍是单人刷图，
// 行为与改动前一致。攻坚队同理只在成员数 > 1 时拒绝，单人攻坚保持可用
// （「单人时保持可用」口径）。
func (s *Service) gmShuntuGroupSnapshot(session *gameSession) gmShuntuGroupState {
	var group gmShuntuGroupState
	if s == nil || session == nil {
		return group
	}
	// 普通队伍：以中央 RuntimePartyManager 的权威名单为准。
	partyState := s.runtimePartyStateForSession(session)
	group.PartyID = partyState.PartyID
	group.PartySize = len(runtimePartyMembers(partyState))
	// 攻坚队：raidMu 内只读快照；攻坚队成员同时也会有一条普通队伍投影，
	// 先判攻坚队可以让提示/审计落在更准确的原因上。
	if charID := selectedCharacterID(session); charID != 0 {
		if raid, found := s.runtimeRaidForMember(charID); found {
			group.RaidKey = raid.RaidKey
			group.RaidSize = len(raid.Members)
			if group.RaidSize > 1 {
				group.Blocked = true
				group.Reason = gmShuntuPartyBlockReasonRaid
				return group
			}
		}
	}
	if group.PartySize > 1 {
		group.Blocked = true
		group.Reason = gmShuntuPartyBlockReasonParty
	}
	return group
}

// gmShuntuPartyGuard 是顺图执行前的最后一道闸门：返回 (回执, true) 表示已拒绝，
// ("", false) 表示放行。拒绝时写 `game-shuntu-blocked`（reason=party_active/raid_active）
// 审计日志，并回中文提示（内辅端按「无法使用顺图」显示面板提示）。
func (s *Service) gmShuntuPartyGuard(session *gameSession) (string, bool) {
	if session == nil || !gmAssistShuntuPartyBlockEnabled() {
		return "", false
	}
	group := s.gmShuntuGroupSnapshot(session)
	if !group.Blocked {
		return "", false
	}
	s.gmEvent(session, "game-shuntu-blocked",
		"char_id", selectedCharacterID(session),
		"account_id", strings.TrimSpace(s.accountIDForSession(session)),
		"reason", group.Reason,
		"party_id", group.PartyID,
		"party_member_count", group.PartySize,
		"raid_key", group.RaidKey,
		"raid_member_count", group.RaidSize,
		"feature", "tp",
		"source", "assist_party_guard")
	if group.Reason == gmShuntuPartyBlockReasonRaid {
		return "[GM] 攻坚队状态下无法使用顺图：请先退出攻坚队", true
	}
	return "[GM] 组队状态下无法使用顺图：请先退出队伍", true
}
