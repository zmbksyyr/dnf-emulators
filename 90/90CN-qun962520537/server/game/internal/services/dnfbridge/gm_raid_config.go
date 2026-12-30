package dnfbridge

import (
	"errors"
	"fmt"
	"strconv"
	"strings"
	"time"

	"longheng.io/server/internal/modules/dnf/raid"
)

// raidConfig is separate from the older, slot-based raidReward section.
// A missing section leaves all PVF rules and the legacy rewards intact.
type gmRaidDocument struct {
	Version   uint64                  `json:"version"`
	UpdatedAt string                  `json:"updatedAt"`
	UpdatedBy string                  `json:"updatedBy"`
	Raids     map[string]*gmRaidRules `json:"raids"`
}

type gmRaidRules struct {
	MemberMin    int          `json:"memberMin"`
	RewardDay    int          `json:"rewardDay"`
	RewardWeek   int          `json:"rewardWeek"`
	OpenTime     string       `json:"openTime"`
	OpenDay      []int        `json:"openDay"`
	NeedTime     []int        `json:"needTime"`
	TeamReward1  []gmRaidPick `json:"teamReward1"`
	RaidReward1  []gmRaidPick `json:"raidReward1"`
	TeamReward2  []gmRaidPick `json:"teamReward2"`
	RaidReward2  []gmRaidPick `json:"raidReward2"`
	AppendReward []gmRaidPick `json:"appendReward"`
}

type gmRaidPick struct {
	ItemID uint32 `json:"itemId"`
	Count  uint32 `json:"count"`
	Weight int    `json:"weight"`
	Kind   int    `json:"kind"`
}

const gmRaidWeight = 100000

var gmRaidZone = time.FixedZone("UTC+8", 8*60*60)

func defaultGMRaids() gmRaidDocument {
	mk := func(first, rest, last int) *gmRaidRules {
		return &gmRaidRules{MemberMin: 2, RewardDay: 10, RewardWeek: 5, OpenTime: "00:00:00-23:59:59",
			OpenDay: []int{1, 2, 3, 4, 5, 6, 7}, NeedTime: []int{first, rest, last},
			TeamReward1: []gmRaidPick{}, RaidReward1: []gmRaidPick{}, TeamReward2: []gmRaidPick{}, RaidReward2: []gmRaidPick{}, AppendReward: []gmRaidPick{}}
	}
	return gmRaidDocument{Raids: map[string]*gmRaidRules{"anton": mk(2400, 600, 2400), "luke": mk(2100, 600, 2400), "fiendwar": mk(3600, 0, 0)}}
}

func (c *gmRaidRules) pools() [][]gmRaidPick {
	return [][]gmRaidPick{c.TeamReward1, c.RaidReward1, c.TeamReward2, c.RaidReward2, c.AppendReward}
}

func (d gmRaidDocument) validate() error {
	if len(d.Raids) != 3 {
		return errors.New("须同时提交安图恩、卢克和超时空的配置")
	}
	for _, spec := range []struct {
		key, label string
		max        int
	}{{"anton", "安图恩", 20}, {"luke", "卢克", 8}, {"fiendwar", "超时空", 8}} {
		c := d.Raids[spec.key]
		if c == nil {
			return fmt.Errorf("缺失%s配置", spec.label)
		}
		if c.MemberMin < 1 || c.MemberMin > spec.max || c.RewardDay < 0 || c.RewardDay > 9999 || c.RewardWeek < 0 || c.RewardWeek > 9999 {
			return fmt.Errorf("%s开团人数或翻牌次数超出范围", spec.label)
		}
		if len(c.OpenDay) == 0 || len(c.OpenDay) > 7 {
			return fmt.Errorf("%s开放日无效", spec.label)
		}
		var days [8]bool
		for _, weekday := range c.OpenDay {
			if weekday < 1 || weekday > 7 || days[weekday] {
				return fmt.Errorf("%s开放日有误或重复", spec.label)
			}
			days[weekday] = true
		}
		start, end, ok := strings.Cut(c.OpenTime, "-")
		_, e1 := time.Parse("15:04:05", start)
		_, e2 := time.Parse("15:04:05", end)
		if !ok || len(start) != 8 || len(end) != 8 || e1 != nil || e2 != nil || start >= end {
			return fmt.Errorf("%s需按当天起止时间设置开放时段", spec.label)
		}
		if len(c.NeedTime) != 3 {
			return fmt.Errorf("%s需要三个时长值", spec.label)
		}
		for i, t := range c.NeedTime {
			if spec.key == "fiendwar" && i != 0 {
				if t != 0 {
					return errors.New("超时空仅有一阶段，中场和二阶段应填 0")
				}
				continue
			}
			if t < 1 || t > 86400 {
				return fmt.Errorf("%s阶段及中场时长须为 1 到 86400 秒", spec.label)
			}
		}
		if spec.key == "fiendwar" && len(c.TeamReward2)+len(c.RaidReward2) > 0 {
			return errors.New("超时空不支持二阶段奖池")
		}
		names := []string{"一阶段小队", "一阶段团本", "二阶段小队", "二阶段团本", "金牌追加"}
		for i, pool := range c.pools() {
			if len(pool) == 0 {
				continue
			}
			if len(pool) > 100 {
				return fmt.Errorf("%s%s最多 100 行", spec.label, names[i])
			}
			sum, rest := 0, 0
			for j, row := range pool {
				if row.ItemID < 1 || row.ItemID > 2147483647 || row.Count < 1 || row.Count > raidRewardMaxEntryCount || row.Kind < 0 || row.Kind > 1 || (i == 4 && row.Kind != 0) || row.Weight == 0 || row.Weight < -1 || row.Weight > gmRaidWeight {
					return fmt.Errorf("%s%s第 %d 行的道具、数量、权重或牌型有误", spec.label, names[i], j+1)
				}
				if row.Weight == -1 {
					rest++
				} else {
					sum += row.Weight
				}
			}
			if rest > 1 || rest == 1 && sum >= gmRaidWeight || rest == 0 && sum != gmRaidWeight {
				return fmt.Errorf("%s%s总权重应为 100000，最多一行可用 -1 补足余量", spec.label, names[i])
			}
		}
	}
	return nil
}

