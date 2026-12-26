package catalog

import (
	"dnflocal/internal/pvf"
	"fmt"
	"math"
	"sort"
	"strings"
	"time"
)

var ordinaryStackableExclusions = []string{
	"cash/", "quest/", "recipe/", "temp/", "event/", "emblem/", "monstercard/", "monster card/",
}

var ordinaryEquipmentCandidateKinds = map[string]bool{
	"[weapon]": true, "[coat]": true, "[pants]": true, "[shoulder]": true,
	"[waist]": true, "[shoes]": true, "[wrist]": true, "[amulet]": true,
	"[ring]": true, "[support]": true, "[magic stone]": true, "[earring]": true,
}

func ordinaryStackableExcluded(path string) bool {
	p := strings.ToLower(strings.ReplaceAll(path, "\\", "/"))
	p = strings.TrimPrefix(p, "stackable/")
	for _, prefix := range ordinaryStackableExclusions {
		if strings.HasPrefix(p, prefix) {
			return true
		}
	}
	return false
}

func ordinarySectionTokens(cells []pvf.Token, tag string) ([]pvf.Token, bool) {
	for i := 0; i < len(cells); i++ {
		if cells[i].Type != 3 || cells[i].Text != tag {
			continue
		}
		j := i + 1
		for j < len(cells) && cells[j].Type != 3 {
			j++
		}
		return cells[i+1 : j], true
	}
	return nil, false
}

func ordinarySingleInt(cells []pvf.Token, tag string) (int64, bool, bool) {
	toks, present := ordinarySectionTokens(cells, tag)
	if !present {
		return 0, false, true
	}
	if len(toks) != 1 || toks[0].Type != 0 {
		return 0, true, false
	}
	return int64(toks[0].Value), true, true
}

func ordinaryHasLevelConstraint(cells []pvf.Token) bool {
	for _, tok := range cells {
		if tok.Type != 3 || strings.HasPrefix(tok.Text, "[/") {
			continue
		}
		lower := strings.ToLower(tok.Text)
		if !strings.Contains(lower, "level") {
			continue
		}
		switch lower {
		case "[level linear ability]", "[level section ability]", "[skill levelup]", "[skill levelup group]":
			continue
		}
		return true
	}
	return false
}

// parseGroundEquipment mirrors the old 1.1.0 full item registry acceptance
// path behind sub_140A8E060 -> sub_1412F76C0: any PVF equipment record whose
// [equipment type]/[usable job]/[minimum level]/[durability] shape is valid is
// a legal ground-drop item, independent of the narrower ordinary Pool
// whitelist/creation-rate filter. The Go shape follows PvfEquipmentRules.Read
// for the fields needed at pickup; the acceptance boundary itself is the old
// registry lookup, not the Pool candidate filter.
func parseGroundEquipment(id uint32, s Script) (Item, string) {
	cells := s.Cells
	kind, ok := ordinarySectionTokens(cells, "[equipment type]")
	if !ok || len(kind) == 0 || kind[0].Type != 6 || strings.TrimSpace(kind[0].Text) == "" {
		return Item{}, "invalid-equipment-type"
	}
	kindText := kind[0].Text
	jobs, ok := ordinarySectionTokens(cells, "[usable job]")
	if !ok || len(jobs) == 0 {
		return Item{}, "invalid-usable-job"
	}
	for _, tok := range jobs {
		if tok.Type != 6 {
			return Item{}, "invalid-usable-job"
		}
	}
	level, levelPresent, levelOK := ordinarySingleInt(cells, "[minimum level]")
	if levelPresent {
		if !levelOK || level < 0 {
			return Item{}, "invalid-minimum-level"
		}
	} else {
		lowerKind := strings.ToLower(kindText)
		switch {
		case strings.HasPrefix(lowerKind, "[artifact "):
			level = 0
		case strings.HasSuffix(lowerKind, " avatar]") && !ordinaryHasLevelConstraint(cells):
			level = 0
		case lowerKind == "[title name]" && !ordinaryHasLevelConstraint(cells):
			level = 0
		default:
			return Item{}, "invalid-minimum-level"
		}
	}
	durability, durPresent, durOK := ordinarySingleInt(cells, "[durability]")
	if durPresent {
		if !durOK || durability < 0 {
			return Item{}, "invalid-durability"
		}
		if durability > 65535 {
			return Item{}, "durability-out-of-range"
		}
	} else {
		durability = 0
	}
	if _, _, ok := ordinarySingleInt(cells, "[correction equipped level]"); !ok {
		return Item{}, "invalid-correction-level"
	}
	return Item{
		ID: id, Source: s, Kind: kindText,
		MinimumLevel: int32(level), Durability: uint16(durability),
	}, ""
}

