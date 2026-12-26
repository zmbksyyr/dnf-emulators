package catalog

import (
	"dnflocal/internal/pvf"
	"encoding/json"
	"fmt"
	"math"
	"os"
	"path"
	"strings"
)

type Item struct {
	ID           uint32
	Source       Script
	Kind         string
	Durability   uint16
	MinimumLevel int32
	Stackable    bool
	StackLimit   uint32
}
type DirectDrop struct {
	Item uint32
	Rate int32
}
type MonsterDefinition struct {
	Pending      []string `json:",omitempty"`
	ID           uint32
	Source       Script
	LastAction   *Script
	Drops        []DirectDrop
	TutorialItem uint32
}
type Gameplay struct {
	DropCandidates       []DropCandidate           `json:",omitempty"`
	SmartDropCandidates  map[uint8][]DropCandidate `json:",omitempty"`
	DropSources          *OrdinaryDropSources      `json:",omitempty"`
	TutorialRewards      map[uint32]TutorialReward
	RoomRewards          map[uint32][]uint32
	Source               pvf.ArchiveSnapshot
	Rules                map[string]Script
	Monsters             map[uint32]MonsterDefinition
	Items                map[uint32]Item
	ExperienceThresholds []uint64
	MonsterExperience    map[uint16]uint64

	// groundDropReasons caches why an indexed equipment/stackable entry could
	// not enter the full ground-drop registry. It is populated by
	// ImportOrdinaryDropCandidates and consumed while building DropSources; it
	// is intentionally not serialized.
	groundDropReasons map[uint32]string
}

