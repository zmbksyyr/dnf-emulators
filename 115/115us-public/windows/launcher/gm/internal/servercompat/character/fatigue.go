package character

import (
	"context"
	"dfolauncher/gm/internal/servercompat/storage"
	"encoding/json"
	"fmt"
	"os"
	"time"
	_ "time/tzdata"
)

type FatigueRules struct {
	DailyLimit uint16 `json:"daily_limit"`
	RoomCost   uint16 `json:"room_cost"`
	Timezone   string `json:"timezone"`
	ResetHour  int    `json:"reset_hour"`
	Source     string `json:"source"`
}
type FatigueService struct {
	Store    *storage.Store
	Rules    FatigueRules
	Location *time.Location
}

func LoadFatigueService(s *storage.Store, path string) (*FatigueService, error) {
	b, e := os.ReadFile(path)
	if e != nil {
		return nil, e
	}
	var r FatigueRules
	if e = json.Unmarshal(b, &r); e != nil {
		return nil, e
	}
	if r.DailyLimit == 0 || r.ResetHour < 0 || r.ResetHour > 23 || r.Timezone == "" || r.Source == "" {
		return nil, fmt.Errorf("invalid fatigue policy")
	}
	l, e := time.LoadLocation(r.Timezone)
	if e != nil {
		return nil, e
	}
	return &FatigueService{s, r, l}, nil
}
func (s *FatigueService) day(now time.Time) string {
	local := now.In(s.Location)
	if local.Hour() < s.Rules.ResetHour {
		local = local.AddDate(0, 0, -1)
	}
	return local.Format("2006-01-02")
}
func (s *FatigueService) Day(now time.Time) string { return s.day(now) }

// DailyLimit 按有效 Neo 契约计算上限，不修改当天消耗或叠加续费次数。
func (s *FatigueService) DailyLimit(ctx context.Context, account int64, now time.Time) (uint16, error) {
	premiums, err := s.Store.ActivePremiumSet(ctx, account, now)
	if err != nil {
		return 0, err
	}
	// 当前 premiumlist_new.etc 的 [fatigue]：Basic 50%，Plus 75%。
	// Plus 标准上限为 156 * 175 / 100 = 273；自定义基础上限沿用同一比例。
	percent := uint32(100)
	if premiums[storage.PremiumNeoPlus] {
		percent = 175
	} else if premiums[storage.PremiumNeoBasic] {
		percent = 150
	}
	return uint16(min(uint32(s.Rules.DailyLimit)*percent/100, 65535)), nil
}

func (s *FatigueService) State(ctx context.Context, account, id int64, now time.Time) (storage.FatigueState, error) {
	limit, err := s.DailyLimit(ctx, account, now)
	if err != nil {
		return storage.FatigueState{}, err
	}
	return s.Store.LoadFatigue(ctx, account, id, s.day(now), limit)
}
func (s *FatigueService) EnterRoom(ctx context.Context, account, id int64, run string, room uint32, exempt bool, now time.Time) (storage.FatigueState, bool, error) {
	limit, err := s.DailyLimit(ctx, account, now)
	if err != nil {
		return storage.FatigueState{}, false, err
	}
	cost := s.Rules.RoomCost
	if exempt {
		cost = 0
	} else if s.Store != nil && cost > 0 {
		if hasGrowth, _ := s.Store.HasActivePremium(ctx, account, storage.PremiumGrowth, now); hasGrowth {
			cost--
		}
	}
	return s.Store.ConsumeRoomFatigue(ctx, account, id, s.day(now), limit, run, room, cost)
}
