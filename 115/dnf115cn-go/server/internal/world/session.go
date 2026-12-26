package world

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
	"encoding/binary"
	"fmt"
)

type Packet struct {
	Name string
	Kind byte
	ID   uint16
	Body []byte
}
type Session struct {
	Catalog  *catalog.WorldCatalog
	Store    *characters.Store
	Role     characters.Role
	Position characters.Position
}

func Contains(r [4]int32, x, y uint16) bool {
	return int64(x) >= int64(r[0]) && int64(y) >= int64(r[1]) && int64(x) <= int64(r[0])+int64(r[2]) && int64(y) <= int64(r[1])+int64(r[3])
}
func (s *Session) Validate(p characters.Position) error {
	a, ok := s.Catalog.Areas[catalog.AreaKey(p.Town, p.Area)]
	if !ok {
		return fmt.Errorf("unknown source area")
	}
	if uint32(s.Role.Level) < a.MinimumLevel {
		return fmt.Errorf("destination level requires %d", a.MinimumLevel)
	}
	for _, v := range a.Pending {
		if v != "dynamic portal destination" {
			return fmt.Errorf("unresolved area rule: %s", v)
		}
	}
	for _, r := range a.Walkable {
		if Contains(r, p.X, p.Y) {
			return nil
		}
	}
	return fmt.Errorf("outside source walkable area")
}

func (s *Session) validateTransition(origin, target characters.Position) error {
	if err := s.Validate(target); err == nil {
		return nil
	}
	area, ok := s.Catalog.Areas[catalog.AreaKey(target.Town, target.Area)]
	if !ok || uint32(s.Role.Level) < area.MinimumLevel {
		return s.Validate(target)
	}
	for _, pending := range area.Pending {
		if pending != "dynamic portal destination" {
			return fmt.Errorf("unresolved area rule: %s", pending)
		}
	}
	// Current op36 uses the destination map's reciprocal PVF portal rectangle
	// as its spawn point. Some maps place that rectangle a few pixels outside
	// [virtual movable area] so the entrance animation can move the actor in.
	for _, portal := range area.Portals {
		if portal.Town == origin.Town && portal.Area == origin.Area && Contains(portal.Bounds, target.X, target.Y) {
			return nil
		}
	}
	return fmt.Errorf("outside source walkable area and entry portal")
}
func (s *Session) Placement() []Packet {
	p := s.Position
	return []Packet{{"town_actor_placement", 0, 23, gamewire.UserArea(uint16(s.Role.ID), p.Town, p.Area, p.X, p.Y)}, {"town_area_loaded", 0, 24, gamewire.AreaUsers(uint16(s.Role.ID), p.Town, p.Area, p.X, p.Y)}}
}
func (s *Session) Handle(id uint16, p []byte) ([]Packet, error) {
	next := s.Position
	origin := s.Position
	seriaExit := false
	if id == 35 {
		if len(p) < 7 || len(p) > 16 {
			return nil, fmt.Errorf("invalid position length")
		}
		for _, v := range p[7:] {
			if v != 0 {
				return nil, fmt.Errorf("unknown position tail")
			}
		}
		next.X = binary.LittleEndian.Uint16(p)
		next.Y = binary.LittleEndian.Uint16(p[2:])
	} else if id == 36 {
		r, e := gamewire.DecodeAreaChange(p)
		if e != nil {
			return nil, e
		}
		if r.PreviousTown != next.Town || uint32(r.PreviousArea) != next.Area {
			return nil, fmt.Errorf("stale origin area")
		}
		if r.IsCurrentAreaSentinel() {
			// 565 client run33 sent destination 0xFFFFFFFF/0xFFFFFFFF with
			// coordinates inside the source map's walkable area. Only allow the
			// conservative, PVF-checked same-area interpretation: keep the
			// current town/area and verify the requested point is walkable.
			// The broader client-side meaning remains unverified (see 阻塞.md).
			next.Town, next.Area = s.Position.Town, s.Position.Area
			next.X, next.Y = r.X, r.Y
			if e := s.Validate(next); e != nil {
				return nil, fmt.Errorf("565 current-area move: %w", e)
			}
			if e := s.Store.SavePosition(context.Background(), s.Role.ID, s.Catalog.Source.Checksum, next); e != nil {
				return nil, e
			}
			s.Position = next
			return append([]Packet{{"town_change_ack", 1, 36, []byte{1}}}, s.Placement()...), nil
		}
		src := s.Catalog.Areas[catalog.AreaKey(next.Town, next.Area)]
		adjacent := false
		for _, portal := range src.Portals {
			if portal.Town == r.Town && portal.Area == r.Area {
				adjacent = true
			}
		}
		// Current world-map transport is not a walk-through portal. The captured
		// request identifies it with flag/tail 5 and retains the exact source
		// town/area. Destination validity is still checked below from current PVF.
		if !adjacent && r.IsTeleportSelection() {
			adjacent = true
		}
		next.Town, next.Area, next.X, next.Y = r.Town, r.Area, r.X, r.Y
		if src.SeriaReturnWarp && s.Position.Return != nil && s.Position.Return.Town == r.Town && s.Position.Return.Area == r.Area {
			// 走门离开赛丽亚房间:同 CMD1418,落点取目的区域的固定出口(见 seriaExitLanding),
			// 不用客户端请求里或持久化的任意坐标。
			next = s.seriaExitLanding(*s.Position.Return)
			adjacent = true
		}
		seriaExit = src.SeriaReturnWarp
		if !adjacent {
			return nil, fmt.Errorf("destination absent from source portals")
		}
		if s.Catalog.Areas[catalog.AreaKey(next.Town, next.Area)].SeriaReturnWarp {
			old := s.Position
			old.Return = nil
			next.Return = &old
		}
	} else {
		return nil, fmt.Errorf("unknown town command")
	}
	var e error
	if id == 36 {
		e = s.validateTransition(origin, next)
		if e != nil && seriaExit {
			// 赛丽亚房间(当前 PVF 只有 38/1 一张,自身没有任何 portal)出门时客户端按世
			// 界地图形态自己挑落点,2026-09-16 v74 实测它挑的点常常落在目的地图可行走区
			// 外并被拒绝(请求 38/0 的 (709,162) 与 (733,145) 各一次),表现就是用户说的
			// "右边传送无法传送回原来的地图,比如艾尔文防线"。这里退回目的区域里指回本房
			// 间的固定出口记录(与 CMD1418 同一条记录),仍然要通过同样的校验才提交。
			candidate := s.seriaExitLanding(next)
			candidate.Return = next.Return
			if candidate.X != next.X || candidate.Y != next.Y {
				if fallback := s.validateTransition(origin, candidate); fallback == nil {
					next, e = candidate, nil
				}
			}
		}
	} else {
		e = s.Validate(next)
	}
	if e != nil {
		return nil, e
	}
	if e := s.Store.SavePosition(context.Background(), s.Role.ID, s.Catalog.Source.Checksum, next); e != nil {
		return nil, e
	}
	s.Position = next
	if id == 36 {
		return append([]Packet{{"town_change_ack", 1, 36, []byte{1}}}, s.Placement()...), nil
	}
	return nil, nil
}
