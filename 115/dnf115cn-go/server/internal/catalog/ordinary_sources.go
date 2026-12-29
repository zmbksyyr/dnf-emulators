package catalog

import (
	"dnflocal/internal/pvf"
	"fmt"
	"math"
	"sort"
	"strings"
)

// OrdinaryWeightedDrop is one [itemId, weight] row from the old 1.1.0
// DropSources pools. Weight is kept even when the item id did not resolve
// (Item == 0), matching PvfGameContent.Pairs/RegisteredGroundDrop and
// PvfMonsterDrops.Choose: a missing row still contributes to the pool sum.
type OrdinaryWeightedDrop struct {
	Item   uint32
	Weight int64
}

// OrdinaryIndependentDrop mirrors PvfMonsterDrops.Independent.
type OrdinaryIndependentDrop struct {
	Type             int
	Item             uint32
	Probabilities    [5]int
	Counts           [5]int
	MinimumLevel     int
	MaximumLevel     int
	Difficulty       int
	Pool             []OrdinaryWeightedDrop `json:",omitempty"`
	ExcludedDungeons []int                  `json:",omitempty"`
}

// OrdinaryDropSources stores the G3 DropSources catalog:
// Monsters (monster [item] pools), Independent (etc/independent_drop*.etc)
// and World (etc/worlddrop.etc). The R23 Stackables list is already carried by
// Gameplay.DropCandidates (Stackable == true), so it is not duplicated here.
type OrdinaryDropSources struct {
	Monsters          map[uint32][]OrdinaryWeightedDrop    `json:",omitempty"`
	Independent       map[uint32][]OrdinaryIndependentDrop `json:",omitempty"`
	World             map[int][]OrdinaryWeightedDrop       `json:",omitempty"`
	MissingReferences []string                             `json:",omitempty"`
	// ReplacementRules records old 1.1.0's "challenge-replacement:<excluded>"
	// strings. The old code put these markers into the same diagnostic set
	// (sub_140A83460), but they are parsed [replace list] rules, not missing
	// item references, so Go keeps them separate from MissingReferences.
	ReplacementRules []string `json:",omitempty"`
}

func ordinaryIndexedPaths(a *pvf.Archive, path string) (map[uint32]string, error) {
	raw, err := a.Tokens(path)
	if err != nil {
		return nil, err
	}
	return IndexedPaths(raw)
}

// ordinaryBlocks mirrors PvfGameContent.Blocks: a Type 3 token starts a block
// whose Values are all following non-Type-3 tokens up to the next tag.
func ordinaryBlocks(cells []pvf.Token) []struct {
	Tag    string
	Values []pvf.Token
} {
	var out []struct {
		Tag    string
		Values []pvf.Token
	}
	for i := 0; i < len(cells); i++ {
		if cells[i].Type != 3 {
			continue
		}
		tag := cells[i].Text
		vals := make([]pvf.Token, 0)
		for i+1 < len(cells) && cells[i+1].Type != 3 {
			i++
			vals = append(vals, cells[i])
		}
		out = append(out, struct {
			Tag    string
			Values []pvf.Token
		}{Tag: tag, Values: vals})
	}
	return out
}

func ordinaryDropInteger(tokens []pvf.Token, pos *int) (int64, error) {
	if *pos >= len(tokens) || tokens[*pos].Type != 0 {
		return 0, fmt.Errorf("Missing drop integer")
	}
	v := int64(tokens[*pos].Value)
	(*pos)++
	return v, nil
}

// ordinaryDropBlock finds the first tag and returns the tokens strictly
// between its opening tag and the matching closing [/tag] token.
func ordinaryDropBlock(tokens []pvf.Token, tag string) ([]pvf.Token, error) {
	i := -1
	for k, t := range tokens {
		if t.Type == 3 && t.Text == tag {
			i = k
			break
		}
	}
	if i < 0 {
		return nil, fmt.Errorf("Missing drop block %s", tag)
	}
	return ordinaryDropBlockAt(tokens, &i, tag)
}

