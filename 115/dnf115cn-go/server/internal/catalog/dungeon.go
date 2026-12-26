package catalog

import (
	"dnflocal/internal/pvf"
	"encoding/json"
	"fmt"
	"os"
)

type Monster struct {
	Template uint32
	Level    byte
	Row      uint32
	Rank     byte
	Team     uint32
}
type Room struct {
	BossFocusRows     []uint32      `json:",omitempty"`
	BossFocusSource   string        `json:",omitempty"`
	ScriptClearRows   []uint32      `json:",omitempty"`
	ScriptClearSource string        `json:",omitempty"`
	AICharacters      []AICharacter `json:",omitempty"`
	// Layered names the extra maps the source lists for this same grid cell.
	// Native Behavior::UChangeLayeredMap swaps the room to one of them, which is
	// how a cinematic rearranges a room (_E_Scene_N.map). They are alternates of
	// this room, never additional rooms and never extra spawns.
	Layered    []uint32 `json:",omitempty"`
	LayerRooms []Room   `json:",omitempty"`
	ID         uint32
	X, Y       byte
	Source     Script
	Monsters   []Monster
}

type AICharacter struct {
	Template uint32
	Row      uint32
	Level    byte
	Rank     byte
	Friendly bool
	Source   Script
}
type Dungeon struct {
	ClearMap     uint32 `json:",omitempty"`
	ID           uint32
	QuestID      uint16
	MazeIndex    byte
	MinimumLevel uint32
	Source       Script
	Start, Boss  [2]byte
	NoFatigue    bool
	// NoExperience is the source's [disable exp]. Every odyssey dungeon sets it
	// ([disable clear reward] is a separate flag), so clearing monsters there
	// must not move the character off the level the odyssey tier table granted.
	NoExperience bool
	// ExcludeGoldDrop is the dungeon script's [exclude gold drop] flag. The
	// target PVF sets it on the Arad Odyssey dungeons; old 115CN 1.1.0 reads
	// the same tag into the dungeon drop profile and passes the resulting
	// includeGold=false gate to the monster gold channel (stage 81 §7.1,
	// stage 77 D2). It suppresses monster gold drops only; clear-reward gold
	// is governed separately by [disable clear reward].
	ExcludeGoldDrop  bool
	FatigueStartOnly bool
	Basis            int32
	Rooms            []Room
}
type Dungeons struct {
	Source   pvf.ArchiveSnapshot
	Dungeons []Dungeon
}

