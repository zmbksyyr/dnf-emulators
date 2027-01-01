package dnfbridge

import (
	"context"
	"encoding/binary"
	"os"
	"strings"
	"time"
)

// 超时空整团失败后，副本内成员由 maintainCurrentFiendWarSession 走既有
// op24 回城链路送回等待区；但"站在战场城镇区域、没有副本 runtime"的成员
// 既没有服务端推送、其 op36 区域移动又被 TimedOut 拒绝，客户端只能反复
// 重试直到掉线重登。此文件补齐该失败路径：把仍在战场区域(或位置状态不明)
// 的在线成员，按正常回城链路推送回 FiendWar 等待区。
const (
	currentFiendWarFailureReturnEnv     = "DNFBRIDGE_FIENDWAR_FAILURE_RETURN"
	currentFiendWarFailureReturnSource  = "超时空失败回等待区"
	currentFiendWarFailureReturnRetryMs = 3000
)

// 默认启用；只需回滚时设置 DNFBRIDGE_FIENDWAR_FAILURE_RETURN=0/off/false。
func currentFiendWarFailureReturnEnabled() bool {
	switch strings.ToLower(strings.TrimSpace(os.Getenv(currentFiendWarFailureReturnEnv))) {
	case "", "1", "true", "on", "yes":
		return true
	default:
		return false
	}
}

type currentFiendWarWaitingReturnOwner struct {
	raidKey     uint32
	instance    string
	character   uint16
	generation  uint64
	lobby       bool
	waitingTown int
	waitingArea int
}

// 失败呈现窗口与失败后回到未开战(等候室)状态都在这里补齐。每秒钟由
// raid clock 调用一次；已确认推送过的成员由 pending move / 城镇位置跳过，
// 因此重复调用幂等。
func (s *Service) queueCurrentFiendWarWaitingAreaReturns() {
	if s == nil || s.options.currentClientVersion != "official-24.9" || !currentFiendWarFailureReturnEnabled() {
		return
	}
	cfgTown, cfgArea := 0, -1
	if c, err := s.loadCurrentFiendWarConfig(); err == nil && c != nil && c.Battle != nil {
		cfgTown, cfgArea = c.Battle.WaitingTown, c.Battle.WaitingArea
	}
	type candidate struct {
		owner   currentFiendWarWaitingReturnOwner
		members []uint16
	}
	var candidates []candidate
	s.raidMu.Lock()
	for _, state := range s.raids {
		if state == nil || state.RouteOrRaidType != 2 {
			continue
		}
		b := state.Battle
		lobby := !state.Started
		town, area := cfgTown, cfgArea
		if lobby {
			// 失败后 resetCurrentFiendWarFailureLocked 已把攻坚队恢复为未开战；
			// Battle 为 nil 时仍要把滞留在战场区域的成员送回等待区。
			if b != nil {
				continue
			}
		} else {
			if b == nil || b.FiendWar == nil || b.FiendWar.Config == nil || !b.TimedOut || b.PhaseCompleted {
				continue
			}
			town, area = b.FiendWar.Config.WaitingTown, b.FiendWar.Config.WaitingArea
		}
		if town <= 0 || area < 0 {
			continue
		}
		owner := currentFiendWarWaitingReturnOwner{raidKey: state.RaidKey, lobby: lobby, waitingTown: town, waitingArea: area}
		if !lobby {
			owner.instance = b.InstanceID
		}
		members := make([]uint16, 0, len(state.Members))
		for _, m := range state.Members {
			if m.CharID != 0 {
				members = append(members, m.CharID)
			}
		}
		candidates = append(candidates, candidate{owner: owner, members: members})
	}
	s.raidMu.Unlock()

	for _, c := range candidates {
		for _, id := range c.members {
			p, ok := s.onlineGameSession(id)
			if !ok || p == nil || !isCurrentFiendWarChannel(p) || !s.currentRaidAuthenticated(p) {
				continue // 掉线/未认证成员不推送；重连由登录落点恢复。
			}
			p.dungeon.mu.Lock()
			r := p.dungeon.runtime
			p.dungeon.mu.Unlock()
			if r != nil && r.raidEntry != nil && r.raidEntry.ChannelType == 42 {
				continue // 副本内成员由 maintainCurrentFiendWarSession 负责回城。
			}
			p.townMu.Lock()
			snapshot := p.townPositionSnapshot
			pending := p.fiendWarPendingMove
			inFlight := p.fiendWarWaitingReturnInFlight
			p.townMu.Unlock()
			if inFlight || snapshot.CharacterID != id || int(snapshot.TownID) != c.owner.waitingTown {
				continue
			}
			if int(snapshot.AreaID) == c.owner.waitingArea {
				continue
			}
			// 未开战(等候室)状态：只清理仍站在战场区域(>=2)的滞留成员；
			// 0/1 是频道大厅区域，属于正常等候室位置。
			if c.owner.lobby && int(snapshot.AreaID) < 2 {
				continue
			}
			if pending != nil && pending.character == id && c.owner.instance != "" &&
				pending.instance == c.owner.instance && pending.to == c.owner.waitingArea {
				continue
			}
			owner := c.owner
			owner.character = id
			owner.generation = p.characterGeneration
			go func(p *gameSession, owner currentFiendWarWaitingReturnOwner) {
				ctx, cancel := context.WithTimeout(context.Background(), createWriteTimeout)
				defer cancel()
				if err := s.callGameSession(ctx, p, currentFiendWarFailureReturnSource, func() error {
					return s.returnCurrentFiendWarWaitingArea(p, owner)
				}); err != nil {
					s.logGameEvent(p, "game-fiendwar-fail-return-waiting-deferred", "error", err,
						"raid_key", owner.raidKey, "instance_id", owner.instance, "char_id", owner.character)
				}
			}(p, owner)
		}
	}
}

