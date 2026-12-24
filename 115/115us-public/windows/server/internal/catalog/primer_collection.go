package catalog

import (
	"crypto/sha256"
	"dfolan/internal/catalog/pvf"
	"fmt"
	"strings"
)

const PrimerCollectionPath = "etc/115lvability2/primercollection.cos"

// PrimerCollectionRules is the native collection script. Piece IDs, membership,
// rewards, limits and prices come from this script, never a parallel policy.
type PrimerCollectionRules struct {
	Source                     pvf.ArchiveSnapshot
	SHA256                     string
	Maximum                    uint32
	ExchangeTake, ExchangeGive uint32
	ExchangeOptions            []TransformPaymentOption
	Craft                      map[string]PrimerCollectionCraft
	Disjoint                   map[string]uint32
	CommonDisjoint             map[uint32]uint32
	Groups                     []PrimerCollectionGroup
}

type PrimerCollectionCraft struct {
	Pieces  uint32
	Options []TransformPaymentOption
}

type PrimerCollectionGroup struct {
	Piece             uint32
	PartSet           int32 // -1 is the common group in the native script reader.
	Items, CraftItems []uint32
}

func ImportPrimerCollection(a *pvf.Archive) (*PrimerCollectionRules, error) {
	text, err := a.ReadText(PrimerCollectionPath)
	if err != nil {
		return nil, err
	}
	r, err := ParsePrimerCollection(text)
	if err != nil {
		return nil, fmt.Errorf("%s: %w", PrimerCollectionPath, err)
	}
	r.Source = a.Snapshot()
	r.SHA256 = fmt.Sprintf("%x", sha256.Sum256([]byte(text)))
	return r, nil
}

func ParsePrimerCollection(text string) (*PrimerCollectionRules, error) {
	root, err := parseJournalTree(strings.TrimRight(text, "\x00 \r\n\t"))
	if err != nil {
		return nil, err
	}
	r := &PrimerCollectionRules{Craft: map[string]PrimerCollectionCraft{}, Disjoint: map[string]uint32{}, CommonDisjoint: map[uint32]uint32{}}
	scalar := func(n *journalNode, name string) (uint32, error) {
		if n == nil {
			return 0, fmt.Errorf("missing [%s]", name)
		}
		v, ok := journalUint(n.Head)
		if !ok || v == 0 {
			return 0, fmt.Errorf("invalid [%s] %q", name, n.Head)
		}
		return v, nil
	}
	if r.Maximum, err = scalar(root.child("max piece"), "max piece"); err != nil {
		return nil, err
	}
	if r.Maximum > 0x7fffffff {
		return nil, fmt.Errorf("max piece exceeds native signed count")
	}
	exchange := root.child("item exchange")
	craft := root.child("item crafting")
	if exchange == nil || craft == nil {
		return nil, fmt.Errorf("missing exchange/crafting section")
	}
	rate := exchange.child("exchange rate")
	if rate == nil {
		return nil, fmt.Errorf("missing exchange rate")
	}
	values, err := primerCollectionNumbers(strings.Fields(rate.Head))
	if err != nil || len(values) != 2 || values[0] == 0 || values[1] == 0 {
		return nil, fmt.Errorf("invalid exchange rate")
	}
	r.ExchangeTake, r.ExchangeGive = values[0], values[1]
	if r.ExchangeOptions, err = primerCollectionOptions(exchange.child("required item")); err != nil {
		return nil, err
	}
	for _, n := range craft.children("rarity") {
		rarity := strings.Trim(n.Head, "`\" ")
		if _, exists := r.Craft[rarity]; exists {
			return nil, fmt.Errorf("duplicate crafting rarity %q", rarity)
		}
		if !primerCollectionRarity(rarity) {
			return nil, fmt.Errorf("unknown crafting rarity %q", rarity)
		}
		pieces, err := scalar(n.child("required piece"), "required piece")
		if err != nil || pieces > r.Maximum {
			return nil, fmt.Errorf("invalid crafting piece cost for %s", rarity)
		}
		options, err := primerCollectionOptions(n.child("required item"))
		if err != nil {
			return nil, err
		}
		r.Craft[rarity] = PrimerCollectionCraft{Pieces: pieces, Options: options}
	}
	if len(r.Craft) == 0 {
		return nil, fmt.Errorf("no crafting rules")
	}
	disjoint := root.child("primer disjoint")
	common := root.child("common primer disjoint")
	if disjoint == nil || common == nil {
		return nil, fmt.Errorf("missing disjoint rules")
	}
	for _, line := range disjoint.Values {
		f := strings.Fields(line)
		if len(f) != 2 {
			return nil, fmt.Errorf("invalid disjoint row %q", line)
		}
		rarity := strings.Trim(f[0], "`\"")
		count, ok := journalUint(f[1])
		if !ok || count == 0 || count > r.Maximum || !primerCollectionRarity(rarity) || r.Disjoint[rarity] != 0 {
			return nil, fmt.Errorf("invalid disjoint row %q", line)
		}
		r.Disjoint[rarity] = count
	}
	for _, line := range common.Values {
		v, err := primerCollectionNumbers(strings.Fields(line))
		if err != nil || len(v) != 2 || v[0] == 0 || v[1] == 0 || v[1] > r.Maximum || r.CommonDisjoint[v[0]] != 0 {
			return nil, fmt.Errorf("invalid common disjoint row %q", line)
		}
		r.CommonDisjoint[v[0]] = v[1]
	}
	pieces, items := map[uint32]bool{}, map[uint32]bool{}
	partsets := map[int32]bool{}
	for _, n := range root.children("group") {
		g := PrimerCollectionGroup{PartSet: -1}
		if g.Piece, err = scalar(n.child("piece index"), "piece index"); err != nil {
			return nil, err
		}
		if pieces[g.Piece] || g.Piece > 0x7fffffff {
			return nil, fmt.Errorf("duplicate piece %d", g.Piece)
		}
		pieces[g.Piece] = true
		if p := n.child("partset index"); p != nil {
			v, err := scalar(p, "partset index")
			if err != nil || v > 0x7fffffff {
				return nil, fmt.Errorf("invalid partset")
			}
			g.PartSet = int32(v)
		}
		if partsets[g.PartSet] {
			return nil, fmt.Errorf("duplicate partset %d", g.PartSet)
		}
		partsets[g.PartSet] = true
		list := n.child("item list")
		if list == nil {
			return nil, fmt.Errorf("piece %d missing item list", g.Piece)
		}
		if g.Items, err = primerCollectionNumbers(strings.Fields(strings.Join(list.Values, " "))); err != nil || len(g.Items) == 0 {
			return nil, fmt.Errorf("piece %d invalid items", g.Piece)
		}
		members := map[uint32]bool{}
		for _, id := range g.Items {
			if id == 0 || items[id] {
				return nil, fmt.Errorf("duplicate/invalid member %d", id)
			}
			members[id], items[id] = true, true
		}
		if c := n.child("item crafting index"); c != nil {
			if g.CraftItems, err = primerCollectionNumbers(strings.Fields(strings.Join(c.Values, " "))); err != nil {
				return nil, err
			}
			seen := map[uint32]bool{}
			for _, id := range g.CraftItems {
				if !members[id] || seen[id] {
					return nil, fmt.Errorf("invalid crafting member %d", id)
				}
				seen[id] = true
			}
		}
		r.Groups = append(r.Groups, g)
	}
	if len(r.Groups) == 0 {
		return nil, fmt.Errorf("no collection groups")
	}
	for id := range r.CommonDisjoint {
		if !items[id] {
			return nil, fmt.Errorf("common disjoint member %d has no group", id)
		}
	}
	return r, nil
}

