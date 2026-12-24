// [115US-NEW:drop-rate] 二开新增（上游基线无此文件）
package main

// configs/drop-rates.json —— 5051 爆率控制选项卡的持久化配置（2026-10-20）。
//
// gmtool 网页后台「爆率控制」选项卡读写本文件；网关启动时加载一次，之后每 2 秒
// 检查文件修改时间，变化即热生效，无需重启网关。
//
// 文件格式（gmtool 侧同步维护）：
//
//	{
//	  "comment": "...",
//	  "item_percent": 500,
//	  "gold_percent": 200,
//	  "whitelist": [{"character_id": 12345, "item_percent": 1000, "gold_percent": 300}]
//	}
//
// 白名单命中时覆盖全局；百分比 100 = 1.00 倍，0 = 不改变（等价 1.00 倍）。
// 文件缺失 = 无配置（正常）；文件损坏 = 打日志并保留上次生效配置，绝不阻断启动。

import (
	"encoding/json"
	"fmt"
	"log"
	"os"
	"time"

	"dfolan/internal/modpolicy"
)

// dropRatesPath 是爆率配置的固定位置（相对网关工作目录，部署与本地一致）。
const dropRatesPath = "configs/drop-rates.json"

// dropRatesFile 是磁盘上的 JSON 形状。
type dropRatesFile struct {
	Comment     string `json:"comment,omitempty"`
	ItemPercent uint32 `json:"item_percent"`
	GoldPercent uint32 `json:"gold_percent"`
	Whitelist   []struct {
		CharacterID int64  `json:"character_id"`
		ItemPercent uint32 `json:"item_percent"`
		GoldPercent uint32 `json:"gold_percent"`
	} `json:"whitelist,omitempty"`
}

// loadDropRates 读 configs/drop-rates.json 并转成 modpolicy 规则。
// 文件缺失 = 返回零值（无配置）；文件损坏 = 返回错误，调用方保留上次配置。
func loadDropRates() (modpolicy.DropRateRules, map[int64]modpolicy.DropRateRules, error) {
	raw, err := os.ReadFile(dropRatesPath)
	if err != nil {
		if os.IsNotExist(err) {
			return modpolicy.DropRateRules{}, nil, nil
		}
		return modpolicy.DropRateRules{}, nil, fmt.Errorf("drop rates: %w", err)
	}
	var file dropRatesFile
	if err := json.Unmarshal(raw, &file); err != nil {
		return modpolicy.DropRateRules{}, nil, fmt.Errorf("drop rates %s: %w", dropRatesPath, err)
	}
	global := modpolicy.DropRateRules{
		ItemPercent: file.ItemPercent,
		GoldPercent: file.GoldPercent,
		Source:      "5051",
	}
	var whitelist map[int64]modpolicy.DropRateRules
	if len(file.Whitelist) > 0 {
		whitelist = make(map[int64]modpolicy.DropRateRules, len(file.Whitelist))
		for _, w := range file.Whitelist {
			if w.CharacterID <= 0 {
				continue
			}
			whitelist[w.CharacterID] = modpolicy.DropRateRules{
				ItemPercent: w.ItemPercent,
				GoldPercent: w.GoldPercent,
				Source:      "whitelist",
			}
		}
	}
	return global, whitelist, nil
}

// watchDropRates 在 goroutine 里每 2 秒检查一次文件修改时间，变化即热生效。
// 只在网关实例存活期间运行；调用方负责在退出时关闭 done 通道。
func watchDropRates(done <-chan struct{}) {
	// 启动时先加载一次。
	apply := func() {
		global, whitelist, err := loadDropRates()
		if err != nil {
			log.Printf("WARNING: %v（保留上次生效配置）", err)
			return
		}
		modpolicy.ConfigureDropRates(global, whitelist)
		log.Printf("drop rate rules: %s", modpolicy.DropRatesSummary())
	}
	apply()

	var lastMod time.Time
	if info, err := os.Stat(dropRatesPath); err == nil {
		lastMod = info.ModTime()
	}
	ticker := time.NewTicker(2 * time.Second)
	defer ticker.Stop()
	for {
		select {
		case <-done:
			return
		case <-ticker.C:
			info, err := os.Stat(dropRatesPath)
			if err != nil {
				if os.IsNotExist(err) && !lastMod.IsZero() {
					// 文件被删了：回到无配置状态。
					lastMod = time.Time{}
					modpolicy.ConfigureDropRates(modpolicy.DropRateRules{}, nil)
					log.Printf("drop rate rules: 关闭（配置文件已删除）")
				}
				continue
			}
			if info.ModTime().Equal(lastMod) {
				continue
			}
			lastMod = info.ModTime()
			apply()
		}
	}
}
