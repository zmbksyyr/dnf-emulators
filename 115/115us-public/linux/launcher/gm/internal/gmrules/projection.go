package gmrules

import "encoding/json"

// ProjectDungeon reuses the rule classifier for an already parsed PVF dungeon.
// Only one dungeon's script cells are retained at a time.
func ProjectDungeon(raw []byte) (CatalogDungeon, error) {
	var row dungeonRow
	if err := json.Unmarshal(raw, &row); err != nil {
		return CatalogDungeon{}, err
	}
	return row.toCatalogDungeon(), nil
}
