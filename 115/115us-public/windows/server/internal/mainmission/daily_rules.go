package mainmission

import "fmt"

type ChangeCost struct{ Count, Gold int32 }
type DailyRules struct {
	FreeChanges, MaxBreakCount, BreakBonus, RandomGroupPoolCount int32
	ChangeCosts                                                  []ChangeCost
	LimitBonusDays                                               map[string]bool
	LimitBonusRewards                                            []Reward
}

// DailyRules parses policy values without guessing how the native server
// selects a slot or consumes a refresh count. In particular, the fee table is
// retained as pairs until its threshold semantics are independently verified.
func (t Track) DailyRules() (DailyRules, error) {
	var r DailyRules
	var err error
	if r.FreeChanges, err = requiredInt(t.Fields, "free change mission count"); err != nil {
		return r, err
	}
	if r.MaxBreakCount, err = requiredInt(t.Fields, "max accumulated break count"); err != nil {
		return r, err
	}
	if r.BreakBonus, err = requiredInt(t.Fields, "using break count bonus"); err != nil {
		return r, err
	}
	if r.RandomGroupPoolCount, err = requiredInt(t.Fields, "random group pool count"); err != nil {
		return r, err
	}
	if r.FreeChanges < 0 || r.MaxBreakCount < 0 || r.BreakBonus < 0 || r.RandomGroupPoolCount < 1 {
		return r, fmt.Errorf("invalid daily main mission limits")
	}
	f, err := oneField(t.Fields, "change mission gold")
	if err != nil {
		return r, err
	}
	if len(f.Values) == 0 || len(f.Values)%2 != 0 || len(f.Children) != 0 {
		return r, fmt.Errorf("invalid change mission gold table")
	}
	var previous int32
	for i := 0; i < len(f.Values); i += 2 {
		count, e := tokenInt(f.Values[i])
		if e != nil {
			return r, e
		}
		gold, e := tokenInt(f.Values[i+1])
		if e != nil {
			return r, e
		}
		if count <= previous || gold < 0 {
			return r, fmt.Errorf("invalid/unsorted change mission cost")
		}
		previous = count
		r.ChangeCosts = append(r.ChangeCosts, ChangeCost{count, gold})
	}
	f, err = oneField(t.Fields, "limit bonus")
	if err != nil {
		return r, err
	}
	days, err := oneField(f.Children, "appear week day")
	if err != nil {
		return r, err
	}
	if len(days.Values)%2 != 0 {
		return r, fmt.Errorf("invalid bonus weekday table")
	}
	r.LimitBonusDays = map[string]bool{}
	for i := 0; i < len(days.Values); i += 2 {
		day, e := tokenText(days.Values[i])
		if e != nil {
			return r, e
		}
		flag, e := tokenText(days.Values[i+1])
		if e != nil {
			return r, e
		}
		switch day {
		case "SUN", "MON", "TUE", "WED", "THU", "FRI", "SAT":
		default:
			return r, fmt.Errorf("unknown weekday %q", day)
		}
		if flag != "TRUE" && flag != "FALSE" {
			return r, fmt.Errorf("invalid weekday flag")
		}
		if _, exists := r.LimitBonusDays[day]; exists {
			return r, fmt.Errorf("duplicate weekday %q", day)
		}
		r.LimitBonusDays[day] = flag == "TRUE"
	}
	if len(r.LimitBonusDays) != 7 {
		return r, fmt.Errorf("incomplete bonus weekday table")
	}
	rewards, err := oneField(f.Children, "clear reward")
	if err != nil {
		return r, err
	}
	r.LimitBonusRewards, err = parseItems(rewards)
	return r, err
}
