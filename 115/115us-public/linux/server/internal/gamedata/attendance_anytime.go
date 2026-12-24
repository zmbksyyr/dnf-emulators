package gamedata

import (
	"dfolan/internal/activity"
	"dfolan/internal/catalog"
	"dfolan/internal/catalog/pvf"
	"fmt"
)

// Native event 2370 (0417_InuyashaAttendance window reused by FindDigming).
// Rows are zero based with a fourth animation cell; they are not dated days.
func (s *Source) AttendanceAnytime(index catalog.ItemIndex) (*activity.RoutineRules, error) {
	if s == nil || s.archive == nil || index.Source.Checksum != s.Snapshot().Checksum {
		return nil, fmt.Errorf("anytime source mismatch")
	}
	list, e := catalog.ResolveScript(s.archive, "list/event.lst")
	if e != nil {
		return nil, e
	}
	rows, e := catalog.ParseIndex(list.Cells)
	if e != nil {
		return nil, e
	}
	p := ""
	for _, r := range rows {
		if r.ID == 2370 {
			p = r.Path
			break
		}
	}
	if p == "" {
		return nil, fmt.Errorf("native anytime event absent")
	}
	if len(p) < 6 || p[:6] != "event/" {
		p = "event/" + p
	}
	ts, e := s.archive.Tokens(p)
	if e != nil {
		return nil, e
	}
	rules, e := parseAnytime(ts, p)
	if e != nil {
		return nil, e
	}
	out := []activity.RoutineRules{rules}
	if e = s.bindRoutineActivities(out, index); e != nil {
		return nil, e
	}
	return &out[0], nil
}

func parseAnytime(ts []pvf.Token, p string) (activity.RoutineRules, error) {
	r := activity.RoutineRules{Kind: "daily", Table: p, SequentialDaily: true}
	sections := map[string][]pvf.Token{}
	tag := ""
	for _, t := range ts {
		if t.Type == 3 {
			tag = t.Text
			continue
		}
		sections[tag] = append(sections[tag], t)
	}
	fail := func() (activity.RoutineRules, error) { return r, fmt.Errorf("invalid native anytime source %s", p) }
	dates := sections["[event period]"]
	goal := sections["[daily proper dungeon limit]"]
	if len(dates) != 2 || dates[0].Type != 6 || dates[1].Type != 6 || len(goal) != 1 || goal[0].Type != 0 || goal[0].Value <= 0 {
		return fail()
	}
	r.Dates = activity.Dates{Start: dates[0].Text, End: dates[1].Text}
	r.ProperDungeonCount = uint32(goal[0].Value)
	title, msg := sections["[reward mail title]"], sections["[reward mail content]"]
	if len(title) != 1 || len(msg) != 1 || title[0].Text == "" || msg[0].Text == "" {
		return fail()
	}
	for _, spec := range []struct {
		tag   string
		daily bool
	}{{"[daily attendance reward]", true}, {"[accumulate attendance reward]", false}} {
		cells := sections[spec.tag]
		if len(cells) == 0 || len(cells)%4 != 0 {
			return fail()
		}
		for i := 0; i < len(cells); i += 4 {
			for _, c := range cells[i : i+4] {
				if c.Type != 0 || c.Value < 0 {
					return fail()
				}
			}
			m := activity.Milestone{Index: uint32(i/4 + 1), Reward: activity.Reward{Item: uint32(cells[i+1].Value), Count: uint32(cells[i+2].Value), MailTitle: title[0].Text, MailMessage: msg[0].Text}}
			if spec.daily {
				if cells[i].Value != int32(i/4) {
					return fail()
				}
				r.Daily = append(r.Daily, m)
			} else {
				m.Required = uint32(cells[i].Value)
				r.Cumulative = append(r.Cumulative, m)
			}
		}
	}
	if v := sections["[minimum level]"]; len(v) == 1 && v[0].Type == 0 && v[0].Value >= 0 {
		r.MinimumLevel = uint32(v[0].Value)
	}
	return r, nil
}
