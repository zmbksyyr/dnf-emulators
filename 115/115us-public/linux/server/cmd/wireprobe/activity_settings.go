// [115US-NEW:activity-noti108] 二开新增（上游基线无此文件）
package main

// activity-settings.json —— 5051 活动管理选项卡的持久化配置（2026-10-18）。
//
// gmtool 网页后台「活动管理」选项卡读写本文件；网关在 loadConfig **之前**应用它：
// 把文件里的键以环境变量形式注入进程（进程环境里已有同名变量时跳过 —— 部署 profile
// /启动会话的显式设置仍然优先）。这样 loadConfig 既有优先级链完全复用：
//
//	默认值 < activity-settings.json（转环境变量） < 进程环境 < 命令行 flags
//
// 文件格式（gmtool 侧同步维护）：
//
//	{"comment": "...", "settings": {"DFO_BOOSTUP_CHALLENGE": "1", ...}}
//
// 生效方式：活动参数多在启动期准备（PVF 域、活动表构造），改完配置需重启网关。
import (
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
)

// activitySettingsPath 是活动配置的固定位置（相对网关工作目录，部署与本地一致）。
const activitySettingsPath = "configs/activity-settings.json"

// activitySettingsFile 是磁盘上的 JSON 形状。
type activitySettingsFile struct {
	Comment  string            `json:"comment,omitempty"`
	Settings map[string]string `json:"settings"`
}

// applyActivitySettings 读 configs/activity-settings.json 并把缺失的键注入进程环境。
// 返回 (注入的键数, 错误)。设计纪律：文件缺失 = 无配置（正常）；文件损坏 = 打日志
// 降级继续，**绝不阻断启动**（与网关其余解析分支同一口径）。
func applyActivitySettings() (int, error) {
	defer loadDungeonTicketPolicy()
	raw, err := os.ReadFile(activitySettingsPath)
	if err != nil {
		if os.IsNotExist(err) {
			return 0, nil
		}
		return 0, fmt.Errorf("activity settings: %w", err)
	}
	var file activitySettingsFile
	if err := json.Unmarshal(raw, &file); err != nil {
		return 0, fmt.Errorf("activity settings %s: %w", filepath.Base(activitySettingsPath), err)
	}
	applied := 0
	for key, value := range file.Settings {
		if key == "" || value == "" {
			continue
		}
		if os.Getenv(key) != "" {
			continue // 显式环境（部署 profile / 启动会话）优先
		}
		if err := os.Setenv(key, value); err != nil {
			return applied, fmt.Errorf("activity settings %s: %w", key, err)
		}
		applied++
	}
	return applied, nil
}
