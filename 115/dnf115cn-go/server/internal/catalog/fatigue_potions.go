package catalog

import (
	"dnflocal/internal/pvf"
	"encoding/json"
	"fmt"
	"os"
	"time"
)

type FatiguePotion struct {
	Template         uint32
	Source           Script
	Amount           uint16
	DailyUses        uint32
	CooldownMS       uint32
	MinimumLevel     uint32
	Village, Dungeon bool
	Expires          string
}
type FatiguePotions struct {
	Source  pvf.ArchiveSnapshot
	Items   map[uint32]FatiguePotion
	Pending map[uint32]string
}

func ParseFatiguePotion(id uint32, s Script) (FatiguePotion, error) {
	p := FatiguePotion{Template: id, Source: s}
	action := section(s.Cells, "[action type]")
	if len(action) != 2 || action[0].Text != "[add fatigue]" || action[1].Type != 0 || action[1].Value <= 0 || action[1].Value > 32767 {
		return p, fmt.Errorf("not a supported fatigue action")
	}
	p.Amount = uint16(action[1].Value)
	kind := section(s.Cells, "[stackable type]")
	if len(kind) != 2 || kind[0].Text != "[expert town potion]" {
		return p, fmt.Errorf("unsupported fatigue item kind")
	}
	for tag, dest := range map[string]*uint32{"[total usable count]": &p.DailyUses, "[cool time]": &p.CooldownMS, "[minimum level]": &p.MinimumLevel} {
		v := section(s.Cells, tag)
		if len(v) != 1 || v[0].Type != 0 || v[0].Value < 1 {
			return p, fmt.Errorf("missing positive %s", tag)
		}
		*dest = uint32(v[0].Value)
	}
	mode := section(s.Cells, "[use action packet]")
	if len(mode) != 1 || mode[0].Value != 1 {
		return p, fmt.Errorf("unsupported action packet mode")
	}
	if len(section(s.Cells, "[usable period]")) > 0 || len(section(s.Cells, "[need material]")) > 0 || len(section(s.Cells, "[daily delete item]")) > 0 {
		return p, fmt.Errorf("timed instance/material potion not yet modelled")
	}
	for _, v := range section(s.Cells, "[action usable place]") {
		switch v.Text {
		case "[village]":
			p.Village = true
		case "[dungeon]":
			p.Dungeon = true
		default:
			return p, fmt.Errorf("unsupported fatigue place")
		}
	}
	if !p.Village && !p.Dungeon {
		return p, fmt.Errorf("missing fatigue use place")
	}
	expiry := section(s.Cells, "[expiration date]")
	if len(expiry) > 0 {
		if len(expiry) != 1 || expiry[0].Text == "" {
			return p, fmt.Errorf("invalid fatigue expiration")
		}
		p.Expires = expiry[0].Text
		if _, e := time.ParseInLocation("2006-01-02 15:04:05", p.Expires, time.FixedZone("China", 8*3600)); e != nil {
			return p, e
		}
	}
	return p, nil
}
func LoadFatiguePotions(path, hash string) (FatiguePotions, error) {
	var c FatiguePotions
	b, e := os.ReadFile(path)
	if e != nil {
		return c, e
	}
	if e = json.Unmarshal(b, &c); e != nil {
		return c, e
	}
	if c.Source.Checksum != hash {
		return c, fmt.Errorf("fatigue source mismatch")
	}
	for id, p := range c.Items {
		v, e := ParseFatiguePotion(id, p.Source)
		if e != nil || v.Amount != p.Amount || v.DailyUses != p.DailyUses || v.CooldownMS != p.CooldownMS {
			return c, fmt.Errorf("invalid fatigue projection %d", id)
		}
		c.Items[id] = v
	}
	return c, nil
}
