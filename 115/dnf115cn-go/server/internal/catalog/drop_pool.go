package catalog

import (
	"crypto/rand"
	"dnflocal/internal/pvf"
	"encoding/json"
	"fmt"
	"math/big"
	"os"
	"sort"
	"strings"
)

type DropCandidate struct {
	ID, Weight    uint32
	Grade, Rarity int32
	// MinimumLevel is the row[1] used by the ordinary Pool filter: equipment
	// uses [minimum level]; stackable uses [grade] falling back to
	// [minimum level] (stage77 R23). Grade is retained for the legacy
	// smart-drop/free-card path so this stage does not alter that baseline.
	MinimumLevel int32
	Stackable    bool
}

func importDropEquipment(id uint32, weight uint32, s Script) (Item, DropCandidate, error) {
	kind := section(s.Cells, "[equipment type]")
	if len(kind) == 0 || kind[0].Text == "" {
		return Item{}, DropCandidate{}, fmt.Errorf("unsupported drop equipment %d", id)
	}
	k := strings.ToLower(kind[0].Text)
	switch k {
	case "[weapon]", "[coat]", "[pants]", "[shoulder]", "[waist]", "[shoes]", "[wrist]", "[amulet]", "[ring]", "[support]", "[magic stone]", "[earring]":
	default:
		return Item{}, DropCandidate{}, fmt.Errorf("unsupported drop equipment kind %d %s", id, kind[0].Text)
	}
	level := section(s.Cells, "[minimum level]")
	if len(level) != 1 || level[0].Type != 0 || level[0].Value < 0 {
		return Item{}, DropCandidate{}, fmt.Errorf("drop minimum level absent %d", id)
	}
	rarity := int32(0)
	if r := section(s.Cells, "[rarity]"); len(r) > 0 {
		if len(r) != 1 || r[0].Type != 0 || r[0].Value < 0 || r[0].Value > 8 {
			return Item{}, DropCandidate{}, fmt.Errorf("invalid drop rarity %d", id)
		}
		rarity = r[0].Value
	}
	dura := uint16(0)
	if d := section(s.Cells, "[durability]"); len(d) > 0 {
		if len(d) != 1 || d[0].Type != 0 || d[0].Value < 0 || d[0].Value > 65535 {
			return Item{}, DropCandidate{}, fmt.Errorf("invalid drop durability %d", id)
		}
		dura = uint16(d[0].Value)
	}
	grade := level[0].Value
	if g := section(s.Cells, "[grade]"); len(g) == 1 && g[0].Type == 0 {
		grade = g[0].Value
	}
	item := Item{ID: id, Source: s, Kind: kind[0].Text, MinimumLevel: level[0].Value, Durability: dura}
	return item, DropCandidate{ID: id, Weight: weight, Grade: grade, MinimumLevel: level[0].Value, Rarity: rarity, Stackable: false}, nil
}

