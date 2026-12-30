package dnfbridge

// 2370「每日签到得好礼」/ 2208「每周签到得好礼」奖励热配置。
//
// gm-config.json（游戏服每次结算现读，改配置立即生效，不需要重启）：
//
//	"dailyAttendanceReward": {          // 活动 2370（每日通关2次推荐地下城签到）
//	  "enabled": true,
//	  "fallbackToPVF": true,
//	  "daily": [ {"kind":"item","itemId":490010051,"count":1}, ... 最多28条 ], // 按"累计已签到第 N 天"取
//	  "bonus": [ {"threshold":7,"kind":"item","itemId":490010058,"count":1},
//	             {"threshold":14,...}, {"threshold":21,...} ]       // 累计 7/14/21 天额外奖励
//	}
//
//	"weeklyAttendanceReward": {         // 活动 2208（每周通关4次推荐地下城签到，10周）
//	  "enabled": true,
//	  "fallbackToPVF": true,
//	  "weeks": [ {"week":1,"kind":"item","itemId":490009970,"count":1}, ... 最多10条 ],
//	  "bonus": [ {"week":3,"kind":"item","itemId":490009980,"count":1},
//	             {"week":6,...}, {"week":9,...} ]
//	}
//
// 未配置/非法/关闭 -> 回退服务端 PVF 原表（daily: chn_dailyattendanceanytimeevent.evt，
// weekly: chn_totalattendance.evt）。第一版这两个活动只支持 item（邮件附件）奖励；
// gold/cera 已在 2347/228 路径支持，后续需要再扩展。

import (
	"encoding/json"
	"strings"

	onlineevent "longheng.io/server/internal/modules/dnf/onlineevent"
)

const (
	gmDailyAttendanceRewardKey  = "dailyAttendanceReward"
	gmWeeklyAttendanceRewardKey = "weeklyAttendanceReward"
)

type gmMonthlyRewardConfig struct {
	Enabled       bool
	FallbackToPVF bool
	// Daily[i] 对应"累计已签到第 i+1 天"；nil 表示回退 PVF。
	Daily [28]*onlineevent.AttendancePVFItemReward
	// Bonus 按阈值 7/14/21 覆盖；nil 表示回退 PVF。
	Bonus [3]*onlineevent.AttendancePVFItemReward
}

type gmWeeklyRewardConfig struct {
	Enabled       bool
	FallbackToPVF bool
	Weeks         [10]*onlineevent.AttendancePVFItemReward
	// Bonus 按 3/6/9 周覆盖。
	Bonus [3]*onlineevent.AttendancePVFItemReward
}

func gmLoadMonthlyRewardConfig() gmMonthlyRewardConfig {
	config := gmMonthlyRewardConfig{FallbackToPVF: true}
	data, _, err := gmReadFirstAvailable(gmGmConfigPath(), "configs/gm-config.json")
	if err != nil {
		return config
	}
	var raw struct {
		DailyAttendanceReward *struct {
			Enabled       *bool `json:"enabled"`
			FallbackToPVF *bool `json:"fallbackToPVF"`
			Daily         []struct {
				Kind   string           `json:"kind"`
				ItemID gmFlexibleInt64  `json:"itemId"`
				Count  *gmFlexibleInt64 `json:"count"`
			} `json:"daily"`
			Bonus []struct {
				Threshold gmFlexibleInt64  `json:"threshold"`
				Kind      string           `json:"kind"`
				ItemID    gmFlexibleInt64  `json:"itemId"`
				Count     *gmFlexibleInt64 `json:"count"`
			} `json:"bonus"`
		} `json:"dailyAttendanceReward"`
	}
	if err := json.Unmarshal(data, &raw); err != nil || raw.DailyAttendanceReward == nil {
		return config
	}
	cfg := raw.DailyAttendanceReward
	if cfg.Enabled != nil {
		config.Enabled = *cfg.Enabled
	}
	if cfg.FallbackToPVF != nil {
		config.FallbackToPVF = *cfg.FallbackToPVF
	}
	for i, entry := range cfg.Daily {
		if i >= 28 {
			break
		}
		reward, ok := gmMonthlyItemReward(entry.Kind, int64(entry.ItemID), entry.Count)
		if !ok {
			continue
		}
		config.Daily[i] = reward
	}
	for _, entry := range cfg.Bonus {
		index := gmMonthlyBonusIndex(int64(entry.Threshold))
		if index < 0 {
			continue
		}
		reward, ok := gmMonthlyItemReward(entry.Kind, int64(entry.ItemID), entry.Count)
		if !ok {
			continue
		}
		config.Bonus[index] = reward
	}
	return config
}

