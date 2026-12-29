package world

import (
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"fmt"
	"sort"
)

// ReloginPosition finds a reachable Seria room through the current PVF portal
// graph, including animated gates. The room is shared across towns; its
// numeric town ID must never replace the player's owning return town.
func (s *Session) ReloginPosition() (characters.Position, error) {
	start := s.Position
	if s.Catalog.Areas[catalog.AreaKey(start.Town, start.Area)].SeriaReturnWarp {
		if start.Return == nil {
			return start, fmt.Errorf("Seria return anchor missing")
		}
		for _, p := range s.Catalog.Areas[catalog.AreaKey(start.Return.Town, start.Return.Area)].Portals {
			if p.Town == start.Town && p.Area == start.Area {
				return start, s.Validate(start)
			}
		}
		// Repair a saved remote-area anchor through the same source graph.
		// A room exit can only return to the area that actually owns its gate.
		start = *start.Return
		start.Return = nil
	}
	if err := s.Validate(start); err != nil {
		repaired, repairErr := s.nearestLevelValidPosition(start)
		if repairErr != nil {
			return start, fmt.Errorf("saved position invalid: %w; recovery: %v", err, repairErr)
		}
		start = repaired
	}
	type areaKey struct{ town, area uint32 }
	queue := []areaKey{{start.Town, start.Area}}
	seen := map[string]bool{catalog.AreaKey(start.Town, start.Area): true}
	for len(queue) > 0 {
		key := queue[0]
		queue = queue[1:]
		a := s.Catalog.Areas[catalog.AreaKey(key.town, key.area)]
		portals := append([]catalog.Portal(nil), a.Portals...)
		if key.town == start.Town && key.area == start.Area {
			distance := func(p catalog.Portal) int64 {
				x, y := int64(p.Bounds[0])-int64(start.X), int64(p.Bounds[1])-int64(start.Y)
				return x*x + y*y
			}
			sort.SliceStable(portals, func(i, j int) bool { return distance(portals[i]) < distance(portals[j]) })
		}
		for _, portal := range portals {
			portalKey := catalog.AreaKey(portal.Town, portal.Area)
			if seen[portalKey] {
				continue
			}
			seen[portalKey] = true
			dest, ok := s.Catalog.Areas[catalog.AreaKey(portal.Town, portal.Area)]
			if !ok || uint32(s.Role.Level) < dest.MinimumLevel {
				continue
			}
			if !dest.SeriaReturnWarp {
				queue = append(queue, areaKey{dest.Town, dest.Area})
				continue
			}
			for i, token := range dest.Definition {
				if token.Text != "[gate]" || i+2 >= len(dest.Definition) {
					continue
				}
				x, y := dest.Definition[i+1], dest.Definition[i+2]
				if x.Type != 0 || y.Type != 0 || x.Value < 0 || y.Value < 0 || x.Value > 65535 || y.Value > 65535 {
					return start, fmt.Errorf("invalid source Seria gate position")
				}
				back := start
				back.Return = nil
				if key.town != start.Town || key.area != start.Area {
					px, py := int64(portal.Bounds[0])+int64(portal.Bounds[2])/2, int64(portal.Bounds[1])+int64(portal.Bounds[3])/2
					best := int64(^uint64(0) >> 1)
					for _, walk := range a.Walkable {
						bx := max(int64(walk[0]), min(px, int64(walk[0])+int64(walk[2])))
						by := max(int64(walk[1]), min(py, int64(walk[1])+int64(walk[3])))
						distance := (bx-px)*(bx-px) + (by-py)*(by-py)
						if bx >= 0 && bx <= 65535 && by >= 0 && by <= 65535 && distance < best {
							best = distance
							back = characters.Position{Town: key.town, Area: key.area, X: uint16(bx), Y: uint16(by)}
						}
					}
					if best == int64(^uint64(0)>>1) {
						return start, fmt.Errorf("source Seria gate has no walkable return position")
					}
				}
				next := characters.Position{Town: dest.Town, Area: dest.Area, X: uint16(x.Value), Y: uint16(y.Value), Return: &back}
				return next, s.Validate(next)
			}
			return start, fmt.Errorf("source Seria room has no gate position")
		}
	}
	return start, fmt.Errorf("saved position has no reachable source Seria room")
}

// nearestLevelValidPosition recovers a stale saved area by following only the
// current PVF portal graph. It may traverse now-ineligible intermediate areas,
// but selects the first destination whose source level/rules and walkable
// landing are valid for this role. This repairs storage; it does not grant a
// gameplay transition through the skipped areas.
func (s *Session) nearestLevelValidPosition(start characters.Position) (characters.Position, error) {
	type node struct {
		town, area         uint32
		fromTown, fromArea uint32
		distance           int
	}
	queue := []node{{town: start.Town, area: start.Area}}
	seen := map[string]bool{catalog.AreaKey(start.Town, start.Area): true}
	for len(queue) > 0 {
		current := queue[0]
		queue = queue[1:]
		area, ok := s.Catalog.Areas[catalog.AreaKey(current.town, current.area)]
		if !ok {
			continue
		}
		if current.distance > 0 && uint32(s.Role.Level) >= area.MinimumLevel {
			for _, portal := range area.Portals {
				if portal.Town != current.fromTown || portal.Area != current.fromArea {
					continue
				}
				px := int64(portal.Bounds[0]) + int64(portal.Bounds[2])/2
				py := int64(portal.Bounds[1]) + int64(portal.Bounds[3])/2
				best := int64(^uint64(0) >> 1)
				var target characters.Position
				for _, walk := range area.Walkable {
					x := max(int64(walk[0]), min(px, int64(walk[0])+int64(walk[2])))
					y := max(int64(walk[1]), min(py, int64(walk[1])+int64(walk[3])))
					delta := (x-px)*(x-px) + (y-py)*(y-py)
					if x >= 0 && x <= 65535 && y >= 0 && y <= 65535 && delta < best {
						best = delta
						target = characters.Position{Town: current.town, Area: current.area, X: uint16(x), Y: uint16(y)}
					}
				}
				if best != int64(^uint64(0)>>1) && s.Validate(target) == nil {
					return target, nil
				}
			}
		}
		for _, portal := range area.Portals {
			key := catalog.AreaKey(portal.Town, portal.Area)
			if seen[key] {
				continue
			}
			seen[key] = true
			queue = append(queue, node{town: portal.Town, area: portal.Area, fromTown: current.town, fromArea: current.area, distance: current.distance + 1})
		}
	}
	return start, fmt.Errorf("no level-valid reciprocal PVF portal destination")
}
