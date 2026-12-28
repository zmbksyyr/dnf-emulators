// Package mainmission reads the native daily/weekly main mission scripts.
// Content belongs to the selected PVF; no mission IDs or rewards live in Go.
package mainmission

import (
	"dfolan/internal/catalog/pvf"
	"fmt"
	"strings"
)

const (
	DailyPath  = "contents/2022/110levelextensionsystem/mainmissionsystem/etc/dailymissionsystem.etc"
	WeeklyPath = "contents/2022/110levelextensionsystem/mainmissionsystem/etc/weeklymissionsystem.etc"
)

type TokenSource interface {
	Tokens(string) ([]pvf.Token, error)
	ReadText(string) (string, error)
}

// Field preserves unconsumed native fields, including localization references.
// Parsing a field does not imply that its execution semantics are supported.
type Field struct {
	Name     string
	Values   []pvf.Token
	Children []Field
}

type Reward struct{ Item, Count int32 }
type Condition struct {
	Kind      string
	Arguments []int32
	Target    int32
}
type Mission struct {
	ID             int32
	Category, Kind string
	Replacement    int32
	Appearance     []Field
	Conditions     []Condition
	Rewards        []Reward
	Points         int32
	Fields         []Field
}
type PointReward struct {
	ID         int32
	Appearance []Field
	Groups     []PointGroup
}
type PointGroup struct {
	Points int32
	Items  []Reward
}
type Track struct {
	MinimumLevel, MaxPoints int32
	MailTitle, MailContent  string
	Missions                []Mission
	PointRewards            []PointReward
	Positions               map[string]int32
	RandomTypes             map[string]string
	Fields                  []Field
}
type Catalog struct {
	SourceChecksum string
	Daily, Weekly  Track
	DailyConfig    DailyRules
	Binding        []BindingRule
}

func Load(src TokenSource) (*Catalog, error) {
	if src == nil {
		return nil, fmt.Errorf("main mission: missing native source")
	}
	d, err := src.Tokens(DailyPath)
	if err != nil {
		return nil, fmt.Errorf("main mission daily: %w", err)
	}
	w, err := src.Tokens(WeeklyPath)
	if err != nil {
		return nil, fmt.Errorf("main mission weekly: %w", err)
	}
	c := &Catalog{}
	if c.Daily, err = Parse(d); err != nil {
		return nil, fmt.Errorf("main mission daily: %w", err)
	}
	if c.Weekly, err = Parse(w); err != nil {
		return nil, fmt.Errorf("main mission weekly: %w", err)
	}
	if c.DailyConfig, err = c.Daily.DailyRules(); err != nil {
		return nil, err
	}
	text, err := src.ReadText(BindingPath)
	if err != nil {
		return nil, err
	}
	if c.Binding, err = ParseBinding(text); err != nil {
		return nil, err
	}
	return c, nil
}

func Parse(tokens []pvf.Token) (Track, error) {
	var t Track
	fields, err := parseFields(tokens)
	if err != nil {
		return t, err
	}
	t.Fields = fields
	if t.MinimumLevel, err = requiredInt(fields, "joinable charac level"); err != nil {
		return t, err
	}
	if t.MaxPoints, err = requiredInt(fields, "max accumulated point"); err != nil {
		return t, err
	}
	if t.MinimumLevel < 1 || t.MaxPoints < 1 {
		return t, fmt.Errorf("invalid level/point limits")
	}
	if t.MailTitle, err = requiredText(fields, "mail title"); err != nil {
		return t, err
	}
	if t.MailContent, err = requiredText(fields, "mail content"); err != nil {
		return t, err
	}
	t.Positions, t.RandomTypes = map[string]int32{}, map[string]string{}
	seen := map[int32]bool{}
	for _, f := range fields {
		switch f.Name {
		case "mission":
			m, e := parseMission(f.Children)
			if e != nil {
				return t, e
			}
			if seen[m.ID] {
				return t, fmt.Errorf("duplicate mission %d", m.ID)
			}
			seen[m.ID] = true
			t.Missions = append(t.Missions, m)
		case "accumulated point rewards":
			for _, r := range f.Children {
				if r.Name != "reward" {
					return t, fmt.Errorf("unknown accumulated reward section %q", r.Name)
				}
				p, e := parsePointReward(r, t.MaxPoints)
				if e != nil {
					return t, e
				}
				for _, existing := range t.PointRewards {
					if existing.ID == p.ID {
						return t, fmt.Errorf("duplicate point reward %d", p.ID)
					}
				}
				t.PointRewards = append(t.PointRewards, p)
			}
		case "category position index", "category random type":
			if len(f.Values)%2 != 0 {
				return t, fmt.Errorf("odd %s table", f.Name)
			}
			for i := 0; i < len(f.Values); i += 2 {
				key, e := tokenText(f.Values[i])
				if e != nil {
					return t, e
				}
				if f.Name == "category position index" {
					v, e := tokenInt(f.Values[i+1])
					if e != nil {
						return t, e
					}
					if v < 0 || v >= 4 {
						return t, fmt.Errorf("category slot out of native range")
					}
					if _, ok := t.Positions[key]; ok {
						return t, fmt.Errorf("duplicate category position %q", key)
					}
					for _, pos := range t.Positions {
						if pos == v {
							return t, fmt.Errorf("duplicate category slot %d", v)
						}
					}
					t.Positions[key] = v
				} else {
					v, e := tokenText(f.Values[i+1])
					if e != nil {
						return t, e
					}
					if _, ok := t.RandomTypes[key]; ok {
						return t, fmt.Errorf("duplicate category random type %q", key)
					}
					t.RandomTypes[key] = v
				}
			}
		}
	}
	if len(t.Missions) == 0 || len(t.PointRewards) == 0 {
		return t, fmt.Errorf("missing missions/point rewards")
	}
	for _, m := range t.Missions {
		if m.Replacement < 0 {
			continue
		}
		r, ok := t.Mission(m.Replacement)
		if !ok || r.Kind != "Replacement" || m.Kind != "Base" {
			return t, fmt.Errorf("invalid replacement for mission %d", m.ID)
		}
	}
	return t, nil
}

