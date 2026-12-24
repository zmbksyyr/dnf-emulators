package catalog

import "fmt"

// AlternativeMaterials returns only the directional substitutions declared by
// the charged material's native script. Binding or adjacent IDs do not imply
// interchangeability. Client 145ad9d10 appends this list after the original ID.
func (c LootCatalog) AlternativeMaterials(template uint32) ([]uint32, error) {
	if template == 0 {
		return nil, nil
	}
	script, err := c.ItemScript(template)
	if err != nil {
		return nil, err
	}
	if c.Items[template].Kind != "stackable" {
		return nil, fmt.Errorf("material %d is not stackable", template)
	}
	if c.HasRuntimeDetails() && (script.Path == "" || script.SHA256 == "" || len(script.Cells) == 0) {
		return nil, fmt.Errorf("material %d has no native script", template)
	}
	seen := map[uint32]bool{template: true}
	var out []uint32
	for _, token := range sectionCells(script.Cells, "[alternative materials]") {
		if token.Type != 0 || token.Value <= 0 {
			return nil, fmt.Errorf("invalid alternative material in %s", script.Path)
		}
		id := uint32(token.Value)
		if c.Items[id].Kind != "stackable" {
			return nil, fmt.Errorf("alternative material %d absent from native index", id)
		}
		if !seen[id] {
			out = append(out, id)
			seen[id] = true
		}
	}
	return out, nil
}
