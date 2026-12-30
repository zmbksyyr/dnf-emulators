package dnfbridge

import (
	"fmt"
	"time"
)

type currentFiendWarMovePlan struct {
	raid               uint32
	instance           string
	character          uint16
	from, to           int
	applied, confirmed bool
	viewer             currentRaidViewer
	authenticated      bool
}

func (s *Service) prepareCurrentFiendWarMove(p *gameSession, q currentTownSetUserAreaRequest) (*currentFiendWarMovePlan, error) {
	if !isCurrentFiendWarChannel(p) {
		return nil, nil
	}
	p.dungeon.mu.Lock()
	r := p.dungeon.runtime
	pending := r != nil && r.raidEntry != nil && r.raidEntry.ChannelType == 42 && r.townReturnPending && r.townReturnOp24Sent && r.townReturnTransition.TownID == q.TownID && r.townReturnTransition.AreaID == q.AreaID
	p.dungeon.mu.Unlock()
	if pending {
		return &currentFiendWarMovePlan{}, nil
	}
	c, err := s.loadCurrentFiendWarConfig()
	if err != nil {
		return nil, err
	}
	if int(q.TownID) != c.Battle.WaitingTown {
		return nil, fmt.Errorf("超时空频道不能跨入普通城镇")
	}
	if q.AreaID < 2 {
		return &currentFiendWarMovePlan{}, nil
	}
	// 等待区(WaitingArea)不一定出现在 AREA INFO 战场区域表里；失败后回等待区
	// 必须按正常回城链路放行，不能只接受战场区域。
	if int(q.AreaID) != c.Battle.WaitingArea {
		if _, ok := c.Battle.Areas[int(q.AreaID)]; !ok {
			return nil, fmt.Errorf("超时空目标不在真实PVF区域图中")
		}
	}
	viewer, authed := s.currentRaidViewerIdentity(p)
	if !authed {
		return nil, fmt.Errorf("超时空移动角色未认证")
	}
	s.raidMu.Lock()
	defer s.raidMu.Unlock()
	state := s.runtimeRaidByMemberLocked(p.selectedCharacterID)
	if state == nil || state.RouteOrRaidType != 2 {
		return nil, fmt.Errorf("超时空区域需要当前攻坚队")
	}
	if !state.Started {
		if int(q.AreaID) != c.Battle.WaitingArea {
			// 失败后攻坚队已恢复为未开战，但成员可能仍站在战场区域(>=2)：
			// 必须允许其走回等待区/大厅，否则 op36 被永久拒绝（现场卡死复现）。
			p.townMu.Lock()
			position := p.townPositionSnapshot
			p.townMu.Unlock()
			if position.CharacterID != p.selectedCharacterID || int(position.AreaID) < 2 || int(position.AreaID) > 31 {
				return nil, fmt.Errorf("超时空尚未开战")
			}
		}
		return &currentFiendWarMovePlan{viewer: viewer, authenticated: true}, nil
	}
	b := state.Battle
	if b == nil || b.FiendWar == nil || b.MemberAccounts[p.selectedCharacterID] != s.accountIDForSession(p) || b.ChannelID != p.channel.ID {
		return nil, fmt.Errorf("超时空移动的战场或角色归属已失效")
	}
	// 整团失败(TimedOut)后进入失败呈现/回等待区阶段：只放行回等待区这一种
	// 区域移动，避免把失败窗口当作重新入场入口。
	failureReturn := b.TimedOut && !b.PhaseCompleted && b.FiendWar.Config != nil && int(q.AreaID) == b.FiendWar.Config.WaitingArea
	if !failureReturn && (b.TimedOut || b.PhaseCompleted || time.Now().Before(b.EnterAfter) || !time.Now().Before(b.Deadline)) {
		return nil, fmt.Errorf("超时空移动的战场或角色归属已失效")
	}
	group := b.MemberGroups[p.selectedCharacterID]
	if b.FiendWarAdmissionClaim.contains(p.selectedCharacterID) {
		return nil, errCurrentFiendWarAdmissionBusy
	}
	from := b.FiendWar.MemberArea(p.selectedCharacterID, group)
	if failureReturn {
		// 整团失败后 FiendWar 域已 Failed，MoveMember 会以 "group inactive"
		// 拒绝；与 commitCurrentFiendWarReturnLocked 一致，回等待区只改成员
		// 区域，不当作一次战场移动。
		return &currentFiendWarMovePlan{raid: state.RaidKey, instance: b.InstanceID, character: p.selectedCharacterID, from: from, to: int(q.AreaID), viewer: viewer, authenticated: true}, nil
	}
	if err := b.FiendWar.ValidateMoveMember(p.selectedCharacterID, group, int(q.AreaID), time.Now()); err != nil {
		return nil, err
	}
	return &currentFiendWarMovePlan{raid: state.RaidKey, instance: b.InstanceID, character: p.selectedCharacterID, from: from, to: int(q.AreaID), viewer: viewer, authenticated: true}, nil
}
func (s *Service) applyCurrentFiendWarMove(plan *currentFiendWarMovePlan) error {
	if plan == nil || plan.instance == "" {
		return nil
	}
	s.raidMu.Lock()
	defer s.raidMu.Unlock()
	state := s.raids[plan.raid]
	if state == nil || state.Battle == nil || state.Battle.InstanceID != plan.instance || state.Battle.FiendWar == nil {
		return fmt.Errorf("超时空移动提交时战场已更换")
	}
	b := state.Battle
	failureReturn := b.FiendWar.Config != nil && b.TimedOut && !b.PhaseCompleted && plan.to == b.FiendWar.Config.WaitingArea
	if b.FiendWarAdmissionClaim.contains(plan.character) {
		return errCurrentFiendWarAdmissionBusy
	}
	if (b.TimedOut || b.PhaseCompleted) && !failureReturn {
		return fmt.Errorf("超时空移动提交时战场已更换")
	}
	group := b.MemberGroups[plan.character]
	if b.FiendWar.MemberArea(plan.character, group) != plan.from {
		return fmt.Errorf("超时空移动原区域已变化")
	}
	next := b.FiendWar.Clone()
	if failureReturn {
		// 失败回等待区：域已 Failed 时不走 MoveMember 的战场移动校验，
		// 只提交成员区域（与副本内失败回城的 commit 保持一致）。
		next.MemberAreas[plan.character] = plan.to
	} else if err := next.MoveMember(plan.character, group, plan.to, time.Now()); err != nil {
		return err
	}
	b.FiendWar = next
	b.ProgressVersion++
	plan.applied = true
	return nil
}
func (s *Service) cancelCurrentFiendWarMove(plan *currentFiendWarMovePlan) {
	if plan == nil || !plan.applied || plan.confirmed {
		return
	}
	s.raidMu.Lock()
	defer s.raidMu.Unlock()
	state := s.raids[plan.raid]
	if state == nil || state.Battle == nil || state.Battle.InstanceID != plan.instance || state.Battle.FiendWar == nil {
		return
	}
	b := state.Battle
	if b.FiendWar.MemberAreas[plan.character] != plan.to {
		return
	}
	next := b.FiendWar.Clone()
	next.MemberAreas[plan.character] = plan.from
	next.GroupAreas[b.MemberGroups[plan.character]] = plan.from
	b.FiendWar = next
	b.ProgressVersion++
}
func (s *Service) currentFiendWarTownArea(townID, areaID byte) bool {
	if s == nil || s.options.currentClientVersion != "official-24.9" || (areaID < 2 || townID != 98) {
		return false
	}
	c, err := s.loadCurrentFiendWarConfig()
	if err != nil || int(townID) != c.Battle.WaitingTown {
		return false
	}
	_, ok := c.Battle.Areas[int(areaID)]
	return ok
}