func ordinaryDropBlockAt(tokens []pvf.Token, i *int, tag string) ([]pvf.Token, error) {
	if *i >= len(tokens) || tokens[*i].Text != tag {
		return nil, fmt.Errorf("Missing drop block %s", tag)
	}
	(*i)++
	end := "[/" + tag[1:]
	start := *i
	for *i < len(tokens) && tokens[*i].Text != end {
		*i++
	}
	if *i == len(tokens) {
		return nil, fmt.Errorf("Unclosed drop block %s", tag)
	}
	out := tokens[start:*i]
	(*i)++
	return out, nil
}

func ordinaryParsePairs(tokens []pvf.Token, origin string, registered func(int64, string) uint32) ([]OrdinaryWeightedDrop, error) {
	if len(tokens)%2 != 0 {
		return nil, fmt.Errorf("Malformed drop pool: %s", origin)
	}
	var out []OrdinaryWeightedDrop
	for k := 0; k < len(tokens); k += 2 {
		if tokens[k].Type != 0 || tokens[k+1].Type != 0 {
			return nil, fmt.Errorf("Malformed drop pool: %s", origin)
		}
		weight := int64(tokens[k+1].Value)
		if weight <= 0 {
			continue
		}
		out = append(out, OrdinaryWeightedDrop{Item: registered(int64(tokens[k].Value), origin), Weight: weight})
	}
	return out, nil
}

func ordinaryParseMonsterPools(cells []pvf.Token, origin string, registered func(int64, string) uint32) ([]OrdinaryWeightedDrop, error) {
	var rows []OrdinaryWeightedDrop
	for _, b := range ordinaryBlocks(cells) {
		if b.Tag != "[item]" {
			continue
		}
		p, err := ordinaryParsePairs(b.Values, origin, registered)
		if err != nil {
			return nil, err
		}
		rows = append(rows, p...)
	}
	return rows, nil
}

func ordinaryParseWorld(vals []pvf.Token, registered func(int64, string) uint32) (map[int][]OrdinaryWeightedDrop, error) {
	out := map[int][]OrdinaryWeightedDrop{}
	pos := 0
	for pos < len(vals) {
		key, err := ordinaryDropInteger(vals, &pos)
		if err != nil {
			return nil, err
		}
		mode, err := ordinaryDropInteger(vals, &pos)
		if err != nil {
			return nil, err
		}
		if mode != 0 {
			return nil, fmt.Errorf("Unverified world drop mode")
		}
		var pool []OrdinaryWeightedDrop
		for {
			itemID, err := ordinaryDropInteger(vals, &pos)
			if err != nil {
				return nil, err
			}
			if itemID == -1 {
				break
			}
			weight, err := ordinaryDropInteger(vals, &pos)
			if err != nil {
				return nil, err
			}
			if weight > 0 {
				pool = append(pool, OrdinaryWeightedDrop{Item: registered(itemID, "worlddrop"), Weight: weight})
			}
		}
		if len(pool) > 0 {
			if key < math.MinInt32 || key > math.MaxInt32 {
				return nil, fmt.Errorf("world drop key out of range")
			}
			k := int(key)
			if _, exists := out[k]; exists {
				return nil, fmt.Errorf("duplicate world drop key: %d", k)
			}
			out[k] = pool
		}
	}
	return out, nil
}