func gmLoadWeeklyRewardConfig() gmWeeklyRewardConfig {
	config := gmWeeklyRewardConfig{FallbackToPVF: true}
	data, _, err := gmReadFirstAvailable(gmGmConfigPath(), "configs/gm-config.json")
	if err != nil {
		return config
	}
	var raw struct {
		WeeklyAttendanceReward *struct {
			Enabled       *bool `json:"enabled"`
			FallbackToPVF *bool `json:"fallbackToPVF"`
			Weeks         []struct {
				Week   gmFlexibleInt64  `json:"week"`
				Kind   string           `json:"kind"`
				ItemID gmFlexibleInt64  `json:"itemId"`
				Count  *gmFlexibleInt64 `json:"count"`
			} `json:"weeks"`
			Bonus []struct {
				Week   gmFlexibleInt64  `json:"week"`
				Kind   string           `json:"kind"`
				ItemID gmFlexibleInt64  `json:"itemId"`
				Count  *gmFlexibleInt64 `json:"count"`
			} `json:"bonus"`
		} `json:"weeklyAttendanceReward"`
	}
	if err := json.Unmarshal(data, &raw); err != nil || raw.WeeklyAttendanceReward == nil {
		return config
	}
	cfg := raw.WeeklyAttendanceReward
	if cfg.Enabled != nil {
		config.Enabled = *cfg.Enabled
	}
	if cfg.FallbackToPVF != nil {
		config.FallbackToPVF = *cfg.FallbackToPVF
	}
	for _, entry := range cfg.Weeks {
		week := int64(entry.Week)
		if week < 1 || week > 10 {
			continue
		}
		reward, ok := gmMonthlyItemReward(entry.Kind, int64(entry.ItemID), entry.Count)
		if !ok {
			continue
		}
		config.Weeks[week-1] = reward
	}
	for _, entry := range cfg.Bonus {
		week := int64(entry.Week)
		index := -1
		switch week {
		case 3:
			index = 0
		case 6:
			index = 1
		case 9:
			index = 2
		}
		if index < 0 {
			continue
		}
		reward, ok := gmMonthlyItemReward(entry.Kind, int64(entry.ItemID), entry.Count)
		if !ok {
			continue
		}
		config.Bonus[index] = reward
	}
	return config
}

func gmMonthlyBonusIndex(threshold int64) int {
	switch threshold {
	case 7:
		return 0
	case 14:
		return 1
	case 21:
		return 2
	}
	return -1
}

func gmMonthlyItemReward(kind string, itemID int64, count *gmFlexibleInt64) (*onlineevent.AttendancePVFItemReward, bool) {
	if kind != "" && !strings.EqualFold(strings.TrimSpace(kind), "item") {
		return nil, false
	}
	if itemID <= 0 || itemID > 0xffffffff {
		return nil, false
	}
	value := int64(1)
	if count != nil && int64(*count) > 0 {
		value = int64(*count)
	}
	return &onlineevent.AttendancePVFItemReward{ItemID: itemID, Count: value}, true
}

// gmApplyMonthlyRewardOverrides 返回应用了热配置的 2370 catalog 副本（不修改缓存的原对象）。
func gmApplyMonthlyRewardOverrides(config gmMonthlyRewardConfig, catalog *onlineevent.MonthlyCatalog) *onlineevent.MonthlyCatalog {
	if config.Enabled && catalog != nil {
		copy := *catalog
		for i := 0; i < 28; i++ {
			if config.Daily[i] != nil {
				copy.Daily[i] = *config.Daily[i]
			}
		}
		if config.Bonus[0] != nil {
			copy.Bonus[0] = *config.Bonus[0]
		}
		if config.Bonus[1] != nil {
			copy.Bonus[1] = *config.Bonus[1]
		}
		if config.Bonus[2] != nil {
			copy.Bonus[2] = *config.Bonus[2]
		}
		return &copy
	}
	return catalog
}

// gmApplyWeeklyRewardOverrides 返回应用了热配置的 2208 catalog 副本。
func gmApplyWeeklyRewardOverrides(config gmWeeklyRewardConfig, catalog *onlineevent.WeeklyCatalog) *onlineevent.WeeklyCatalog {
	if config.Enabled && catalog != nil {
		copy := *catalog
		for i := 0; i < 10; i++ {
			if config.Weeks[i] != nil {
				copy.Rewards[i] = *config.Weeks[i]
			}
		}
		for i := 0; i < 3; i++ {
			if config.Bonus[i] != nil {
				copy.Bonus[i] = *config.Bonus[i]
			}
		}
		return &copy
	}
	return catalog
}
