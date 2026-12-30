package dnfbridge

import (
	"context"
	"strconv"
	"strings"
)

// 本文件收口"攻坚队（raid）成员/队长会话解析"。
//
// 背景（现场报障：点击「参加攻坚队」反复提示「对方已退出游戏」）：
// current EXE 会给同一个角色同时保持多条活着的 game 传输（主连接 + 辅助连接，
// 见 game_sessions.go 的交接逻辑），s.gameSessions[charID] 只保存"角色目录 owner"
// 那一条。攻坚队命令（820 申请、10/11 mode10 邀请/接受、889 菜单查询）此前只认
// 角色目录 owner，并且要求它的频道/会话代次与目录完全一致：
//
//   - 角色目录 owner 可能是辅助连接，而真正在攻坚频道里玩的是另一条活传输；
//   - 或者目录 owner 恰好是旧频道的连接（切频道后的短窗口）。
//
// 于是服务端把"队长明明在线"判成离线/不可用，按 raid 族通用失败码 3 回包，
// 客户端就渲染成"对方已退出游戏"。这里提供两级解析：
//
//  1. 先按原口径取 gameSessions 角色目录 owner（保持既有鉴权优先级）；
//  2. 目录 owner 不满足频道/授权时，退回到"同一角色、同一频道、当前仍活着且
//     登录 token 已绑定账号"的其它活传输（onlinePlayers 常驻会话优先，再扫
//     liveGameSessions）。
//
// 授权判据不放松：被返回的会话必须 loginPacketSeen、accountFromToken、账号与
// 角色仓储归属一致、连接仍是 liveGameSessions 里的当前一代、select 的角色号
// 非 0。跨频道仍然拒绝（真正的跨频道申请需要 native channel-handoff owner）。

// currentRaidSessionAuthorized 是 currentRaidAuthenticated 的"非目录 owner"版本：
// 用于攻坚队对端（队长/申请人/受邀人）的会话鉴权。它不要求该会话必须是
// s.gameSessions[charID] 指向的目录 owner，但其余判据与 currentRaidAuthenticated
// 逐条一致（登录 token 绑定、角色仓储账号归属、连接活着、角色号匹配）。
func (s *Service) currentRaidSessionAuthorized(session *gameSession) bool {
	if s == nil || session == nil || !session.loginPacketSeen || !session.accountFromToken ||
		strings.TrimSpace(session.accountID) == "" || session.selectedCharacterID == 0 {
		return false
	}
	s.mu.Lock()
	canonical := s.gameSessions[session.selectedCharacterID] == session
	live := s.liveGameSessions[session.connID] == session && !session.loginRevoked.Load()
	s.mu.Unlock()
	if !canonical && !live {
		return false
	}
	repos, available := s.repositoryGroup()
	if !available || repos.Character == nil {
		return false
	}
	ctx, cancel := context.WithTimeout(context.Background(), createWriteTimeout)
	defer cancel()
	character, found, err := repos.Character.Load(ctx, strconv.Itoa(int(session.selectedCharacterID)))
	return err == nil && found && character.AccountID == s.accountIDForSession(session)
}

// currentRaidSessionLiveForCharacter 判断 session 是否是 characterID 当前活着的
// 传输之一（不要求它是角色目录 owner）。用于放宽"城镇存在记录必须等于目录
// owner"这条过强判据。
func (s *Service) currentRaidSessionLiveForCharacter(session *gameSession, characterID uint16) bool {
	if s == nil || session == nil || characterID == 0 || session.selectedCharacterID != characterID {
		return false
	}
	s.mu.Lock()
	live := (s.gameSessions[characterID] == session) ||
		(s.liveGameSessions[session.connID] == session && !session.loginRevoked.Load())
	s.mu.Unlock()
	return live
}

// currentRaidLocalIdentity 是"本地发包会话"的攻坚队身份解析：会话本身必须通过
// currentRaidSessionAuthorized（登录 token 绑定、账号角色归属、连接活着），但
// 不要求它一定是角色目录 owner。双传输下角色目录可能被辅助连接占住，而玩家实际
// 在另一条活 socket 上操作攻坚队 UI；继续只认目录 owner 会让本机所有 raid 命令
// 被误判成"身份过期"。
func (s *Service) currentRaidLocalIdentity(session *gameSession) (boundGameSessionCharacter, bool) {
	if s == nil || session == nil || session.selectedCharacterID == 0 {
		return boundGameSessionCharacter{}, false
	}
	if !s.currentRaidSessionAuthorized(session) {
		return boundGameSessionCharacter{}, false
	}
	return boundGameSessionCharacter{
		session:    session,
		character:  session.selectedCharacterID,
		generation: session.characterGeneration,
	}, true
}