func ordinaryParseIndependent(block []pvf.Token, path string, registered func(int64, string) uint32, addReplacement func(string)) (map[uint32][]OrdinaryIndependentDrop, error) {
	out := map[uint32][]OrdinaryIndependentDrop{}
	ipos := 0
	for ipos < len(block) {
		var raw [17]int
		for k := range raw {
			v, err := ordinaryDropInteger(block, &ipos)
			if err != nil {
				return nil, err
			}
			if v < math.MinInt32 || v > math.MaxInt32 {
				return nil, fmt.Errorf("independent drop integer out of range")
			}
			raw[k] = int(v)
		}
		form := raw[16]
		validForm := form == 0 || form == 1 || form == 3 || form == 4 || form == 5
		if raw[0] != 0 && raw[0] != 1 || !validForm {
			return nil, fmt.Errorf("Unverified independent drop form in %s", path)
		}
		for k := 3; k <= 12; k++ {
			if raw[k] < 0 {
				return nil, fmt.Errorf("Unverified independent drop form in %s", path)
			}
		}
		var pool []OrdinaryWeightedDrop
		if form == 1 || form == 4 || form == 5 {
			listVals, err := ordinaryDropBlockAt(block, &ipos, "[list]")
			if err != nil {
				return nil, err
			}
			pool, err = ordinaryParsePairs(listVals, path, registered)
			if err != nil {
				return nil, err
			}
		}
		var excluded []int
		for ipos < len(block) && block[ipos].Type == 3 && block[ipos].Text == "[replace list]" {
			replaceVals, err := ordinaryDropBlockAt(block, &ipos, "[replace list]")
			if err != nil {
				return nil, err
			}
			if len(replaceVals) < 2 || replaceVals[0].Type != 3 || replaceVals[0].Text != "[dungeon condition]" {
				return nil, fmt.Errorf("Unknown independent replacement condition")
			}
			rpos := 1
			count, err := ordinaryDropInteger(replaceVals, &rpos)
			if err != nil {
				return nil, err
			}
			if count <= 0 || count > int64(len(replaceVals)-rpos) {
				return nil, fmt.Errorf("Invalid replacement dungeon count")
			}
			for k := int64(0); k < count; k++ {
				v, err := ordinaryDropInteger(replaceVals, &rpos)
				if err != nil {
					return nil, err
				}
				if v < math.MinInt32 || v > math.MaxInt32 {
					return nil, fmt.Errorf("independent replacement dungeon out of range")
				}
				excluded = append(excluded, int(v))
			}
			parts := make([]string, len(excluded))
			for k, v := range excluded {
				parts[k] = fmt.Sprint(v)
			}
			if addReplacement != nil {
				addReplacement("challenge-replacement:" + strings.Join(parts, ","))
			}
		}
		item := registered(int64(raw[2]), path)
		if raw[1] < 0 {
			return nil, fmt.Errorf("independent monster key out of range in %s", path)
		}
		key := uint32(raw[1])
		entry := OrdinaryIndependentDrop{
			Type:             raw[0],
			Item:             item,
			MinimumLevel:     raw[13],
			MaximumLevel:     raw[14],
			Difficulty:       raw[15],
			Pool:             pool,
			ExcludedDungeons: excluded,
		}
		copy(entry.Probabilities[:], raw[3:8])
		copy(entry.Counts[:], raw[8:13])
		out[key] = append(out[key], entry)
	}
	return out, nil
}

