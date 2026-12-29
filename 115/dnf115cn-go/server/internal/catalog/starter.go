// Package catalog projects gameplay data from retained current-client PVF cells.
package catalog

import (
	"crypto/sha256"
	"dnflocal/internal/pvf"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"os"
	"strings"
)

type Script struct {
	Path   string      `json:"path"`
	SHA256 string      `json:"sha256"`
	Cells  []pvf.Token `json:"cells"`
}
type Skill struct {
	ID        uint16 `json:"id"`
	Level     byte   `json:"level"`
	Condition int32  `json:"condition"`
}
type Profession struct {
	ID               byte                 `json:"id"`
	Job              string               `json:"job"`
	Source           Script               `json:"source"`
	Attributes       map[string]float32   `json:"attributes"`
	Skills           []Skill              `json:"skills"`
	EquipmentColumns map[string][6]uint32 `json:"equipment_columns"`
	SkillDefinitions map[uint16]Script    `json:"skill_definitions,omitempty"`
	Branches         []InitialBranch      `json:"initial_branches"`
}
type InitialBranch struct {
	Index     byte              `json:"index"`
	SourceTag string            `json:"source_tag"`
	Skills    []Skill           `json:"skills"`
	Equipment map[string]uint32 `json:"equipment"`
}
type Starter struct {
	LegacyTutorials map[string]Tutorial `json:"legacy_tutorials,omitempty"`
	Source          pvf.ArchiveSnapshot `json:"source"`
	Professions     []Profession        `json:"professions"`
	TutorialScript  Script              `json:"tutorial_script"`
}

func ReadScript(a *pvf.Archive, path string) (Script, error) {
	cells, e := a.Tokens(path)
	if e != nil {
		return Script{}, e
	}
	raw, e := a.ReadRaw(path)
	if e != nil {
		return Script{}, e
	}
	h := sha256.Sum256(raw)
	return Script{Path: path, SHA256: hex.EncodeToString(h[:]), Cells: cells}, nil
}
func section(cells []pvf.Token, tag string) []pvf.Token {
	for i, t := range cells {
		if t.Type == 3 && strings.EqualFold(t.Text, tag) {
			j := i + 1
			for j < len(cells) && cells[j].Type != 3 {
				j++
			}
			return cells[i+1 : j]
		}
	}
	return nil
}

