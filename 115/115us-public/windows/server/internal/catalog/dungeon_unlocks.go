package catalog

import (
	"encoding/json"
	"errors"
	"fmt"
	"os"
)

// DungeonUnlock 是一条难度解锁门槛；运行时是否已解锁只看 character_dungeon_unlocks。
type DungeonUnlock struct {
	Difficulty    int    `json:"difficulty"`
	Name          string `json:"name"`
	MinLevel      int    `json:"min_level"`
	RequiredQuest int    `json:"required_quest"`
	Message       string `json:"message"`
}

// DungeonEntryLimit 是某个副本的自然日/自然周**进入次数上限**（0 = 该档不限制）。
//
// 为什么放在本文件而不是 PVF：服务端 DungeonDefinition 没有次数字段，源里的
// `[clear count]` 根本不会被解析，PVF 限流这条路走不通；次数是运维策略
// （server/AGENTS.md 允许「策略/上限」类配置），所以和难度门槛一起放在
// 本文件里，由 ApplyEntryLimits 在加载期注入 DungeonDefinition。
// 运行期状态不在这里：计数以 character_dungeon_entries 表为准。
type DungeonEntryLimit struct {
	DungeonID   uint32 `json:"dungeon_id"`
	DailyLimit  uint32 `json:"daily_limit"`
	WeeklyLimit uint32 `json:"weekly_limit"`
}

// DungeonUnlocks 是 configs/dungeon_unlocks.json 的运行时形态。
type DungeonUnlocks struct {
	Version      int                 `json:"version"`
	Difficulties []DungeonUnlock     `json:"difficulties"`
	EntryLimits  []DungeonEntryLimit `json:"entry_limits"`
	FinalPool    struct {
		Difficulty int `json:"difficulty"`
		MinLevel   int `json:"min_level"`
	} `json:"final_pool"`
}

// LoadDungeonUnlocks 读取并校验难度门槛；难度必须 0..3 各一条且按序排列。
func LoadDungeonUnlocks(path string) (*DungeonUnlocks, error) {
	raw, err := os.ReadFile(path)
	if err != nil {
		return nil, fmt.Errorf("read dungeon unlocks config: %w", err)
	}
	var doc DungeonUnlocks
	if err := json.Unmarshal(raw, &doc); err != nil {
		return nil, fmt.Errorf("decode dungeon unlocks config %s: %w", path, err)
	}
	if err := doc.validate(); err != nil {
		return nil, fmt.Errorf("dungeon unlocks config %s: %w", path, err)
	}
	return &doc, nil
}

func (d *DungeonUnlocks) validate() error {
	if d.Version != 1 {
		return fmt.Errorf("version must be 1, got %d", d.Version)
	}
	if len(d.Difficulties) != 4 {
		return fmt.Errorf("difficulties must contain 4 entries, got %d", len(d.Difficulties))
	}
	for i, entry := range d.Difficulties {
		if entry.Difficulty != i {
			return fmt.Errorf("difficulties[%d] must declare difficulty %d, got %d", i, i, entry.Difficulty)
		}
		if entry.Name == "" {
			return fmt.Errorf("difficulties[%d].name is required", i)
		}
		if entry.MinLevel < 1 || entry.MinLevel > 115 {
			return fmt.Errorf("difficulties[%d].min_level must be in [1,115], got %d", i, entry.MinLevel)
		}
		if i > 0 && entry.MinLevel < d.Difficulties[i-1].MinLevel {
			return fmt.Errorf("difficulties[%d].min_level must not decrease", i)
		}
		if entry.RequiredQuest < 0 {
			return fmt.Errorf("difficulties[%d].required_quest must be >= 0", i)
		}
		if entry.RequiredQuest > 0 && entry.Message == "" {
			return fmt.Errorf("difficulties[%d].message is required when required_quest is set", i)
		}
	}
	if d.FinalPool.Difficulty < 0 || d.FinalPool.Difficulty > 3 {
		return fmt.Errorf("final_pool.difficulty must be in [0,3], got %d", d.FinalPool.Difficulty)
	}
	if d.FinalPool.MinLevel < 1 || d.FinalPool.MinLevel > 115 {
		return fmt.Errorf("final_pool.min_level must be in [1,115], got %d", d.FinalPool.MinLevel)
	}
	seenLimit := make(map[uint32]bool, len(d.EntryLimits))
	for i, lim := range d.EntryLimits {
		if lim.DungeonID == 0 {
			return fmt.Errorf("entry_limits[%d].dungeon_id must be > 0", i)
		}
		if lim.DailyLimit == 0 && lim.WeeklyLimit == 0 {
			return fmt.Errorf("entry_limits[%d]: dungeon %d declares neither daily_limit nor weekly_limit", i, lim.DungeonID)
		}
		if lim.DailyLimit > 100 || lim.WeeklyLimit > 100 {
			return fmt.Errorf("entry_limits[%d]: limits must be <= 100, got daily %d weekly %d", i, lim.DailyLimit, lim.WeeklyLimit)
		}
		if seenLimit[lim.DungeonID] {
			return fmt.Errorf("entry_limits[%d]: duplicate dungeon_id %d", i, lim.DungeonID)
		}
		seenLimit[lim.DungeonID] = true
	}
	return nil
}

// EntryLimit 返回某副本的进本次数上限；未配置时 ok=false（= 不限制）。
func (d *DungeonUnlocks) EntryLimit(dungeonID uint32) (DungeonEntryLimit, bool) {
	if d == nil {
		return DungeonEntryLimit{}, false
	}
	for _, lim := range d.EntryLimits {
		if lim.DungeonID == dungeonID {
			return lim, true
		}
	}
	return DungeonEntryLimit{}, false
}

// ApplyEntryLimits 在副本目录加载完成后把策略里的次数上限写进 DungeonDefinition。
//
// 只做加载期一次性注入：运行期只读 Definition 的 DailyLimit/WeeklyLimit，不再回头
// 查配置。entry_limits 指向一个当前 PVF 不存在的副本时**直接报错** —— 否则配置写错
// 只会表现为「那个副本其实没限流」，是最难发现的一类失效。
func (d *DungeonUnlocks) ApplyEntryLimits(c *DungeonCatalog) error {
	if d == nil || len(d.EntryLimits) == 0 {
		return nil
	}
	if c == nil {
		return errors.New("entry_limits is configured but the dungeon catalog is not assembled")
	}
	for _, lim := range d.EntryLimits {
		def, ok := c.Dungeons[lim.DungeonID]
		if !ok {
			return fmt.Errorf("entry_limits refers to dungeon %d, which is absent from the loaded dungeon catalog", lim.DungeonID)
		}
		def.DailyLimit = lim.DailyLimit
		def.WeeklyLimit = lim.WeeklyLimit
		c.Dungeons[lim.DungeonID] = def
	}
	return nil
}

// Difficulty 返回指定难度的门槛配置。
func (d *DungeonUnlocks) Difficulty(level int) (DungeonUnlock, bool) {
	if level < 0 || level >= len(d.Difficulties) {
		return DungeonUnlock{}, false
	}
	return d.Difficulties[level], true
}