func (g *Gameplay) ordinaryDropSources(a *pvf.Archive, monsters map[uint32]string) (*OrdinaryDropSources, error) {
	src := &OrdinaryDropSources{
		Monsters:    map[uint32][]OrdinaryWeightedDrop{},
		Independent: map[uint32][]OrdinaryIndependentDrop{},
		World:       map[int][]OrdinaryWeightedDrop{},
	}
	missing := map[string]struct{}{}
	replacements := map[string]struct{}{}
	addMissing := func(s string) { missing[s] = struct{}{} }
	addReplacement := func(s string) { replacements[s] = struct{}{} }
	var groundEq, groundSt map[uint32]string
	var groundIndexLoaded bool
	var groundIndexErr error
	loadGroundIndexes := func() {
		if groundIndexLoaded {
			return
		}
		groundIndexLoaded = true
		groundEq, groundIndexErr = ordinaryIndexedPaths(a, "list/equipment.lst")
		if groundIndexErr != nil {
			return
		}
		groundSt, groundIndexErr = ordinaryIndexedPaths(a, "list/stackable.lst")
	}
	missingReason := func(id uint32) string {
		if reason := g.groundDropReasons[id]; reason != "" {
			return reason
		}
		loadGroundIndexes()
		if groundIndexErr != nil {
			return "index-error"
		}
		if path, ok := groundEq[id]; ok {
			s, err := ReadScript(a, path)
			if err != nil {
				return "script-read-error"
			}
			_, reason := parseGroundEquipment(id, s)
			if reason != "" {
				return reason
			}
			return "not-imported-equipment"
		}
		if path, ok := groundSt[id]; ok {
			s, err := ReadScript(a, path)
			if err != nil {
				return "script-read-error"
			}
			_, reason := parseGroundStackable(id, s)
			if reason != "" {
				return reason
			}
			return "not-imported-stackable"
		}
		return "not-in-index"
	}
	registered := func(id int64, origin string) uint32 {
		if id == 0 {
			return 0
		}
		if id < 0 || id > math.MaxUint32 {
			addMissing(fmt.Sprintf("%s:item:%d:invalid-id", origin, id))
			return 0
		}
		v := uint32(id)
		if _, ok := g.Items[v]; ok {
			return v
		}
		addMissing(fmt.Sprintf("%s:item:%d:%s", origin, v, missingReason(v)))
		return 0
	}

	// Monsters: every monster script's complete set of [item] blocks.
	monsterIDs := make([]uint32, 0, len(monsters))
	for id := range monsters {
		monsterIDs = append(monsterIDs, id)
	}
	sort.Slice(monsterIDs, func(i, j int) bool { return monsterIDs[i] < monsterIDs[j] })
	for _, id := range monsterIDs {
		path := monsters[id]
		s, err := ReadScript(a, path)
		if err != nil {
			addMissing("monster-script:" + path)
			continue
		}
		rows, err := ordinaryParseMonsterPools(s.Cells, path, registered)
		if err != nil {
			return nil, err
		}
		if len(rows) != 0 {
			if _, exists := src.Monsters[id]; exists {
				return nil, fmt.Errorf("duplicate monster drop pool: %d", id)
			}
			src.Monsters[id] = rows
		}
	}

	// World: the unique [world drop] block.
	worldScript, err := ReadScript(a, "etc/worlddrop.etc")
	if err != nil {
		return nil, err
	}
	var worldVals []pvf.Token
	worldCount := 0
	for _, b := range ordinaryBlocks(worldScript.Cells) {
		if b.Tag == "[world drop]" {
			worldVals = b.Values
			worldCount++
		}
	}
	if worldCount != 1 {
		return nil, fmt.Errorf("world drop block count %d", worldCount)
	}
	src.World, err = ordinaryParseWorld(worldVals, registered)
	if err != nil {
		return nil, err
	}

	// Independent: both etc/independent_drop.etc and
	// etc/independent_drop_card.etc are cumulative by monster key.
	for _, path := range []string{"etc/independent_drop.etc", "etc/independent_drop_card.etc"} {
		s, err := ReadScript(a, path)
		if err != nil {
			return nil, err
		}
		block, err := ordinaryDropBlock(s.Cells, "[independent drop]")
		if err != nil {
			return nil, err
		}
		parsed, err := ordinaryParseIndependent(block, path, registered, addReplacement)
		if err != nil {
			return nil, err
		}
		for key, entries := range parsed {
			src.Independent[key] = append(src.Independent[key], entries...)
		}
	}

	src.MissingReferences = make([]string, 0, len(missing))
	for s := range missing {
		src.MissingReferences = append(src.MissingReferences, s)
	}
	sort.Strings(src.MissingReferences)
	src.ReplacementRules = make([]string, 0, len(replacements))
	for s := range replacements {
		src.ReplacementRules = append(src.ReplacementRules, s)
	}
	sort.Strings(src.ReplacementRules)
	return src, nil
}

// ImportOrdinaryDropSources builds G3 DropSources from the retained PVF
// indexes and the item catalog already present on Gameplay (normally after
// ImportOrdinaryDropCandidates/ImportGameplay definitions have populated
// Items). Missing registered item ids keep their weight with Item == 0 and are
// recorded in MissingReferences, matching the old Pairs/registered behavior.
func (g *Gameplay) ImportOrdinaryDropSources(a *pvf.Archive) error {
	if g.Source.Checksum != a.Snapshot().Checksum {
		return fmt.Errorf("ordinary drop source PVF mismatch")
	}
	monsters, err := ordinaryIndexedPaths(a, "list/monster.lst")
	if err != nil {
		return err
	}
	src, err := g.ordinaryDropSources(a, monsters)
	if err != nil {
		return err
	}
	g.DropSources = src
	return nil
}