func ImportGameplay(a *pvf.Archive, d Dungeons) (Gameplay, error) {
	g := Gameplay{Source: a.Snapshot(), Rules: map[string]Script{}, Monsters: map[uint32]MonsterDefinition{}, Items: map[uint32]Item{}, MonsterExperience: map[uint16]uint64{}}
	for _, p := range []string{"character/exptable.tbl", "monster/monsterexp.tbl", "etc/sptable.etc", "etc/(r)serverparameter.etc", "etc/itemdropinfo_monseter.etc", "etc/itemdropinfo_common.etc", "etc/itemdropinfo_control.etc", "etc/dungeonbossdrop.etc", "etc/itemdropinfo_clearreward.etc"} {
		s, e := ReadScript(a, p)
		if e != nil {
			return g, e
		}
		g.Rules[p] = s
	}
	exp := g.Rules["character/exptable.tbl"].Cells
	for i := 0; i < len(exp); i++ {
		t := exp[i]
		var v uint64
		switch t.Type {
		case 0:
			if t.Value < 0 {
				return g, fmt.Errorf("negative experience threshold")
			}
			v = uint64(t.Value)
		case 9:
			if i+1 == len(exp) || exp[i+1].Type != 9 {
				return g, fmt.Errorf("unpaired 64-bit threshold")
			}
			v = uint64(uint32(t.Value))<<32 | uint64(uint32(exp[i+1].Value))
			i++
		default:
			return g, fmt.Errorf("unexpected experience token")
		}
		if v == 0 || len(g.ExperienceThresholds) > 0 && v <= g.ExperienceThresholds[len(g.ExperienceThresholds)-1] {
			return g, fmt.Errorf("nonmonotone thresholds")
		}
		g.ExperienceThresholds = append(g.ExperienceThresholds, v)
	}
	exp = g.Rules["monster/monsterexp.tbl"].Cells
	curve, e := parseMonsterExperienceCurve(exp)
	if e != nil {
		return g, e
	}
	g.MonsterExperience = curve
	raw, e := a.Tokens("list/monster.lst")
	if e != nil {
		return g, e
	}
	monsters, e := IndexedPaths(raw)
	if e != nil {
		return g, e
	}
	raw, e = a.Tokens("list/equipment.lst")
	if e != nil {
		return g, e
	}
	equipment, e := IndexedPaths(raw)
	if e != nil {
		return g, e
	}
	raw, e = a.Tokens("list/stackable.lst")
	if e != nil {
		return g, e
	}
	stackables, e := IndexedPaths(raw)
	if e != nil {
		return g, e
	}
	for _, dungeon := range d.Dungeons {
		for _, room := range dungeon.Rooms {
			for _, m := range room.Monsters {
				if _, ok := g.Monsters[m.Template]; ok {
					continue
				}
				p, ok := monsters[m.Template]
				if !ok {
					return g, fmt.Errorf("monster missing from source index")
				}
				s, e := ReadScript(a, p)
				if e != nil {
					return g, e
				}
				def := MonsterDefinition{ID: m.Template, Source: s}
				item := section(s.Cells, "[item]")
				if len(item)%2 != 0 {
					return g, fmt.Errorf("unsupported direct monster items")
				}
				for i := 0; i < len(item); i += 2 {
					if item[i].Type != 0 || item[i+1].Type != 0 || item[i].Value <= 0 || item[i+1].Value < 0 {
						return g, fmt.Errorf("invalid direct monster drop")
					}
					def.Drops = append(def.Drops, DirectDrop{uint32(item[i].Value), item[i+1].Value})
				}
				act := section(s.Cells, "[last action]")
				if len(act) == 1 && act[0].Type == 6 {
					p := path.Join(path.Dir(strings.ReplaceAll(s.Path, "\\", "/")), strings.ReplaceAll(act[0].Text, "\\", "/"))
					if _, exists := a.FindFile(p); !exists {
						// Some current PVF monsters retain a missing .h last-action
						// reference. Preserve that gap; direct drops remain usable.
						def.Pending = append(def.Pending, "missing last action: "+p)
					} else {
						action, e := ReadScript(a, p)
						if e != nil {
							return g, e
						}
						def.LastAction = &action
						item := section(action.Cells, "[ITEM DROP TUTORIAL]")
						if len(item) == 1 && item[0].Type == 0 && item[0].Value > 0 {
							def.TutorialItem = uint32(item[0].Value)
						}
					}
				}
				for _, drop := range def.Drops {
					if _, ok := g.Items[drop.Item]; ok {
						continue
					}
					p, ok := equipment[drop.Item]
					if !ok {
						if p, found := stackables[drop.Item]; found {
							script, e := ResolveScript(a, p)
							if e != nil {
								return g, e
							}
							kind := section(script.Cells, "[stackable type]")
							if len(kind) < 1 || kind[0].Type != 6 {
								return g, fmt.Errorf("unknown stackable kind")
							}
							// 直掉物能不能入库,取决于它的种类有没有已取证的背包页——与
							// 奖励/拾取读同一份规则(catalog.StackableSlotRange)。没有页
							// 的种类宁可整条不入库并在 Pending 里留证,也不塞进错页:错页
							// 会让客户端拒绝整个背包。
							if _, _, ok := StackableSlotRange(kind[0].Text); !ok {
								def.Pending = append(def.Pending, fmt.Sprintf("direct drop %d kind %q has no sourced bag page", drop.Item, kind[0].Text))
								continue
							}
							// 缺省或零 [stack limit] 在旧端 1.1.0 由 sub_14143BEA0
							// 置 hasLimit=0，调用方回退全局配置 +0x53C=1,000,000
							// (ShopDefaultStackLimit, DefaultStackLimit)。正值按
							// 物品自身来源上限保留；畸形值仍留证不落库。
							stackLimit, validLimit := resolveSourceStackLimit(section(script.Cells, "[stack limit]"))
							if !validLimit {
								def.Pending = append(def.Pending, fmt.Sprintf("direct drop %d has invalid source stack limit", drop.Item))
								continue
							}
							g.Items[drop.Item] = Item{ID: drop.Item, Source: script, Kind: kind[0].Text, Stackable: true, StackLimit: stackLimit}
							continue
						}
						return g, fmt.Errorf("direct drop type not imported: %d", drop.Item)
					}
					s, e := ReadScript(a, p)
					if e != nil {
						return g, e
					}
					kind := section(s.Cells, "[equipment type]")
					if len(kind) == 0 || kind[0].Type != 6 {
						return g, fmt.Errorf("item equipment type missing")
					}
					v := Item{ID: drop.Item, Source: s, Kind: kind[0].Text}
					lv := section(s.Cells, "[minimum level]")
					if len(lv) != 1 || lv[0].Type != 0 {
						return g, fmt.Errorf("item level missing")
					}
					v.MinimumLevel = lv[0].Value
					dura := section(s.Cells, "[durability]")
					if len(dura) == 1 && dura[0].Type == 0 && dura[0].Value >= 0 && dura[0].Value <= 65535 {
						v.Durability = uint16(dura[0].Value)
					} else if v.Kind != "[ring]" && v.Kind != "[wrist]" && v.Kind != "[amulet]" {
						return g, fmt.Errorf("item durability missing")
					}
					g.Items[v.ID] = v
				}
				// 没能落库的直掉物不能留在怪物身上:拾取路径会拿每个模板号回查
				// g.Items,留下的那条会在副本中途报错,把整次击杀变成一次失败。
				kept := def.Drops[:0]
				for _, drop := range def.Drops {
					if _, ok := g.Items[drop.Item]; ok {
						kept = append(kept, drop)
					}
				}
				def.Drops = kept
				g.Monsters[def.ID] = def
			}
		}
	}
	return g, nil
}
func LoadGameplay(p, source string) (Gameplay, error) {
	var g Gameplay
	b, e := os.ReadFile(p)
	if e != nil {
		return g, e
	}
	if e = json.Unmarshal(b, &g); e != nil {
		return g, e
	}
	if g.Source.Checksum != source || len(g.ExperienceThresholds) == 0 {
		return g, fmt.Errorf("gameplay source mismatch")
	}
	return g, nil
}