func (s *Service) returnCurrentFiendWarWaitingArea(p *gameSession, owner currentFiendWarWaitingReturnOwner) error {
	if s == nil || p == nil || owner.character == 0 || p.selectedCharacterID != owner.character || !s.currentRaidAuthenticated(p) {
		return nil
	}
	p.dungeon.mu.Lock()
	r := p.dungeon.runtime
	p.dungeon.mu.Unlock()
	if r != nil && r.raidEntry != nil && r.raidEntry.ChannelType == 42 {
		return nil
	}
	s.raidMu.Lock()
	state := s.raids[owner.raidKey]
	valid := false
	if state != nil && state.RouteOrRaidType == 2 && state.Started == !owner.lobby {
		if owner.lobby {
			valid = state.Battle == nil
		} else if b := state.Battle; b != nil && b.FiendWar != nil && b.InstanceID == owner.instance && b.TimedOut && !b.PhaseCompleted {
			valid = true
		}
	}
	s.raidMu.Unlock()
	if !valid {
		return nil
	}
	now := s.gameplayNow()
	p.townMu.Lock()
	if p.fiendWarWaitingReturnInFlight {
		p.townMu.Unlock()
		return nil
	}
	snapshot := p.townPositionSnapshot
	pending := p.fiendWarPendingMove
	last := p.fiendWarWaitingReturnAttemptAt
	if snapshot.CharacterID == p.selectedCharacterID && int(snapshot.TownID) == owner.waitingTown && int(snapshot.AreaID) == owner.waitingArea {
		p.townMu.Unlock()
		return nil
	}
	if pending != nil && pending.character == p.selectedCharacterID && owner.instance != "" &&
		pending.instance == owner.instance && pending.to == owner.waitingArea {
		p.townMu.Unlock()
		return nil
	}
	if !last.IsZero() && now.Sub(last) < time.Duration(currentFiendWarFailureReturnRetryMs)*time.Millisecond {
		p.townMu.Unlock()
		return nil
	}
	p.fiendWarWaitingReturnInFlight = true
	p.fiendWarWaitingReturnAttemptAt = now
	p.townMu.Unlock()
	defer func() {
		p.townMu.Lock()
		p.fiendWarWaitingReturnInFlight = false
		p.townMu.Unlock()
	}()

	x, y, err := s.currentFiendWarLanding(owner.waitingTown, owner.waitingArea)
	if err != nil {
		s.logGameEvent(p, "game-fiendwar-fail-return-waiting-deferred", "reason", "waiting_landing_unavailable",
			"raid_key", owner.raidKey, "instance_id", owner.instance, "char_id", owner.character,
			"town_id", owner.waitingTown, "area_id", owner.waitingArea, "error", err)
		return nil
	}
	if x < -32768 || x > 32767 || y < -32768 || y > 32767 {
		return nil
	}
	body := buildCurrentFiendWarWaitingReturnBody(owner.waitingTown, owner.waitingArea, x, y)
	// 等待区是攻坚队自己的回城落点，不是玩家走门进图：与瞬间移动药剂一致，
	// 本次系统推送期间放宽目标区域的 [need level]/[need quest] 门槛，
	// 推送后立即复位，绝不留给后续普通 op36。
	p.townMu.Lock()
	previousRelaxed := p.townTeleportPotionLandingRelaxed
	p.townTeleportPotionLandingRelaxed = true
	p.townMu.Unlock()
	handleErr := s.handleTownSetUserAreaWithQuestNotice(p, body, false)
	p.townMu.Lock()
	p.townTeleportPotionLandingRelaxed = previousRelaxed
	p.townMu.Unlock()
	if handleErr != nil {
		return handleErr
	}
	p.townMu.Lock()
	snapshot = p.townPositionSnapshot
	p.townMu.Unlock()
	if snapshot.CharacterID == p.selectedCharacterID && int(snapshot.TownID) == owner.waitingTown && int(snapshot.AreaID) == owner.waitingArea {
		s.logGameEvent(p, "game-fiendwar-fail-return-waiting-sent",
			"raid_key", owner.raidKey, "instance_id", owner.instance, "char_id", owner.character,
			"lobby", owner.lobby, "town_id", owner.waitingTown, "area_id", owner.waitingArea,
			"position_x", x, "position_y", y)
		return nil
	}
	s.logGameEvent(p, "game-fiendwar-fail-return-waiting-deferred", "reason", "waiting_transition_not_committed",
		"raid_key", owner.raidKey, "instance_id", owner.instance, "char_id", owner.character,
		"town_id", owner.waitingTown, "area_id", owner.waitingArea)
	return nil
}

// op36 16 字节当前 EXE 形状；坐标必须是等待区 PVF 真实落点（与登录/回城同一来源）。
func buildCurrentFiendWarWaitingReturnBody(town, area int, x, y int64) []byte {
	body := make([]byte, currentTownSetUserAreaBodySize)
	body[0] = byte(town)
	body[1] = byte(area)
	binary.LittleEndian.PutUint16(body[2:4], uint16(int16(x)))
	binary.LittleEndian.PutUint16(body[4:6], uint16(int16(y)))
	body[6] = newCharacterInitialDirection
	return body
}
