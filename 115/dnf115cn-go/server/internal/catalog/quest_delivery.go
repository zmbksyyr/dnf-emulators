package catalog

import "fmt"

type QuestMaterial struct{ Template, Amount uint32 }

// Current PVF seek n meet npc: (item,count)* followed by the target NPC.
func QuestDelivery(d QuestDefinition) ([]QuestMaterial, uint32, error) {
	c := d.ObjectiveCells
	end := len(c)
	var npc uint32
	switch d.Kind {
	case "[seek n meet npc]":
		if len(c) < 3 || len(c)%2 != 1 {
			return nil, 0, fmt.Errorf("invalid delivery objective")
		}
		end--
		npc = uint32(c[end].Value)
	case "[seeking]":
		if len(c) < 2 || len(c)%2 != 0 {
			return nil, 0, fmt.Errorf("invalid seeking objective")
		}
		// -1 complete-NPC is a remote completion: there is no NPC suffix.
		if n := firstQuestInt(d.Script.Cells, "[complete npc index]", -1); n >= 0 {
			npc = uint32(n)
		}
	default:
		return nil, 0, fmt.Errorf("not a sourced delivery objective")
	}
	for _, v := range c {
		if v.Type != 0 || v.Value <= 0 {
			return nil, 0, fmt.Errorf("invalid delivery condition")
		}
	}
	var out []QuestMaterial
	seen := map[uint32]bool{}
	for i := 0; i < end; i += 2 {
		id := uint32(c[i].Value)
		if seen[id] {
			return nil, 0, fmt.Errorf("duplicate delivery material")
		}
		seen[id] = true
		out = append(out, QuestMaterial{id, uint32(c[i+1].Value)})
	}
	return out, npc, nil
}
