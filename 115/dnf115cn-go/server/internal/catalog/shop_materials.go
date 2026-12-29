package catalog

import "fmt"

// Current ItemBuyConfirmWindow146b8a680 reads item [need material] pairs.
// Alternate/compound prices cannot be flattened into ordinary AND costs.
func ShopMaterialCost(s Script) ([]QuestMaterial, error) {
	for _, tag := range []string{"[compound need material info]", "[variable need material]"} {
		if len(section(s.Cells, tag)) > 0 {
			return nil, fmt.Errorf("conditional exchange rule unresolved")
		}
	}
	rows := section(s.Cells, "[need material]")
	if len(rows)%2 != 0 {
		return nil, fmt.Errorf("unpaired shop material")
	}
	var out []QuestMaterial
	seen := map[uint32]bool{}
	for i := 0; i < len(rows); i += 2 {
		a, b := rows[i], rows[i+1]
		if a.Type != 0 || b.Type != 0 || a.Value <= 0 || b.Value <= 0 || seen[uint32(a.Value)] {
			return nil, fmt.Errorf("invalid shop material pair")
		}
		seen[uint32(a.Value)] = true
		out = append(out, QuestMaterial{Template: uint32(a.Value), Amount: uint32(b.Value)})
	}
	return out, nil
}