// firstNonEmptySection is section() for tags the source sometimes re-declares
// with an empty body. contents/2026/aradodyssey/dungeon/45_venus/venus.dgn
// lists [map specification] twice: the first block is empty and the second
// carries the rooms. Only the first block is consumed, so an empty first block
// must not hide the populated one. Files that declare several populated blocks
// keep the existing behaviour of reading the first.
func firstNonEmptySection(cells []pvf.Token, tag string) []pvf.Token {
	found := false
	for i, t := range cells {
		if t.Type != 3 || !strings.EqualFold(t.Text, tag) {
			continue
		}
		found = true
		j := i + 1
		for j < len(cells) && cells[j].Type != 3 {
			j++
		}
		if j > i+1 {
			return cells[i+1 : j]
		}
	}
	if found {
		return []pvf.Token{}
	}
	return nil
}
func ProjectProfession(id byte, s Script) (Profession, error) {
	p := Profession{ID: id, Source: s, Attributes: map[string]float32{}, EquipmentColumns: map[string][6]uint32{}}
	job := section(s.Cells, "[job]")
	if len(job) != 1 || job[0].Type != 6 {
		return p, fmt.Errorf("missing job in %s", s.Path)
	}
	p.Job = job[0].Text
	start := -1
	end := len(s.Cells)
	for i, t := range s.Cells {
		if t.Type != 3 {
			continue
		}
		if t.Text == "[initial value]" {
			start = i + 1
		}
		if start >= 0 && strings.HasPrefix(strings.ToLower(t.Text), "[growtype ") {
			end = i
			break
		}
	}
	if start < 0 {
		return p, fmt.Errorf("missing initial values in %s", s.Path)
	}
	base := s.Cells[start:end]
	for i, t := range base {
		if t.Type == 3 && i+1 < len(base) && base[i+1].Type == 2 {
			p.Attributes[strings.ToLower(t.Text)] = base[i+1].Number
		}
	}
	values := section(base, "[skill]")
	if len(values)%3 != 0 {
		return p, fmt.Errorf("invalid skill tuple shape")
	}
	seen := map[uint16]bool{}
	for i := 0; i < len(values); i += 3 {
		a, b, c := values[i], values[i+1], values[i+2]
		if a.Type != 0 || b.Type != 0 || c.Type != 0 || a.Value < 1 || a.Value > 65535 || b.Value < 1 || b.Value > 255 || c.Value != 1 || seen[uint16(a.Value)] {
			return p, fmt.Errorf("unsupported initial skill tuple for %s", p.Job)
		}
		p.Skills = append(p.Skills, Skill{uint16(a.Value), byte(b.Value), c.Value})
		seen[uint16(a.Value)] = true
	}
	// Native 147aa7f3a..147aa7fc6 reads exactly six integers for each
	// equipment category. Preserve every column until selection semantics
	// are established; zero entries do not authorize a substitute item.
	eq := section(s.Cells, "[create equipment list]")
	if len(eq)%7 != 0 {
		return p, fmt.Errorf("unsupported equipment matrix in %s", s.Path)
	}
	for i := 0; i < len(eq); i += 7 {
		if eq[i].Type != 6 {
			return p, fmt.Errorf("equipment category missing")
		}
		var row [6]uint32
		for j := 0; j < 6; j++ {
			v := eq[i+j+1]
			if v.Type != 0 || v.Value < 0 {
				return p, fmt.Errorf("equipment ID malformed")
			}
			row[j] = uint32(v.Value)
		}
		p.EquipmentColumns[eq[i].Text] = row
	}
	if len(p.Skills) == 0 || p.Attributes["[hp max]"] <= 0 || p.Attributes["[mp max]"] <= 0 {
		return p, fmt.Errorf("incomplete initial state for %s", p.Job)
	}
	for i, t := range s.Cells {
		if t.Type != 3 || !strings.HasPrefix(strings.ToLower(t.Text), "[growtype ") {
			continue
		}
		var number int
		if _, e := fmt.Sscanf(strings.ToLower(t.Text), "[growtype %d]", &number); e != nil {
			continue
		}
		if number < 1 || number > 6 {
			return p, fmt.Errorf("unsupported growth block %s", t.Text)
		}
		end := len(s.Cells)
		for j := i + 1; j < len(s.Cells); j++ {
			if s.Cells[j].Type == 3 && strings.HasPrefix(strings.ToLower(s.Cells[j].Text), "[growtype ") {
				end = j
				break
			}
		}
		branch := InitialBranch{Index: byte(number - 1), SourceTag: t.Text, Equipment: map[string]uint32{}}
		v := section(s.Cells[i+1:end], "[skill]")
		if len(v)%3 != 0 {
			return p, fmt.Errorf("invalid branch skill tuple")
		}
		for j := 0; j < len(v); j += 3 {
			a, b, c := v[j], v[j+1], v[j+2]
			if a.Type != 0 || b.Type != 0 || c.Type != 0 || a.Value < 1 || a.Value > 65535 || b.Value < 1 || b.Value > 255 || c.Value < 1 || c.Value > 255 {
				return p, fmt.Errorf("unsupported branch initial skill")
			}
			branch.Skills = append(branch.Skills, Skill{uint16(a.Value), byte(b.Value), c.Value})
		}
		for category, row := range p.EquipmentColumns {
			branch.Equipment[category] = row[branch.Index]
		}
		p.Branches = append(p.Branches, branch)
	}
	return p, nil
}
func ImportStarter(a *pvf.Archive) (Starter, error) {
	c := Starter{Source: a.Snapshot()}
	index, e := a.Tokens("list/character.lst")
	if e != nil {
		return c, e
	}
	if len(index)%2 != 0 {
		return c, fmt.Errorf("invalid character index")
	}
	for i := 0; i < len(index); i += 2 {
		id, path := index[i], index[i+1]
		if id.Type != 0 || path.Type != 6 || id.Value < 0 || id.Value > 255 {
			return c, fmt.Errorf("invalid indexed profession")
		}
		s, e := ReadScript(a, path.Text)
		if e != nil {
			return c, e
		}
		p, e := ProjectProfession(byte(id.Value), s)
		if e != nil {
			return c, e
		}
		c.Professions = append(c.Professions, p)
	}
	skillList, e := a.Tokens("skill/skilllist.lst")
	if e != nil {
		return c, e
	}
	skillIndexes, e := IndexedPaths(skillList)
	if e != nil {
		return c, e
	}
	for i := range c.Professions {
		p := &c.Professions[i]
		indexed, ok := skillIndexes[uint32(p.ID)]
		if !ok {
			return c, fmt.Errorf("source skill index missing for %s", p.Job)
		}
		indexPath := "skill/" + indexed
		cells, e := a.Tokens(indexPath)
		if e != nil {
			return c, e
		}
		paths, e := IndexedPaths(cells)
		if e != nil {
			return c, e
		}
		p.SkillDefinitions = map[uint16]Script{}
		wanted := append([]Skill(nil), p.Skills...)
		for _, branch := range p.Branches {
			wanted = append(wanted, branch.Skills...)
		}
		for _, skill := range wanted {
			if _, ok := p.SkillDefinitions[skill.ID]; ok {
				continue
			}
			path, ok := paths[uint32(skill.ID)]
			if !ok {
				return c, fmt.Errorf("initial skill absent from %s", indexPath)
			}
			s, e := ReadScript(a, "skill/"+path)
			if e != nil {
				return c, e
			}
			p.SkillDefinitions[skill.ID] = s
		}
	}
	c.TutorialScript, e = ReadScript(a, "etc/tutorial/tutorialflow.etc")
	return c, e
}
func LoadStarter(path, checksum string) (Starter, error) {
	var c Starter
	b, e := os.ReadFile(path)
	if e != nil {
		return c, e
	}
	if e = json.Unmarshal(b, &c); e != nil {
		return c, e
	}
	if c.Source.Checksum != checksum || len(c.Professions) == 0 {
		return c, fmt.Errorf("starter PVF checksum mismatch")
	}
	for i, p := range c.Professions {
		defs := p.SkillDefinitions
		p, e = ProjectProfession(p.ID, p.Source)
		if e != nil {
			return c, e
		}
		p.SkillDefinitions = defs
		c.Professions[i] = p
	}
	return c, nil
}

// Ordinary active skills (native skill class 1) can occupy a fresh hotbar.
// Passive, system and command-only common skills stay in the learned palette.
func (p Profession) InitialHotbarEligible(id uint16) bool {
	s, ok := p.SkillDefinitions[id]
	if !ok {
		return false
	}
	kind := section(s.Cells, "[type]")
	class := section(s.Cells, "[skill class]")
	return len(kind) == 1 && kind[0].Type == 6 && kind[0].Text == "[active]" && len(class) == 1 && class[0].Type == 0 && class[0].Value == 1
}
func (c Starter) Profession(id byte) (Profession, error) {
	for _, p := range c.Professions {
		if p.ID == id {
			return p, nil
		}
	}
	return Profession{}, fmt.Errorf("profession not found")
}
