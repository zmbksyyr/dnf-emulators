package catalog

import (
	"dnflocal/internal/pvf"
	"fmt"
	"path"
	"strings"
)

// CN55.9.19.0 function14706a530 selects these legacy dungeon IDs for jobs9/10.
// They are absent from tutorialflow.etc. All room IDs/content still come from
// this PVF, including the omitted start cells verified by [dungeon] membership.
func ImportLegacyTutorials(a *pvf.Archive, c *Starter, out *Dungeons) error {
	draw, e := a.Tokens("list/dungeon.lst")
	if e != nil {
		return e
	}
	dpaths, e := IndexedPaths(draw)
	if e != nil {
		return e
	}
	mraw, e := a.Tokens("list/map.lst")
	if e != nil {
		return e
	}
	mpaths, e := IndexedPaths(mraw)
	if e != nil {
		return e
	}
	// Town placement is the common current tutorial bootstrap, before the
	// legacy dungeon request. Do not invent a separate Seria destination.
	var common *Tutorial
	for _, p := range c.Professions {
		t, e := c.TutorialFor(p.Job, 0)
		if e != nil {
			continue
		}
		if common == nil {
			common = &t
		} else if t.Town != common.Town || t.Area != common.Area || t.X != common.X || t.Y != common.Y {
			return fmt.Errorf("no unique source tutorial bootstrap town")
		}
	}
	if common == nil {
		return fmt.Errorf("source tutorial bootstrap absent")
	}
	c.LegacyTutorials = map[string]Tutorial{}
	for _, selector := range []struct {
		Job     string
		Dungeon uint32
	}{{"[demonic swordman]", 10001}, {"[creator mage]", 10002}} {
		s, e := ReadScript(a, dpaths[selector.Dungeon])
		if e != nil {
			return e
		}
		d, e := projectDungeon(selector.Dungeon, s)
		if e != nil {
			return e
		}
		if len(d.Rooms) == 0 {
			return fmt.Errorf("legacy maze empty")
		}
		dir := path.Dir(strings.ToLower(mpaths[d.Rooms[0].ID]))
		suffix := fmt.Sprintf("(%d,%d)_start.map", d.Start[0], d.Start[1])
		var initial *Room
		for id, p := range mpaths {
			if path.Dir(strings.ToLower(p)) != dir || !strings.HasSuffix(strings.ToLower(p), suffix) {
				continue
			}
			m, e := ReadScript(a, p)
			if e != nil {
				return e
			}
			membership := section(m.Cells, "[dungeon]")
			if len(membership) != 1 || membership[0].Type != 0 || uint32(membership[0].Value) != d.ID {
				continue
			}
			if initial != nil {
				return fmt.Errorf("ambiguous legacy start map")
			}
			initial = &Room{ID: id, X: d.Start[0], Y: d.Start[1], Source: m}
		}
		if initial == nil {
			return fmt.Errorf("legacy start map not found for %d", d.ID)
		}
		d.Rooms = append([]Room{*initial}, d.Rooms...)
		for i := range d.Rooms {
			r := &d.Rooms[i]
			r.Source, e = ReadScript(a, mpaths[r.ID])
			if e != nil {
				return e
			}
			r.Monsters, e = projectMonsters(r.Source, d.Basis)
			if e != nil {
				return e
			}
		}
		out.Dungeons = append(out.Dungeons, d)
		t := *common
		t.Job = selector.Job
		t.Dungeon = selector.Dungeon
		t.Intro = ""
		t.IntroAfter = false
		t.FirstQuest = 0
		c.LegacyTutorials[selector.Job] = t
	}
	return nil
}