func (s *Service) validateRaidItems(doc gmRaidDocument) error {
	roots := []uint32{}
	for _, r := range doc.Raids {
		for _, pool := range r.pools() {
			for _, row := range pool {
				roots = append(roots, row.ItemID)
			}
		}
	}
	if len(roots) == 0 {
		return nil
	}
	catalog, err := s.currentPVFItemCatalog()
	if err != nil || validateCurrentRaidRewardContents(catalog, roots, time.Now()) != nil {
		return errors.New("奖励包含当前 PVF 无法发放的道具或礼盒，请检查道具编号和礼盒内容")
	}
	return nil
}

// Each multiplayer battle takes one immutable snapshot before charging its
// members. A save cannot change the clock, card draws or retries mid-run.
func readGMRaidRules(mode byte) *gmRaidRules {
	sections, err := readGMSections()
	if err != nil || sections[gmRaidSection] == nil {
		return nil
	}
	var doc gmRaidDocument
	if decodeGMSection(sections[gmRaidSection], &doc) != nil || doc.validate() != nil {
		return nil
	}
	return doc.Raids[raidRewardConfigKeyForMode(mode)]
}

func (c *gmRaidRules) admit(now time.Time, members int) error {
	if c == nil {
		return nil
	}
	local := now.In(gmRaidZone)
	weekday := (int(local.Weekday())+6)%7 + 1
	today := false
	for _, d := range c.OpenDay {
		if d == weekday {
			today = true
			break
		}
	}
	clock := local.Format("15:04:05")
	if !today || clock < c.OpenTime[:8] || clock > c.OpenTime[9:] {
		return &raidStartRejection{message: "当前不在该攻坚战的开放时间内"}
	}
	if members < c.MemberMin {
		return &raidStartRejection{message: fmt.Sprintf("攻坚人数不足，至少需要%d人", c.MemberMin)}
	}
	return nil
}

// Count committed reward receipts by instance. Multiple phases, team cards,
// extra rewards and receipt replays do not use multiple attempts. Ticket
// refunds and metadata keys never count as a reward. PVF entry limits and
// the weekly clear ledger remain independent checks.
func (c *gmRaidRules) admitRewards(stats map[string]int64, mode byte, id uint16, now time.Time, policy raid.WeeklyPolicy) error {
	if c == nil {
		return nil
	}
	week, err := raid.WeeklyEpoch(now, policy)
	if err != nil {
		return err
	}
	local := now.In(gmRaidZone).Add(-6 * time.Hour)
	day := time.Date(local.Year(), local.Month(), local.Day(), 6, 0, 0, 0, gmRaidZone).Unix()
	prefix := "raid_reward_v1_" + strconv.Itoa(int(mode)) + "_"
	byInstance := make(map[string]int64)
	for key, stamp := range stats {
		if stamp <= 0 || !strings.HasPrefix(key, prefix) || len(key) != len(prefix)+36 {
			continue
		}
		tail := key[len(prefix):]
		if tail[32] != '_' || tail[34] != '_' || (tail[33] != '0' && tail[33] != '1') || (tail[35] != '1' && tail[35] != '3' && tail[35] != '5') {
			continue
		}
		instance := tail[:32]
		if prior := byInstance[instance]; prior == 0 || stamp < prior {
			byInstance[instance] = stamp
		}
	}
	daily, weekly := 0, 0
	for _, stamp := range byInstance {
		if stamp >= day {
			daily++
		}
		if stamp >= week {
			weekly++
		}
	}
	if daily >= c.RewardDay {
		return &raidStartRejection{message: "队员今日翻牌奖励次数已用完", members: []uint16{id}}
	}
	if weekly >= c.RewardWeek {
		return &raidStartRejection{message: "队员本周翻牌奖励次数已用完", members: []uint16{id}}
	}
	return nil
}