// parseGroundStackable mirrors the old 1.1.0 stackable registry acceptance
// path (PvfStackableInventoryRules.Read shape). The old validator sub_14143BEA0
// accepts missing or zero [stack limit] with hasLimit=0 (byte32) / limit=0
// (dword36); its callers such as sub_140871C90 read the runtime global config
// field +0x53C (ShopDefaultStackLimit), whose constructor default is 1,000,000
// (see DefaultStackLimit). Missing/zero stackables therefore enter the
// registry with the old runtime default instead of being treated as unlimited,
// while a positive per-item [stack limit] remains authoritative.
func parseGroundStackable(id uint32, s Script) (Item, string) {
	cells := s.Cells
	kindToks, ok := ordinarySectionTokens(cells, "[stackable type]")
	if !ok || len(kindToks) < 2 || kindToks[0].Type != 6 || strings.TrimSpace(kindToks[0].Text) == "" {
		return Item{}, "invalid-stackable-type"
	}
	for _, tok := range kindToks[1:] {
		if tok.Type != 0 {
			return Item{}, "invalid-stackable-type"
		}
	}
	kind := kindToks[0].Text

	limits, _ := ordinarySectionTokens(cells, "[stack limit]")
	limit, ok := resolveSourceStackLimit(limits)
	if !ok {
		return Item{}, "invalid-stack-limit"
	}

	if expires, present := ordinarySectionTokens(cells, "[expiration date]"); present {
		if len(expires) != 1 || expires[0].Type != 6 {
			return Item{}, "invalid-expiration"
		}
		if _, err := time.Parse("2006-01-02 15:04:05", expires[0].Text); err != nil {
			return Item{}, "invalid-expiration"
		}
	}
	return Item{
		ID: id, Source: s, Kind: kind,
		Stackable: true, StackLimit: limit,
	}, ""
}

func ordinaryEquipmentCandidate(item Item, s Script) (DropCandidate, bool) {
	if !ordinaryEquipmentCandidateKinds[strings.ToLower(item.Kind)] {
		return DropCandidate{}, false
	}
	weight := int64(0)
	if rate, present, ok := ordinarySingleInt(s.Cells, "[creation rate]"); present {
		if !ok || rate <= 0 || rate > math.MaxUint32 {
			return DropCandidate{}, false
		}
		weight = rate
	}
	rarity := int64(0)
	if r, present, ok := ordinarySingleInt(s.Cells, "[rarity]"); present {
		if !ok || r < 0 || r > 8 {
			return DropCandidate{}, false
		}
		rarity = r
	}
	return DropCandidate{
		ID: item.ID, Weight: uint32(weight),
		Grade: item.MinimumLevel, MinimumLevel: item.MinimumLevel,
		Rarity: int32(rarity), Stackable: false,
	}, true
}

func ordinaryStackableCandidate(item Item, s Script) (DropCandidate, bool) {
	rate, present, ok := ordinarySingleInt(s.Cells, "[creation rate]")
	if !present || !ok || rate <= 0 || rate > math.MaxUint32 {
		return DropCandidate{}, false
	}
	grade := int64(0)
	if g, present, ok := ordinarySingleInt(s.Cells, "[grade]"); present {
		if !ok || g < 0 || g > 255 {
			return DropCandidate{}, false
		}
		grade = g
	} else {
		level, lp, lok := ordinarySingleInt(s.Cells, "[minimum level]")
		if !lp || !lok || level < 0 || level > 255 {
			return DropCandidate{}, false
		}
		grade = level
	}
	rarity := int64(0)
	if r, present, ok := ordinarySingleInt(s.Cells, "[rarity]"); present {
		if !ok || r < 0 || r > 8 {
			return DropCandidate{}, false
		}
		rarity = r
	}
	if _, _, ok := StackableSlotRange(item.Kind); !ok {
		return DropCandidate{}, false
	}
	return DropCandidate{
		ID: item.ID, Weight: uint32(rate),
		Grade: int32(grade), MinimumLevel: int32(grade),
		Rarity: int32(rarity), Stackable: true,
	}, true
}

func parseOrdinaryEquipment(id uint32, s Script) (Item, DropCandidate, bool) {
	item, reason := parseGroundEquipment(id, s)
	if reason != "" {
		return Item{}, DropCandidate{}, false
	}
	cand, ok := ordinaryEquipmentCandidate(item, s)
	if !ok {
		return Item{}, DropCandidate{}, false
	}
	return item, cand, true
}

func parseOrdinaryStackable(id uint32, s Script) (Item, DropCandidate, bool) {
	item, reason := parseGroundStackable(id, s)
	if reason != "" {
		return Item{}, DropCandidate{}, false
	}
	cand, ok := ordinaryStackableCandidate(item, s)
	if !ok {
		return Item{}, DropCandidate{}, false
	}
	return item, cand, true
}

