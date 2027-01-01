package dnfbridge

import (
	"fmt"
	"time"

	"longheng.io/server/internal/modules/dnf/channelcatalog"
)

// 仅记录本次选角应核对的身份，不持有旧连接或团本对象，不提前消费断线席位。
type currentColdRaidReturn struct {
	characterID    uint16
	raidKey        uint32
	instance       string
	generation     uint64
	disconnectedAt time.Time
}

// 调用方持 raidMu。原频道直登和普通频道回团使用同一套账号、实例及时间判定。
func (s *Service) currentColdRaidSeatBattleLocked(id uint16, seat currentRaidDisconnectSeat, account string, now time.Time) *runtimeRaidBattle {
	if id == 0 || seat.CharacterID != id || account == "" || seat.AccountID != account || now.Before(seat.DisconnectedAt) || !now.Before(seat.ExpiresAt) {
		return nil
	}
	state := s.raids[seat.RaidKey]
	if state == nil || state != seat.Raid || state.RaidKey != seat.RaidKey || !state.Started || runtimeRaidMemberIndex(*state, id) < 0 {
		return nil
	}
	b := state.Battle
	if b == nil || b.InstanceID == "" || b.InstanceID != seat.InstanceID || b.TimedOut || b.MemberAccounts[id] != account {
		return nil
	}
	if b.PhaseCompleted {
		// 第一阶段休整可以越过第一阶段截止时间，最终通关不能恢复。
		if b.Single || b.Phase != 0 || !currentRaidHasTwoPhaseProgram(b) || len(b.Configuration.PhaseLimitSeconds) != 2 {
			return nil
		}
	} else if !b.Deadline.IsZero() && !now.Before(b.Deadline) {
		return nil // 不依赖下一次时钟扫描写入 TimedOut。
	}
	return b
}

// 每次均从当前目录解析频道。标识中的服务器字节是对外公告号，不是频道表 ServerID。
func (s *Service) currentColdRaidReturnTarget(account string, ordinary channelcatalog.Channel) (channelcatalog.Channel, currentColdRaidReturn) {
	var target channelcatalog.Channel
	var ref currentColdRaidReturn
	catalog := s.currentCatalog()
	server := s.channelAdvertiseID()
	if catalog == nil || server < 0 || server > 255 {
		return target, ref
	}
	source, ok := catalog.Channel(ordinary.ID)
	if !ok || source.Type != ordinary.Type || source.ServerID != ordinary.ServerID || !channelcatalog.IsResidentChannel(source) || currentColdSpecialChannel(source) {
		return target, ref
	}
	s.raidMu.Lock()
	defer s.raidMu.Unlock()
	now := s.gameplayNow()
	for id, seat := range s.currentRaidDisconnects {
		b := s.currentColdRaidSeatBattleLocked(id, seat, account, now)
		if b == nil || !seat.Raid.CurrentLayout || seat.Raid.RouteOrRaidType > 1 || seat.Raid.RouteOrRaidType+1 != b.Mode || seat.Generation == 0 {
			continue
		}
		if b.ChannelID <= 0 || b.ChannelID > currentOwnerChannelByteLimit || byte(seat.RaidKey>>24) != byte(server) || byte(seat.RaidKey>>16) != byte(b.ChannelID) {
			continue
		}
		c, found := catalog.Channel(b.ChannelID)
		route, supported := currentRaidRouteForChannel(int(b.ChannelType))
		if !found || !supported || route != seat.Raid.RouteOrRaidType || c.ServerID != source.ServerID || c.Type != b.ChannelType || c.Port <= 0 {
			continue
		}
		if ref.characterID != 0 {
			return channelcatalog.Channel{}, currentColdRaidReturn{} // 同账号多个有效席位，不能猜角色。
		}
		target = c
		ref = currentColdRaidReturn{characterID: id, raidKey: seat.RaidKey, instance: seat.InstanceID, generation: seat.Generation, disconnectedAt: seat.DisconnectedAt}
	}
	return target, ref
}

// 首个成功应答、角色列表和角色绑定前复核。换角、换实例或席位失效回到原普通频道。
func (s *Service) recheckCurrentColdRaidReturn(p *gameSession, characterID uint16) (bool, error) {
	pending := p.coldChannelLanding
	if _, valid := currentChannelHandoffKey(p); !valid || pending.account != s.accountIDForSession(p) {
		return true, fmt.Errorf("回团期间登录账号发生变化")
	}
	target, ref := s.currentColdRaidReturnTarget(pending.account, pending.original)
	if ref == pending.raidReturn && (characterID == 0 || ref.characterID == characterID) &&
		target.ID == p.channel.ID && target.Type == p.channel.Type && target.ServerID == p.channel.ServerID && target.Port == p.channel.Port {
		return false, nil
	}
	ordinary, ok := s.currentOrdinaryChannelFromCatalog(pending.original)
	if !ok {
		var err error
		ordinary, err = s.currentColdOrdinaryChannel()
		if err != nil {
			return true, err
		}
	}
	return s.redirectCurrentColdToOrdinary(p, ordinary)
}
