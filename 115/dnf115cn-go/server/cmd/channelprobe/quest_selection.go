package main

import (
	"dnflocal/internal/catalog"
	"encoding/binary"
	"fmt"
)

func chooseStoryMaze(dungeons catalog.Dungeons, request []byte, accepted map[uint16]bool, level byte) (catalog.Dungeon, error) {
	if len(request) != 32 {
		return catalog.Dungeon{}, fmt.Errorf("invalid current dungeon selection envelope")
	}
	id, qid := binary.LittleEndian.Uint32(request), binary.LittleEndian.Uint32(request[16:])
	var chosen *catalog.Dungeon
	for _, d := range dungeons.Dungeons {
		if d.ID == id && uint32(d.QuestID) == qid && (qid == 0 || accepted[d.QuestID]) && uint32(level) >= d.MinimumLevel {
			if chosen != nil {
				return catalog.Dungeon{}, fmt.Errorf("ambiguous source quest maze")
			}
			copy := d
			chosen = &copy
		}
	}
	if chosen == nil {
		return catalog.Dungeon{}, fmt.Errorf("no source maze matching the selected accepted quest")
	}
	return *chosen, nil
}
