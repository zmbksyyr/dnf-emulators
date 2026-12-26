package catalog

import (
	"dnflocal/internal/pvf"
	"encoding/json"
	"fmt"
	"os"
	"strings"
)

type BoxRules struct {
	Source  pvf.ArchiveSnapshot
	Boxes   map[uint32]ShopItem
	Items   map[uint32]Item
	Pending map[uint32]string
}

// Strict single weighted group only. Never silently discard an unparsed group.
func ParseWeightedBox(id uint32, s Script) (ShopItem, error) {
	out := ShopItem{Template: id, Script: s.Path, Stackable: true, Kind: "[booster]"}
	kind := section(s.Cells, "[stackable type]")
	if len(kind) != 2 || kind[0].Text != "[booster]" {
		return out, fmt.Errorf("not weighted booster")
	}
	for _, tag := range []string{"[usable period]", "[daily delete item]", "[buy opened booster]"} {
		if len(section(s.Cells, tag)) > 0 {
			return out, fmt.Errorf("unhandled lifetime/purchase mode %s", tag)
		}
	}
	if v := section(s.Cells, "[expiration date]"); len(v) > 0 {
		if len(v) != 1 || v[0].Text == "" {
			return out, fmt.Errorf("invalid expiry")
		}
		out.Expires = v[0].Text
	}
	if v := section(s.Cells, "[minimum level]"); len(v) == 1 && v[0].Type == 0 {
		out.MinimumLevel = v[0].Value
	}
	for _, v := range section(s.Cells, "[usable job]") {
		if v.Text != "[all]" {
			return out, fmt.Errorf("job gated booster")
		}
	}
	material := section(s.Cells, "[need material]")
	if len(material) > 0 {
		if len(material) != 2 || material[0].Type != 0 || material[1].Type != 0 || material[0].Value <= 0 || material[1].Value <= 0 {
			return out, fmt.Errorf("unsupported material list")
		}
		out.NeedMaterial = uint32(material[0].Value)
		out.NeedMaterialCount = uint32(material[1].Value)
	}
	start, end := -1, -1
	for i, c := range s.Cells {
		if c.Text == "[booster info]" {
			if start != -1 {
				return out, fmt.Errorf("multiple booster blocks")
			}
			start = i + 1
		}
		if c.Text == "[/booster info]" {
			end = i
		}
	}
	if start < 0 || end <= start {
		return out, fmt.Errorf("missing booster block")
	}
	v := s.Cells[start:end]
	if len(v) < 6 || v[0].Text != "[etc]" || v[len(v)-1].Text != "[/etc]" {
		return out, fmt.Errorf("multiple or unsupported reward group")
	}
	v = v[1 : len(v)-1]
	if len(v) < 4 || (len(v)-1)%3 != 0 || v[0].Type != 0 || v[0].Value != 1 {
		return out, fmt.Errorf("unsupported weighted row grammar")
	}
	for _, c := range v {
		if c.Type != 0 {
			return out, fmt.Errorf("noninteger weighted row")
		}
	}
	for i := 1; i < len(v); i += 3 {
		if v[i].Value <= 0 || v[i+1].Value < 0 || v[i+2].Value <= 0 {
			return out, fmt.Errorf("invalid weighted reward")
		}
		out.Booster = append(out.Booster, BoosterEntry{Template: uint32(v[i].Value), Weight: uint32(v[i+1].Value), Count: uint32(v[i+2].Value)})
	}
	return out, nil
}
func ProjectBoxItem(id uint32, s Script, stackable bool) (Item, error) {
	out := Item{ID: id, Source: s, Stackable: stackable}
	tag := "[equipment type]"
	if stackable {
		tag = "[stackable type]"
	}
	v := section(s.Cells, tag)
	if len(v) == 0 || v[0].Type != 6 {
		return out, fmt.Errorf("missing item type")
	}
	out.Kind = v[0].Text
	if n := section(s.Cells, "[stack limit]"); len(n) == 1 && n[0].Type == 0 && n[0].Value > 0 {
		out.StackLimit = uint32(n[0].Value)
	}
	if n := section(s.Cells, "[durability]"); len(n) == 1 && n[0].Type == 0 && n[0].Value >= 0 && n[0].Value <= 65535 {
		out.Durability = uint16(n[0].Value)
	}
	if n := section(s.Cells, "[minimum level]"); len(n) == 1 {
		out.MinimumLevel = n[0].Value
	}
	if !stackable && strings.Contains(out.Kind, "avatar") {
		return out, fmt.Errorf("avatar reward needs selection and space1 owner")
	}
	if !stackable {
		switch out.Kind {
		case "[weapon]", "[coat]", "[shoulder]", "[pants]", "[shoes]", "[waist]", "[amulet]", "[wrist]", "[ring]":
		default:
			return out, fmt.Errorf("equipment reward kind needs its own owner")
		}
	}
	for _, tag := range []string{"[expiration date]", "[usable period]", "[daily delete item]"} {
		if len(section(s.Cells, tag)) > 0 {
			return out, fmt.Errorf("reward expiry not yet stored per instance")
		}
	}
	if stackable {
		if _, _, ok := StackableSlotRange(out.Kind); !ok {
			return out, fmt.Errorf("reward bag page absent")
		}
	}
	return out, nil
}
func LoadBoxRules(path, hash string) (BoxRules, error) {
	var c BoxRules
	b, e := os.ReadFile(path)
	if e != nil {
		return c, e
	}
	if e = json.Unmarshal(b, &c); e != nil {
		return c, e
	}
	if c.Source.Checksum != hash {
		return c, fmt.Errorf("box PVF mismatch")
	}
	return c, nil
}
