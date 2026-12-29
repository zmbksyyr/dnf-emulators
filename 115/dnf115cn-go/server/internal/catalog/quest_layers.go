package catalog

import (
	"dnflocal/internal/pvf"
	"fmt"
)

// ImportQuestLayers keeps same-cell variants out of the ordinary grid; they
// must be entered by the source cinematic's layer transition, not a neighbour.
func ImportQuestLayers(a *pvf.Archive, d *Dungeons, q QuestCatalog) error {
	tokens, e := a.Tokens("list/map.lst")
	if e != nil {
		return e
	}
	paths, e := IndexedPaths(tokens)
	if e != nil {
		return e
	}
	for di := range d.Dungeons {
		one := &d.Dungeons[di]
		quest, ok := q.Quests[uint32(one.QuestID)]
		if !ok || quest.Kind != "[clear map]" || len(quest.ObjectiveCells) != 1 {
			continue
		}
		one.ClearMap = uint32(quest.ObjectiveCells[0].Value)
		for ri := range one.Rooms {
			r := &one.Rooms[ri]
			if len(r.Layered) > 0 {
				base := Dungeons{Dungeons: []Dungeon{{Rooms: []Room{*r}}}}
				if e = ImportAICharacters(a, &base); e != nil {
					return e
				}
				r.AICharacters = base.Dungeons[0].Rooms[0].AICharacters
			}
			r.LayerRooms = nil
			for _, id := range r.Layered {
				s, e := ResolveScript(a, paths[id])
				if e != nil {
					return fmt.Errorf("quest %d layer %d: %w", one.QuestID, id, e)
				}
				monsters, e := projectMonsters(s, one.Basis)
				if e != nil {
					return e
				}
				layer := Room{ID: id, X: r.X, Y: r.Y, Source: s, Monsters: monsters}
				tmp := Dungeons{Dungeons: []Dungeon{{Rooms: []Room{layer}}}}
				if e = ImportAICharacters(a, &tmp); e != nil {
					return e
				}
				r.LayerRooms = append(r.LayerRooms, tmp.Dungeons[0].Rooms[0])
			}
		}
	}
	return nil
}