// ImportSmartDropCandidates reads the current PVF's repeated per-level tables.
// Their creation rate is the source weight for every item retained by that
// level row; it is not converted into a guaranteed drop or a global default.
func (g *Gameplay) ImportSmartDropCandidates(a *pvf.Archive) error {
	s, e := ReadScript(a, "etc/smartdroptablebylv.etc")
	if e != nil {
		return e
	}
	raw, e := a.Tokens("list/equipment.lst")
	if e != nil {
		return e
	}
	paths, e := IndexedPaths(raw)
	if e != nil {
		return e
	}
	g.Rules[s.Path] = s
	g.SmartDropCandidates = map[uint8][]DropCandidate{}
	for start := 0; start < len(s.Cells); {
		if s.Cells[start].Type != 3 || s.Cells[start].Text != "[table]" {
			start++
			continue
		}
		end := start + 1
		for end < len(s.Cells) && !(s.Cells[end].Type == 3 && s.Cells[end].Text == "[/table]") {
			end++
		}
		if end == len(s.Cells) {
			return fmt.Errorf("smart drop table terminator missing")
		}
		cells := s.Cells[start+1 : end]
		level, rate := section(cells, "[lv]"), section(cells, "[creation rate]")
		if len(level) != 1 || len(rate) != 1 || level[0].Type != 0 || rate[0].Type != 0 || level[0].Value < 1 || level[0].Value > 200 || rate[0].Value <= 0 {
			return fmt.Errorf("invalid smart drop level row")
		}
		ids := append(append([]pvf.Token(nil), section(cells, "[smart drop item]")...), section(cells, "[drop item]")...)
		seen := map[uint32]bool{}
		for _, token := range ids {
			if token.Type != 0 || token.Value <= 0 {
				return fmt.Errorf("invalid smart drop item at level %d", level[0].Value)
			}
			id := uint32(token.Value)
			if seen[id] {
				continue
			}
			seen[id] = true
			p, ok := paths[id]
			if !ok {
				return fmt.Errorf("smart drop equipment %d missing from current index", id)
			}
			itemScript, err := ReadScript(a, p)
			if err != nil {
				return fmt.Errorf("read smart drop equipment %d: %w", id, err)
			}
			item, candidate, err := importDropEquipment(id, uint32(rate[0].Value), itemScript)
			if err != nil {
				return err
			}
			g.Items[id] = item
			g.SmartDropCandidates[uint8(level[0].Value)] = append(g.SmartDropCandidates[uint8(level[0].Value)], candidate)
		}
		start = end + 1
	}
	if len(g.SmartDropCandidates) == 0 {
		return fmt.Errorf("current smart drop table is empty")
	}
	return nil
}

