package world

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"fmt"
)

// PreviousVillage handles the current CN command1418 emitted by the Seria
// room's direct-exit action. The target town/area is the persisted
// PVF-connected origin captured when the room was entered/recovered; the
// landing point inside that area is the area's own fixed Seria exit (see
// seriaExitLanding), never the coordinates the player happened to stand on
// before entering. No world-map destination is invented from the request.
func (s *Session) PreviousVillage(request []byte) ([]Packet, error) {
	if len(request) != 0 || s.Role.ID <= 0 || s.Catalog == nil || s.Store == nil {
		return nil, fmt.Errorf("invalid previous-village request")
	}
	current, ok := s.Catalog.Areas[catalog.AreaKey(s.Position.Town, s.Position.Area)]
	if !ok || !current.SeriaReturnWarp || s.Position.Return == nil {
		return nil, fmt.Errorf("previous-village origin unavailable")
	}
	next := s.seriaExitLanding(*s.Position.Return)
	next.Return = nil
	if e := s.validateTransition(s.Position, next); e != nil {
		return nil, e
	}
	if e := s.Store.SavePosition(context.Background(), s.Role.ID, s.Catalog.Source.Checksum, next); e != nil {
		return nil, e
	}
	s.Position = next
	return s.Placement(), nil
}

// seriaExitLanding 返回从当前赛丽亚房间回到 origin 所在城镇区域时的固定落点。
//
// 当前 PVF 的城镇地图用 `[town movable area] x y w h town area` 同时描述"走进赛丽亚
// 房间的门"和"从房间出来的落点":以 38/0(艾尔文防线)为例,指向 38/1 的两条是
// `571 129 50 50`(门)和 `622 196 0 0`(零尺寸,出口落点)。客户端 op36 到达位置同样
// 取目的地图里指回来源的这条记录,因此出口落点按同一规则取:优先零尺寸记录的坐标;
// 没有零尺寸记录时取门矩形中心贴到可行走区(西海岸 40/0 只有 `473 127 100 30`);
// 目的区域没有任何指向本房间的记录时才退回持久化坐标。2026-09-16 用户实测反馈
// "赛丽亚房间的出口不对":之前直接落到进房前站的位置(396,269 等),每次都不一样。
func (s *Session) seriaExitLanding(origin characters.Position) characters.Position {
	area, ok := s.Catalog.Areas[catalog.AreaKey(origin.Town, origin.Area)]
	if !ok {
		return origin
	}
	var door *catalog.Portal
	for i := range area.Portals {
		p := &area.Portals[i]
		if p.Town != s.Position.Town || p.Area != s.Position.Area {
			continue
		}
		if p.Bounds[2] == 0 && p.Bounds[3] == 0 && p.Bounds[0] >= 0 && p.Bounds[1] >= 0 && p.Bounds[0] <= 65535 && p.Bounds[1] <= 65535 {
			return characters.Position{Town: origin.Town, Area: origin.Area, X: uint16(p.Bounds[0]), Y: uint16(p.Bounds[1])}
		}
		if door == nil {
			door = p
		}
	}
	if door == nil {
		return origin
	}
	px, py := int64(door.Bounds[0])+int64(door.Bounds[2])/2, int64(door.Bounds[1])+int64(door.Bounds[3])/2
	best := int64(^uint64(0) >> 1)
	landing := origin
	for _, walk := range area.Walkable {
		bx := max(int64(walk[0]), min(px, int64(walk[0])+int64(walk[2])))
		by := max(int64(walk[1]), min(py, int64(walk[1])+int64(walk[3])))
		distance := (bx-px)*(bx-px) + (by-py)*(by-py)
		if bx >= 0 && bx <= 65535 && by >= 0 && by <= 65535 && distance < best {
			best = distance
			landing = characters.Position{Town: origin.Town, Area: origin.Area, X: uint16(bx), Y: uint16(by)}
		}
	}
	return landing
}