func (t Track) Mission(id int32) (Mission, bool) {
	for _, m := range t.Missions {
		if m.ID == id {
			return m, true
		}
	}
	return Mission{}, false
}

func parseMission(fields []Field) (Mission, error) {
	m := Mission{Fields: fields}
	var err error
	if m.ID, err = requiredInt(fields, "index"); err != nil {
		return m, err
	}
	if m.ID < 0 {
		return m, fmt.Errorf("negative mission ID")
	}
	if m.Category, err = requiredText(fields, "category"); err != nil {
		return m, err
	}
	k, err := oneField(fields, "type")
	if err != nil {
		return m, err
	}
	if len(k.Values) != 2 {
		return m, fmt.Errorf("mission %d: invalid type tuple", m.ID)
	}
	if m.Kind, err = tokenText(k.Values[0]); err != nil {
		return m, err
	}
	if m.Kind != "Base" && m.Kind != "Replacement" {
		return m, fmt.Errorf("mission %d: unknown type %q", m.ID, m.Kind)
	}
	if m.Replacement, err = tokenInt(k.Values[1]); err != nil {
		return m, err
	}
	if m.Replacement < -1 {
		return m, fmt.Errorf("invalid replacement ID")
	}
	a, err := oneField(fields, "appear condition")
	if err != nil {
		return m, err
	}
	m.Appearance = a.Children
	if len(a.Values) != 0 {
		return m, fmt.Errorf("unexpected appearance values")
	}
	if m.Points, err = requiredInt(fields, "point reward"); err != nil {
		return m, err
	}
	if m.Points < 0 {
		return m, fmt.Errorf("negative mission points")
	}
	r, err := oneField(fields, "reward")
	if err != nil {
		return m, err
	}
	if m.Rewards, err = parseItems(r); err != nil {
		return m, err
	}
	for _, f := range fields {
		if f.Name != "clear condition" {
			continue
		}
		if len(f.Values) < 2 || len(f.Children) != 0 {
			return m, fmt.Errorf("mission %d: invalid clear condition", m.ID)
		}
		kind, e := tokenText(f.Values[0])
		if e != nil {
			return m, e
		}
		c := Condition{Kind: kind}
		for _, v := range f.Values[1:] {
			n, e := tokenInt(v)
			if e != nil {
				return m, e
			}
			c.Arguments = append(c.Arguments, n)
		}
		c.Target = c.Arguments[len(c.Arguments)-1]
		c.Arguments = c.Arguments[:len(c.Arguments)-1]
		if c.Target <= 0 {
			return m, fmt.Errorf("mission %d: nonpositive target", m.ID)
		}
		m.Conditions = append(m.Conditions, c)
	}
	if len(m.Conditions) == 0 || len(m.Conditions) > 8 {
		return m, fmt.Errorf("mission %d: native counter capacity exceeded or no conditions", m.ID)
	}
	return m, nil
}

