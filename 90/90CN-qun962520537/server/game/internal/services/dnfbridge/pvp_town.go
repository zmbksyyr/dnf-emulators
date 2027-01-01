package dnfbridge

import (
	"fmt"

	dnfrepo "longheng.io/server/internal/modules/dnf/repository"
	dnftown "longheng.io/server/internal/modules/dnf/town"
)

// currentPVPTownTransition 计算决斗频道入口落点。
//
// PVP 城镇（town 10）的 area 0 是 `Gate_*` 边界门区，按角色独立分房；真正的共享广场是
// 主城区 area 1（`Fair_PVP/Hendon_Pub.map`）。进入决斗频道必须直接落共享广场，
// 否则玩家会停在独立门区，建房/匹配被拒绝且看不到其他玩家。
func (s *Service) currentPVPTownTransition(p *gameSession, id uint16, c dnfrepo.CharacterRecord) (dnfrepo.CharacterRecord, byte, byte, currentSceneTransitionRow, string, error) {
	a, ok := s.townTeleportPotionPrincipalArea(10)
	if !ok || a.MapPath == "" || a.ID < 0 || a.ID > 255 || int64(c.Level) < a.MinLevel {
		return dnfrepo.CharacterRecord{}, 0, 0, currentSceneTransitionRow{}, "", fmt.Errorf("真实PVF决斗城镇广场入口不可用或等级不足")
	}
	x, y, ok := s.pvpTownLandingPosition(a)
	if !ok || x < -32768 || x > 32767 || y < -32768 || y > 32767 {
		return dnfrepo.CharacterRecord{}, 0, 0, currentSceneTransitionRow{}, "", fmt.Errorf("真实PVF决斗城镇广场缺少可用落点")
	}
	return currentReconnectLocationProjection(id, c, currentTownLoginLocation{
		TownID:     10,
		AreaID:     byte(a.ID),
		MapPath:    a.MapPath,
		PositionX:  x,
		PositionY:  y,
		Direction:  5,
		AreaState:  1,
	})
}

// pvpTownLandingPosition 优先采用广场区域自身声明的入口/默认坐标；广场的 `[normal]`
// 在运行时 PVF 中没有坐标时，回退到该城镇已声明的门口坐标（town 10 即 area 0 的 474,234）。
func (s *Service) pvpTownLandingPosition(area dnftown.Area) (int64, int64, bool) {
	if area.Gate != nil {
		return area.Gate.X, area.Gate.Y, true
	}
	if area.DefaultPosition != nil {
		return area.DefaultPosition.X, area.DefaultPosition.Y, true
	}
	return s.townFirstDeclaredPosition(10)
}