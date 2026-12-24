package character

import (
	"dfolauncher/gm/internal/servercompat/game/protocol"
	"dfolauncher/gm/internal/servercompat/savecontract"
	"dfolauncher/gm/internal/servercompat/storage"
	_ "embed"
	"encoding/json"
)

// Source COS hash d4654fa9a50ddd582077f5f7a0a19835ec4fb6b777f032d1a66be7f288eff67e.
// Journal nodes are ordered. Every prior node must be complete, matching
// the client's 1402cd7a0 membership check, rather than a level-only unlock.
//
//go:embed odyssey_journal_routes.json
var odysseyJournalRoutes []byte

type odysseyJournalNode struct {
	Destination [4]uint32 `json:"destination"`
	Dungeons    []uint32  `json:"dungeons"`
}

// OdysseyNextDungeon 按原版日记节点的副本顺序授权直达，不用编号加一猜路线。
// 跨城镇节点仍使用日记传送，副本内直达仅允许同一节点的紧邻下一张图。
func (s *ProgressionService) OdysseyNextDungeon(role storage.Character, from, to uint32) bool {
	if s == nil || s.Odyssey == nil || !OdysseyRole(role) || role.ConfigVersion != savecontract.Identity() {
		return false
	}
	ids, err := s.odysseyCompleted(role)
	if err != nil {
		return false
	}
	completed := map[uint32]bool{}
	for _, id := range ids {
		completed[id] = true
	}
	var nodes []odysseyJournalNode
	if json.Unmarshal(odysseyJournalRoutes, &nodes) != nil {
		return false
	}
	for _, node := range nodes {
		for i, id := range node.Dungeons {
			if !completed[id] {
				return false
			}
			if id == from {
				return i+1 < len(node.Dungeons) && node.Dungeons[i+1] == to
			}
		}
	}
	return false
}

func (s *ProgressionService) OdysseyJournalTeleport(role storage.Character, r protocol.AreaChangeRequest) bool {
	if s.Odyssey == nil || !OdysseyRole(role) || role.ConfigVersion != savecontract.Identity() || r.Flag != 5 || r.TailFlags != [2]byte{} {
		return false
	}
	ids, err := s.odysseyCompleted(role)
	if err != nil {
		return false
	}
	completed := map[uint32]bool{}
	for _, id := range ids {
		completed[id] = true
	}
	var nodes []odysseyJournalNode
	if json.Unmarshal(odysseyJournalRoutes, &nodes) != nil {
		return false
	}
	target := [4]uint32{r.Town, r.Area, uint32(r.X), uint32(r.Y)}
	for _, node := range nodes {
		if node.Destination == target {
			return true
		}
		for _, id := range node.Dungeons {
			if !completed[id] {
				return false
			}
		}
	}
	return false
}