func (g *Gameplay) ImportInitialEquipment(a *pvf.Archive, c Starter) error {
	raw, e := a.Tokens("list/equipment.lst")
	if e != nil {
		return e
	}
	index, e := IndexedPaths(raw)
	if e != nil {
		return e
	}
	for _, p := range c.Professions {
		for _, branch := range p.Branches {
			for _, id := range branch.Equipment {
				if id == 0 {
					continue
				}
				if _, ok := g.Items[id]; ok {
					continue
				}
				path, ok := index[id]
				if !ok {
					return fmt.Errorf("initial item absent from source index: %d", id)
				}
				s, e := ReadScript(a, path)
				if e != nil {
					return e
				}
				kind, level := section(s.Cells, "[equipment type]"), section(s.Cells, "[minimum level]")
				if len(kind) == 0 || kind[0].Type != 6 || len(level) != 1 || level[0].Type != 0 {
					return fmt.Errorf("invalid initial equipment definition %d", id)
				}
				item := Item{ID: id, Source: s, Kind: kind[0].Text, MinimumLevel: level[0].Value}
				dura := section(s.Cells, "[durability]")
				if len(dura) != 1 || dura[0].Type != 0 || dura[0].Value < 0 || dura[0].Value > 65535 {
					return fmt.Errorf("missing initial equipment durability %d", id)
				}
				item.Durability = uint16(dura[0].Value)
				g.Items[id] = item
			}
		}
	}
	return nil
}

func (g Gameplay) Level(xp uint64) byte {
	level := 1
	for _, v := range g.ExperienceThresholds {
		if xp < v {
			break
		}
		level++
	}
	if level > 255 {
		level = 255
	}
	return byte(level)
}

// ExperienceForLevel is the inverse of Level: the first total at which Level
// reports that level. Arad Odyssey grants levels instead of experience
// ([disable exp] is set on every odyssey dungeon), so the server has to place
// the character at the source's level and let the existing level read-back
// announce it. Level 1 is the starting level and needs no source threshold.
func (g Gameplay) ExperienceForLevel(level byte) uint64 {
	if level < 2 || len(g.ExperienceThresholds) == 0 {
		return 0
	}
	index := int(level) - 2
	if index >= len(g.ExperienceThresholds) {
		index = len(g.ExperienceThresholds) - 1
	}
	return g.ExperienceThresholds[index]
}

func parseMonsterExperienceCurve(cells []pvf.Token) (map[uint16]uint64, error) {
	if len(cells) != 600 {
		return nil, fmt.Errorf("invalid monster experience table")
	}
	out := make(map[uint16]uint64, 300)
	for i := 0; i < 300; i++ {
		a, b := cells[i*2], cells[i*2+1]
		if a.Type != 0 || b.Type != 0 || int64(a.Value) != int64(i+1) || b.Value <= 0 {
			return nil, fmt.Errorf("invalid monster experience row %d", i+1)
		}
		out[uint16(i+1)] = uint64(b.Value)
	}
	return out, nil
}

func (g Gameplay) MonsterXP(m Monster) (uint64, error) {
	base := g.OrdinaryExperience(m.Level)
	if base == 0 {
		return 0, fmt.Errorf("monster level absent from experience table")
	}
	rate := func(tag string, index int) (float64, error) {
		a := section(g.Rules["etc/(r)serverparameter.etc"].Cells, tag)
		if index >= len(a) {
			return 0, fmt.Errorf("missing source %s", tag)
		}
		t := a[index]
		v := float64(t.Value)
		if t.Type == 2 {
			v = float64(t.Number)
		} else if t.Type != 0 {
			return 0, fmt.Errorf("invalid source rate")
		}
		if v < 0 || math.IsNaN(v) || math.IsInf(v, 0) {
			return 0, fmt.Errorf("invalid source rate")
		}
		return v, nil
	}
	monster, e := rate("[monster exp bonusrate]", 0)
	if e != nil {
		return 0, e
	}
	difficulty, e := rate("[dungeon difficulty exp bonusrate]", 0)
	if e != nil {
		return 0, e
	}
	// Rates are native float32 script cells; preserve single-precision
	// multiplication before integer truncation (30 * 1.3f is 39).
	return uint64(float32(base) * float32(monster) * float32(difficulty)), nil
}