// currentRaidPeerBinding 解析攻坚队对端角色的会话。
//
// channel 参数来自发起方会话：对端必须与发起方处于同一频道（ID + type），
// 这与既有 raid owner 的频道族/raid key 频道字节判据一致；返回的
// boundGameSessionCharacter.generation 用该会话自己的 characterGeneration，
// 供既有提交期（Service.mu 下）身份复核使用。
//
// 解析顺序以"投递目标"为准：城镇在线表里的常驻会话排第一，因为 S2C 通知/申请
// 弹窗画在玩家真正在用的那条 socket 上；角色目录 owner 次之；最后扫描同角色其它
// 活传输。三条路径都走同一套授权判据。
func (s *Service) currentRaidPeerBinding(session *gameSession, characterID uint16) (boundGameSessionCharacter, bool) {
	if s == nil || characterID == 0 {
		return boundGameSessionCharacter{}, false
	}
	sameChannel := func(candidate *gameSession) bool {
		if candidate == nil || candidate.selectedCharacterID != characterID {
			return false
		}
		if session == nil {
			return true
		}
		return candidate.channel.ID == session.channel.ID && candidate.channel.Type == session.channel.Type
	}
	try := func(candidate *gameSession) (boundGameSessionCharacter, bool) {
		if !sameChannel(candidate) || !s.currentRaidSessionAuthorized(candidate) {
			return boundGameSessionCharacter{}, false
		}
		return boundGameSessionCharacter{
			session:    candidate,
			character:  characterID,
			generation: candidate.characterGeneration,
		}, true
	}

	// 1) 城镇在线表里的常驻会话（UI 真正所在的那条传输）。
	if s.onlinePlayers != nil {
		if info, ok := s.onlinePlayers.PlayerForCharacter(characterID); ok {
			if binding, usable := try(info.Session); usable {
				return binding, true
			}
		}
	}
	// 2) 角色目录 owner。
	if identity, ok := s.onlineGameSessionCharacterSnapshot(characterID); ok {
		if binding, usable := try(identity.session); usable {
			return binding, true
		}
	}
	// 3) 同角色所有活传输。
	var candidates []*gameSession
	s.mu.Lock()
	for _, candidate := range s.liveGameSessions {
		if candidate != nil && candidate.selectedCharacterID == characterID {
			candidates = append(candidates, candidate)
		}
	}
	s.mu.Unlock()
	for _, candidate := range candidates {
		if binding, usable := try(candidate); usable {
			return binding, true
		}
	}
	return boundGameSessionCharacter{}, false
}

// currentRaidPeerBindingForCheck 与 currentRaidPeerBinding 相同，但只返回解析结果，
// 供查询类命令（889）使用；两者共用同一条判据，避免菜单查询和真实入队分叉。
func (s *Service) currentRaidPeerBindingForCheck(session *gameSession, characterID uint16) (boundGameSessionCharacter, bool) {
	return s.currentRaidPeerBinding(session, characterID)
}

// currentRaidInvitationPeers 复核两端是否仍属于同一个攻坚频道。原实现要求
// 城镇存在记录 Session 与角色目录 owner 逐指针相等；双传输场景下目录 owner
// 可能是辅助连接，这条相等会让"两人都在攻坚频道"被判成不同屏。
// 现在要求：两端会话活着且授权、同频道、存在记录属于该角色的活传输、且频道
// 属于已支持的 raid 族。区域（town/area/instance）从来不是攻坚队邀请的判据
// （见文件头注释）。
func (s *Service) currentRaidInvitationPeers(source, target boundGameSessionCharacter) bool {
	a, b := source.session, target.session
	if a == nil || b == nil || source.character == target.character ||
		source.character == 0 || target.character == 0 ||
		a.channel.ID <= 0 || a.channel.ID > 255 ||
		a.channel.ID != b.channel.ID || a.channel.Type != b.channel.Type ||
		s.onlinePlayers == nil {
		return false
	}
	if _, ok := currentRaidRouteForChannel(int(a.channel.Type)); !ok {
		return false
	}
	if !s.currentRaidSessionAuthorized(a) || !s.currentRaidSessionAuthorized(b) {
		return false
	}
	ai, af := s.onlinePlayers.PlayerForCharacter(source.character)
	bi, bf := s.onlinePlayers.PlayerForCharacter(target.character)
	if !af || !bf {
		return false
	}
	return s.currentRaidSessionLiveForCharacter(ai.Session, source.character) &&
		s.currentRaidSessionLiveForCharacter(bi.Session, target.character)
}

// currentRaidRouteCommandSupported 是我们对 current EXE 团本族频道的最小判据。
// 单独抽出来只为了让 "频道族是否支持" 在各条 raid 命令的具名拒绝日志里
// 用同一个措辞，不改变任何行为。
func currentRaidRouteCommandSupported(session *gameSession) (byte, bool) {
	if session == nil {
		return 0, false
	}
	return currentRaidRouteForChannel(int(session.channel.Type))
}