func (g *Gameplay) ImportDropCandidates(path string) error {
	var audit struct {
		Source  pvf.ArchiveSnapshot
		Scripts map[uint32]Script
	}
	b, e := os.ReadFile(path)
	if e != nil {
		return e
	}
	if e = json.Unmarshal(b, &audit); e != nil {
		return e
	}
	if audit.Source.Checksum != g.Source.Checksum {
		return fmt.Errorf("drop candidate PVF mismatch")
	}
	g.DropCandidates = nil
	ids := make([]uint32, 0, len(audit.Scripts))
	for id := range audit.Scripts {
		ids = append(ids, id)
	}
	sort.Slice(ids, func(i, j int) bool { return ids[i] < ids[j] })
	for _, id := range ids {
		s := audit.Scripts[id]
		rate, grade, rarity := section(s.Cells, "[creation rate]"), section(s.Cells, "[grade]"), section(s.Cells, "[rarity]")
		if len(rate) != 1 || len(grade) != 1 || len(rarity) != 1 || rate[0].Type != 0 || grade[0].Type != 0 || rarity[0].Type != 0 || rate[0].Value <= 0 || grade[0].Value < 0 || rarity[0].Value < 0 || rarity[0].Value > 8 {
			return fmt.Errorf("invalid retained drop definition %d", id)
		}
		item := Item{ID: id, Source: s}
		kind := section(s.Cells, "[equipment type]")
		if len(kind) > 0 {
			item, candidate, err := importDropEquipment(id, uint32(rate[0].Value), s)
			if err != nil {
				continue
			}
			g.Items[id] = item
			g.DropCandidates = append(g.DropCandidates, candidate)
			continue
		} else {
			kind = section(s.Cells, "[stackable type]")
			if len(kind) == 0 {
				continue
			}
			stackLimit, validLimit := resolveSourceStackLimit(section(s.Cells, "[stack limit]"))
			if !validLimit {
				continue
			}
			item.Kind = kind[0].Text
			if item.Kind != "[waste]" && item.Kind != "[material]" {
				continue
			}
			item.Stackable = true
			item.StackLimit = stackLimit
			dropLevel := grade[0].Value
			if ml := section(s.Cells, "[minimum level]"); len(ml) == 1 && ml[0].Type == 0 && ml[0].Value >= 0 {
				if len(section(s.Cells, "[grade]")) == 0 {
					dropLevel = ml[0].Value
				}
				item.MinimumLevel = ml[0].Value
			}
			g.Items[id] = item
			g.DropCandidates = append(g.DropCandidates, DropCandidate{ID: id, Weight: uint32(rate[0].Value), Grade: grade[0].Value, MinimumLevel: dropLevel, Rarity: rarity[0].Value, Stackable: true})
			continue
		}
	}
	return nil
}
func sourceRoll(n uint64) (uint64, error) {
	if n == 0 {
		return 0, fmt.Errorf("invalid probability range")
	}
	v, e := rand.Int(rand.Reader, new(big.Int).SetUint64(n))
	if e != nil {
		return 0, e
	}
	return v.Uint64(), nil
}
func (g Gameplay) PickDrop(rule Script, level byte, rank byte, stackable bool) (uint32, error) {
	refs := section(rule.Cells, "[item drop ref table]")
	down, up := int32(-1), int32(0)
	for i := 0; i+2 < len(refs); i += 3 {
		if refs[i].Value == int32(level) {
			down, up = refs[i+1].Value, refs[i+2].Value
			break
		}
	}
	if down < 0 || up <= 0 {
		return 0, fmt.Errorf("source drop level range missing")
	}
	thresholds := section(rule.Cells, "[basis of rarity dicision]")
	if len(thresholds) != 9 && len(thresholds) != 36 {
		return 0, fmt.Errorf("source rarity table shape unknown")
	}
	offset := 0
	if len(thresholds) == 36 {
		if rank > 3 {
			return 0, fmt.Errorf("unsupported monster rank")
		}
		offset = int(rank) * 9
	}
	roll, e := sourceRoll(1000000)
	if e != nil {
		return 0, e
	}
	rarity := int32(-1)
	for i := 0; i < 9; i++ {
		if thresholds[offset+i].Type != 0 {
			return 0, fmt.Errorf("rarity threshold not integer")
		}
		if int64(roll+1) <= int64(thresholds[offset+i].Value) {
			rarity = int32(i)
			break
		}
	}
	if rarity < 0 {
		return 0, fmt.Errorf("rarity decision has no matching row")
	}
	pool := g.DropCandidates
	if !stackable && len(g.SmartDropCandidates[level]) > 0 {
		pool = g.SmartDropCandidates[level]
	}
	var candidates []DropCandidate
	var weight uint64
	for _, v := range pool {
		levelMatch := v.Grade >= int32(level)-down && v.Grade < int32(level)+up
		if !stackable && len(g.SmartDropCandidates[level]) > 0 {
			levelMatch = true // the current source row is already keyed by exact level
		}
		if v.Stackable == stackable && v.Rarity == rarity && levelMatch {
			candidates = append(candidates, v)
			weight += uint64(v.Weight)
		}
	}
	if weight == 0 {
		return 0, nil
	} //A selected rarity with no source candidate stays empty.
	want, e := sourceRoll(weight)
	if e != nil {
		return 0, e
	}
	for _, v := range candidates {
		if want < uint64(v.Weight) {
			return v.ID, nil
		}
		want -= uint64(v.Weight)
	}
	return 0, fmt.Errorf("drop weight mismatch")
}

// MonsterItems is the compatibility wrapper for the ordinary item channels.
// It uses the old non-profile Roll path and never includes the gold channel.
func (g Gameplay) MonsterItems(m Monster) ([]uint32, error) {
	rewards, e := g.RollOrdinary(m, 0, OrdinaryOptions{IncludeItems: true}, nil)
	if e != nil {
		return nil, e
	}
	items := make([]uint32, 0, len(rewards))
	for _, reward := range rewards {
		if reward.Item != 0 {
			items = append(items, reward.Item)
		}
	}
	return items, nil
}