func ImportTutorialDungeons(a *pvf.Archive, c Starter, onlyJob int) (Dungeons, error) {
	out := Dungeons{Source: a.Snapshot()}
	raw, e := a.Tokens("list/dungeon.lst")
	if e != nil {
		return out, e
	}
	ids, e := IndexedPaths(raw)
	if e != nil {
		return out, e
	}
	raw, e = a.Tokens("list/map.lst")
	if e != nil {
		return out, e
	}
	maps, e := IndexedPaths(raw)
	if e != nil {
		return out, e
	}
	seen := map[uint32]bool{}
	for _, p := range c.Professions {
		if onlyJob >= 0 && int(p.ID) != onlyJob {
			continue
		}
		t, e := c.TutorialFor(p.Job, 0)
		if e != nil {
			continue
		}
		if seen[t.Dungeon] {
			continue
		}
		seen[t.Dungeon] = true
		// Each dungeon remains separately importable. Unsupported source shapes
		// are reported; no arbitrary room or map is substituted.
		path, ok := ids[t.Dungeon]
		if !ok {
			return out, fmt.Errorf("missing dungeon %d", t.Dungeon)
		}
		s, e := ReadScript(a, path)
		if e != nil {
			return out, e
		}
		d, e := projectDungeon(t.Dungeon, s)
		if e != nil {
			return out, e
		}
		for j := range d.Rooms {
			r := &d.Rooms[j]
			path, ok = maps[r.ID]
			if !ok {
				return out, fmt.Errorf("missing map %d", r.ID)
			}
			r.Source, e = ReadScript(a, path)
			if e != nil {
				return out, e
			}
			r.Monsters, e = projectMonsters(r.Source, d.Basis)
			if e != nil {
				return out, e
			}
		}
		out.Dungeons = append(out.Dungeons, d)
	}
	return out, nil
}
func projectDungeon(id uint32, s Script) (Dungeon, error) {
	return projectMaze(id, s, true)
}
func projectMaze(id uint32, s Script, requireTutorial bool) (Dungeon, error) {
	d := Dungeon{ID: id, Source: s}
	basis := section(s.Cells, "[basis level]")
	if len(basis) != 1 || basis[0].Type != 0 || basis[0].Value < 1 {
		return d, fmt.Errorf("missing dungeon basis level")
	}
	d.Basis = basis[0].Value
	tutorial := section(s.Cells, "[tutorial dungeon]")
	if requireTutorial && (len(tutorial) != 1 || tutorial[0].Type != 0 || tutorial[0].Value != 1) {
		return d, fmt.Errorf("source is not a tutorial dungeon")
	}
	for _, t := range s.Cells {
		if t.Type == 3 && t.Text == "[no fatigue]" {
			d.NoFatigue = true
		}
		if t.Type == 3 && t.Text == "[use fatigue only start dungeon]" {
			d.FatigueStartOnly = true
		}
		if t.Type == 3 && t.Text == "[disable exp]" {
			d.NoExperience = true
		}
		if t.Type == 3 && t.Text == "[exclude gold drop]" {
			d.ExcludeGoldDrop = true
		}
	}
	pair := func(tag string) ([2]byte, error) {
		v := section(s.Cells, tag)
		if len(v) != 2 || v[0].Type != 0 || v[1].Type != 0 || v[0].Value < 0 || v[0].Value > 255 || v[1].Value < 0 || v[1].Value > 255 {
			return [2]byte{}, fmt.Errorf("unsupported %s in %s", tag, s.Path)
		}
		return [2]byte{byte(v[0].Value), byte(v[1].Value)}, nil
	}
	var e error
	d.Start, e = pair("[start map]")
	if e != nil {
		return d, e
	}
	d.Boss, e = pair("[boss map]")
	if e != nil {
		return d, e
	}
	rows := firstNonEmptySection(s.Cells, "[map specification]")
	if len(rows) == 0 {
		return d, fmt.Errorf("unsupported maze %s", s.Path)
	}
	// Rows are `kind x y id...`. room rows carry one id; a `layered` row carries
	// the same x/y as the room it belongs to followed by that room's alternate
	// maps. The alternates are recorded on the room and are not rooms of their
	// own, so the grid keeps one entry per cell.
	for i := 0; i < len(rows); {
		kind := rows[i]
		if kind.Type != 6 {
			return d, fmt.Errorf("unresolved maze room in %s", s.Path)
		}
		if kind.Text == "layered" {
			if i+2 >= len(rows) || rows[i+1].Type != 0 || rows[i+2].Type != 0 {
				return d, fmt.Errorf("unresolved maze room in %s", s.Path)
			}
			x, y := rows[i+1].Value, rows[i+2].Value
			if x < 0 || x > 255 || y < 0 || y > 255 {
				return d, fmt.Errorf("unresolved maze room in %s", s.Path)
			}
			j := i + 3
			var alternates []uint32
			for j < len(rows) && rows[j].Type == 0 {
				if rows[j].Value <= 0 {
					return d, fmt.Errorf("unresolved layered map in %s", s.Path)
				}
				alternates = append(alternates, uint32(rows[j].Value))
				j++
			}
			if len(alternates) == 0 {
				return d, fmt.Errorf("unresolved maze room in %s", s.Path)
			}
			target := -1
			for k := range d.Rooms {
				if d.Rooms[k].X == byte(x) && d.Rooms[k].Y == byte(y) {
					target = k
				}
			}
			if target < 0 {
				return d, fmt.Errorf("layered maps %v name an unlisted cell in %s", alternates, s.Path)
			}
			d.Rooms[target].Layered = append(d.Rooms[target].Layered, alternates...)
			i = j
			continue
		}
		if kind.Text != "map" && kind.Text != "boss" {
			return d, fmt.Errorf("unresolved maze room in %s", s.Path)
		}
		if i+3 >= len(rows) {
			return d, fmt.Errorf("unresolved maze room in %s", s.Path)
		}
		x, y, mid := rows[i+1], rows[i+2], rows[i+3]
		if x.Type != 0 || y.Type != 0 || mid.Type != 0 || x.Value < 0 || x.Value > 255 || y.Value < 0 || y.Value > 255 || mid.Value <= 0 {
			return d, fmt.Errorf("unresolved maze room in %s", s.Path)
		}
		d.Rooms = append(d.Rooms, Room{ID: uint32(mid.Value), X: byte(x.Value), Y: byte(y.Value)})
		i += 4
	}
	return d, nil
}
func projectMonsters(s Script, basis int32) ([]Monster, error) {
	cells := section(s.Cells, "[monster]")
	var out []Monster
	for i := 0; i < len(cells); {
		if i+8 > len(cells) {
			return nil, fmt.Errorf("short map monster %s", s.Path)
		}
		v := cells[i : i+8]
		for _, n := range v {
			if n.Type != 0 {
				return nil, fmt.Errorf("non-numeric map monster")
			}
		}
		i += 8
		rank := byte(0)
		for i < len(cells) && cells[i].Type == 6 {
			if cells[i].Text == "[boss]" {
				rank = 3
			}
			i++
		}
		level := v[2].Value
		if v[1].Value == 1 {
			level += basis
		} else if v[1].Value == 0 && level == 0 {
			// A literal level of 0 is the source's "unset" marker. One current
			// row uses it: 109019135 in
			// contents/2026/aradodyssey/dungeon/31_ozma/map/100016332_hh.map.
			// Its sibling rows are basis-relative, so the unset row resolves to
			// the same dungeon basis instead of a level-0 monster.
			level = basis
		} else if v[1].Value != 0 {
			return nil, fmt.Errorf("unsupported monster level expression in %s", s.Path)
		}
		if v[0].Value <= 0 || level < 1 || level > 255 {
			return nil, fmt.Errorf("invalid source monster level")
		}
		out = append(out, Monster{Template: uint32(v[0].Value), Level: byte(level), Row: uint32(len(out)), Rank: rank, Team: 100})
	}
	teams := section(s.Cells, "[monster team]")
	if len(teams) > 0 {
		if len(teams) != len(out) {
			return nil, fmt.Errorf("monster team count mismatch")
		}
		for i, t := range teams {
			// The source uses team numbers beyond the tutorial's 0/100 pair
			// (50 and 2 appear in current odyssey maps). The client field is a
			// byte-wide group id, so any byte is a readable source number.
			if t.Type != 0 || t.Value < 0 || t.Value > 255 {
				return nil, fmt.Errorf("unsupported monster team")
			}
			out[i].Team = uint32(t.Value)
		}
	}
	return out, nil
}
func LoadDungeons(path, checksum string) (Dungeons, error) {
	var d Dungeons
	b, e := os.ReadFile(path)
	if e != nil {
		return d, e
	}
	if e = json.Unmarshal(b, &d); e != nil {
		return d, e
	}
	if d.Source.Checksum != checksum {
		return d, fmt.Errorf("dungeon source mismatch")
	}
	return d, nil
}
func (d Dungeons) Find(id uint32) (Dungeon, error) {
	for _, v := range d.Dungeons {
		if v.ID == id {
			return v, nil
		}
	}
	return Dungeon{}, fmt.Errorf("tutorial dungeon not imported")
}