func primerCollectionRarity(name string) bool {
	for _, n := range transformRarityNames {
		if n == name {
			return true
		}
	}
	return false
}

func primerCollectionNumbers(fields []string) ([]uint32, error) {
	var out []uint32
	for _, f := range fields {
		v, ok := journalUint(f)
		if !ok {
			return nil, fmt.Errorf("invalid integer %q", f)
		}
		out = append(out, v)
	}
	return out, nil
}

func primerCollectionOptions(n *journalNode) ([]TransformPaymentOption, error) {
	if n == nil {
		return nil, fmt.Errorf("missing required item")
	}
	var out []TransformPaymentOption
	seen := map[uint32]bool{}
	for _, group := range n.children("group") {
		id, ok := journalUint(group.Head)
		if !ok || id == 0 || id > 0x7fffffff || seen[id] {
			return nil, fmt.Errorf("invalid payment group %q", group.Head)
		}
		seen[id] = true
		v, err := primerCollectionNumbers(strings.Fields(strings.Join(group.Values, " ")))
		if err != nil || len(v) == 0 || len(v)%2 != 0 {
			return nil, fmt.Errorf("invalid payment rows")
		}
		option := TransformPaymentOption{Number: int(id)}
		materials := map[uint32]bool{}
		for i := 0; i < len(v); i += 2 {
			if v[i+1] == 0 || materials[v[i]] {
				return nil, fmt.Errorf("invalid/duplicate payment material %d", v[i])
			}
			materials[v[i]] = true
			if v[i] == 0 {
				option.Gold = v[i+1]
			} else {
				option.Items = append(option.Items, TransformMaterial{Template: v[i], Count: v[i+1]})
			}
		}
		out = append(out, option)
	}
	if len(out) == 0 {
		return nil, fmt.Errorf("no payment options")
	}
	return out, nil
}

func (r *PrimerCollectionRules) GroupForItem(id uint32, crafting bool) (PrimerCollectionGroup, bool) {
	if r != nil {
		for _, g := range r.Groups {
			list := g.Items
			if crafting {
				list = g.CraftItems
			}
			for _, member := range list {
				if member == id {
					return g, true
				}
			}
		}
	}
	return PrimerCollectionGroup{}, false
}

func (r *PrimerCollectionRules) GroupForPiece(id uint32) (PrimerCollectionGroup, bool) {
	if r != nil {
		for _, g := range r.Groups {
			if g.Piece == id {
				return g, true
			}
		}
	}
	return PrimerCollectionGroup{}, false
}