func parsePointReward(f Field, maxPoints int32) (PointReward, error) {
	p := PointReward{}
	if len(f.Values) != 1 {
		return p, fmt.Errorf("invalid point reward index")
	}
	var err error
	if p.ID, err = tokenInt(f.Values[0]); err != nil {
		return p, err
	}
	if p.ID < 0 {
		return p, fmt.Errorf("negative point reward index")
	}
	a, err := oneField(f.Children, "appear condition")
	if err != nil {
		return p, err
	}
	if len(a.Values) != 0 {
		return p, fmt.Errorf("unexpected point reward appearance values")
	}
	p.Appearance = a.Children
	for _, g := range f.Children {
		switch g.Name {
		case "items":
			r, e := parseItems(g)
			if e != nil {
				return p, e
			}
			p.Groups = append(p.Groups, PointGroup{Points: maxPoints, Items: r})
		case "point group":
			n, e := requiredInt(g.Children, "accumulated point")
			if e != nil {
				return p, e
			}
			if n < 1 || n > maxPoints {
				return p, fmt.Errorf("invalid accumulated point threshold %d", n)
			}
			items, e := oneField(g.Children, "items")
			if e != nil {
				return p, e
			}
			r, e := parseItems(items)
			if e != nil {
				return p, e
			}
			p.Groups = append(p.Groups, PointGroup{Points: n, Items: r})
		}
	}
	if len(p.Groups) == 0 {
		return p, fmt.Errorf("empty point rewards")
	}
	for i, g := range p.Groups {
		for _, previous := range p.Groups[:i] {
			if previous.Points == g.Points {
				return p, fmt.Errorf("duplicate point threshold")
			}
		}
	}
	return p, nil
}

func parseItems(f Field) ([]Reward, error) {
	if len(f.Children) != 0 || len(f.Values) == 0 || len(f.Values)%2 != 0 {
		return nil, fmt.Errorf("invalid %s item/count pairs", f.Name)
	}
	var out []Reward
	for i := 0; i < len(f.Values); i += 2 {
		id, err := tokenInt(f.Values[i])
		if err != nil {
			return nil, err
		}
		n, err := tokenInt(f.Values[i+1])
		if err != nil {
			return nil, err
		}
		if id < 1 || n < 1 {
			return nil, fmt.Errorf("nonpositive reward item/count")
		}
		out = append(out, Reward{Item: id, Count: n})
	}
	return out, nil
}

func oneField(fields []Field, name string) (Field, error) {
	var out Field
	found := false
	for _, f := range fields {
		if f.Name == name {
			if found {
				return out, fmt.Errorf("duplicate [%s]", name)
			}
			found, out = true, f
		}
	}
	if !found {
		return out, fmt.Errorf("missing [%s]", name)
	}
	return out, nil
}
func requiredInt(fields []Field, name string) (int32, error) {
	f, err := oneField(fields, name)
	if err != nil {
		return 0, err
	}
	if len(f.Values) != 1 || len(f.Children) != 0 {
		return 0, fmt.Errorf("[%s] requires one integer", name)
	}
	return tokenInt(f.Values[0])
}
func requiredText(fields []Field, name string) (string, error) {
	f, err := oneField(fields, name)
	if err != nil {
		return "", err
	}
	if len(f.Values) != 1 || len(f.Children) != 0 {
		return "", fmt.Errorf("[%s] requires one string", name)
	}
	return tokenText(f.Values[0])
}
func tokenInt(t pvf.Token) (int32, error) {
	// Native type 2 is IEEE754 float, NOT an alternative integer token.
	if t.Type != 0 {
		return 0, fmt.Errorf("expected integer, got token type %d", t.Type)
	}
	return t.Value, nil
}
func tokenText(t pvf.Token) (string, error) {
	if t.Type != 6 || t.Text == "" {
		return "", fmt.Errorf("expected nonempty native string, got token type %d", t.Type)
	}
	return t.Text, nil
}

func parseFields(tokens []pvf.Token) ([]Field, error) {
	paired := map[string]bool{}
	for _, t := range tokens {
		if t.Type == 3 && strings.HasPrefix(t.Text, "[/") && strings.HasSuffix(t.Text, "]") {
			paired[t.Text[2:len(t.Text)-1]] = true
		}
	}
	i := 0
	var read func(string, int) ([]Field, error)
	read = func(end string, depth int) ([]Field, error) {
		if depth > 16 {
			return nil, fmt.Errorf("main mission nesting limit")
		}
		var out []Field
		for i < len(tokens) {
			t := tokens[i]
			if t.Type != 3 || !strings.HasPrefix(t.Text, "[") || !strings.HasSuffix(t.Text, "]") {
				return nil, fmt.Errorf("expected native section at token %d", i)
			}
			name := t.Text[1 : len(t.Text)-1]
			if strings.HasPrefix(name, "/") {
				if name == "/"+end {
					i++
					return out, nil
				}
				return nil, fmt.Errorf("unexpected closing [%s]", name)
			}
			i++
			f := Field{Name: name}
			for i < len(tokens) && tokens[i].Type != 3 {
				f.Values = append(f.Values, tokens[i])
				i++
			}
			if paired[name] {
				var e error
				f.Children, e = read(name, depth+1)
				if e != nil {
					return nil, e
				}
			}
			out = append(out, f)
		}
		if end != "" {
			return nil, fmt.Errorf("missing [/%s]", end)
		}
		return out, nil
	}
	return read("", 0)
}