func ordinaryDropSourceItemIDs(src *OrdinaryDropSources) map[uint32]bool {
	ids := map[uint32]bool{}
	if src == nil {
		return ids
	}
	for _, drops := range src.Monsters {
		for _, row := range drops {
			if row.Item != 0 {
				ids[row.Item] = true
			}
		}
	}
	for _, drops := range src.World {
		for _, row := range drops {
			if row.Item != 0 {
				ids[row.Item] = true
			}
		}
	}
	for _, drops := range src.Independent {
		for _, row := range drops {
			if row.Item != 0 {
				ids[row.Item] = true
			}
			for _, poolRow := range row.Pool {
				if poolRow.Item != 0 {
					ids[poolRow.Item] = true
				}
			}
		}
	}
	return ids
}

// ImportOrdinaryDropCandidates builds both layers needed by old 1.1.0:
//   - g.Items: base items + ordinary candidates + every item referenced by
//     DropSources (with source script), which is enough for runtime scene
//     creation and later pickup/item operations;
//   - g.DropCandidates: the narrower standard Pool source (R07/R23).
//
// During import a temporary full registry (all valid equipment/stackable
// documents) validates DropSources like old RegisteredGroundDrop, but only the
// runtime-required subset is serialized so gameplay.json stays near the
// previous size.
//
// It is intended for catalog builders; gameplay calls use the persisted file.
func (g *Gameplay) ImportOrdinaryDropCandidates(a *pvf.Archive) error {
	if g.Source.Checksum != a.Snapshot().Checksum {
		return fmt.Errorf("ordinary drop candidate PVF mismatch")
	}
	baseItems := make(map[uint32]Item, len(g.Items))
	for id, item := range g.Items {
		baseItems[id] = item
	}
	registry := make(map[uint32]Item, len(g.Items))
	for id, item := range baseItems {
		registry[id] = item
	}
	g.DropCandidates = nil
	g.groundDropReasons = map[uint32]string{}
	readIndex := func(path string) (map[uint32]string, []uint32, error) {
		raw, e := a.Tokens(path)
		if e != nil {
			return nil, nil, e
		}
		ids, e := IndexedPaths(raw)
		if e != nil {
			return nil, nil, e
		}
		ordered := make([]uint32, 0, len(ids))
		for id := range ids {
			ordered = append(ordered, id)
		}
		sort.Slice(ordered, func(i, j int) bool { return ordered[i] < ordered[j] })
		return ids, ordered, nil
	}

	equipment, order, e := readIndex("list/equipment.lst")
	if e != nil {
		return e
	}
	for _, id := range order {
		path := equipment[id]
		s, e := ReadScript(a, path)
		if e != nil {
			return fmt.Errorf("read ordinary equipment %d: %w", id, e)
		}
		item, reason := parseGroundEquipment(id, s)
		if reason != "" {
			g.groundDropReasons[id] = reason
			continue
		}
		registry[id] = item
		if cand, ok := ordinaryEquipmentCandidate(item, s); ok {
			g.DropCandidates = append(g.DropCandidates, cand)
		}
	}

	stackables, order, e := readIndex("list/stackable.lst")
	if e != nil {
		return e
	}
	for _, id := range order {
		path := stackables[id]
		s, e := ReadScript(a, path)
		if e != nil {
			return fmt.Errorf("read ordinary stackable %d: %w", id, e)
		}
		item, reason := parseGroundStackable(id, s)
		if reason != "" {
			g.groundDropReasons[id] = reason
			continue
		}
		registry[id] = item
		if ordinaryStackableExcluded(path) {
			continue
		}
		if cand, ok := ordinaryStackableCandidate(item, s); ok {
			g.DropCandidates = append(g.DropCandidates, cand)
		}
	}
	g.Items = registry
	if err := g.ImportOrdinaryDropSources(a); err != nil {
		return err
	}
	// Keep only what runtime needs: base items, standard Pool candidates and
	// items actually referenced by DropSources. The rest of the full registry
	// was needed solely to validate RegisteredGroundDrop during import.
	referenced := ordinaryDropSourceItemIDs(g.DropSources)
	kept := make(map[uint32]Item, len(baseItems)+len(g.DropCandidates)+len(referenced))
	for id, item := range baseItems {
		kept[id] = item
	}
	for _, cand := range g.DropCandidates {
		if item, ok := registry[cand.ID]; ok {
			kept[cand.ID] = item
		}
	}
	for id := range referenced {
		if item, ok := registry[id]; ok {
			kept[id] = item
		}
	}
	g.Items = kept
	return nil
}
