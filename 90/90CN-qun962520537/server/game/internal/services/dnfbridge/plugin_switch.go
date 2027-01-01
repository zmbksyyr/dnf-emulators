package dnfbridge

import (
	"encoding/json"
	"os"
	"strings"
	"sync"
	"sync/atomic"
	"time"
)

// 服务端插件热开关：读 `gm/plugins.json`（可用 DNFBRIDGE_PLUGINS_CONFIG 覆盖路径），
// 按文件 mtime+size 缓存，改动后 2 秒内生效，不需要重启游戏服。
//
// 缺省（文件不存在 / 没写该插件 / 解析失败）= 开启，保证与未启用插件管理时的行为一致。
// GM 扩展 action 不暴露开关（恒开），见 handlePluginAdminAction。
const (
	pluginsConfigEnv     = "DNFBRIDGE_PLUGINS_CONFIG"
	pluginsConfigDefault = "gm/plugins.json"
	pluginsReloadEvery   = 2 * time.Second
)

type pluginState struct {
	Enabled map[string]bool
}

var (
	pluginStateCache atomic.Value // *pluginState
	pluginStateMu    sync.Mutex
	pluginStateStamp string
	pluginStateAt    time.Time
)

func pluginsConfigPath() string {
	if value := strings.TrimSpace(os.Getenv(pluginsConfigEnv)); value != "" {
		return value
	}
	return pluginsConfigDefault
}

func currentPluginState() *pluginState {
	if cached, ok := pluginStateCache.Load().(*pluginState); ok && cached != nil {
		if time.Since(pluginStateAt) < pluginsReloadEvery {
			return cached
		}
	}
	pluginStateMu.Lock()
	defer pluginStateMu.Unlock()
	if cached, ok := pluginStateCache.Load().(*pluginState); ok && cached != nil {
		if time.Since(pluginStateAt) < pluginsReloadEvery {
			return cached
		}
	}
	state := loadPluginState()
	pluginStateCache.Store(state)
	pluginStateAt = time.Now()
	return state
}

func loadPluginState() *pluginState {
	state := &pluginState{Enabled: map[string]bool{}}
	path := pluginsConfigPath()
	info, err := os.Stat(path)
	if err != nil {
		return state
	}
	raw, err := os.ReadFile(path)
	if err != nil {
		return state
	}
	var doc struct {
		Plugins map[string]struct {
			Enabled *bool `json:"enabled"`
		} `json:"plugins"`
	}
	if json.Unmarshal(raw, &doc) != nil {
		return state
	}
	for name, item := range doc.Plugins {
		if item.Enabled != nil {
			state.Enabled[name] = *item.Enabled
		}
	}
	pluginStateStamp = info.ModTime().Format(time.RFC3339Nano)
	return state
}

// pluginEnabled 报告某个插件当前是否开启；未配置 = 开启。
func pluginEnabled(name string) bool {
	state := currentPluginState()
	if state == nil {
		return true
	}
	value, ok := state.Enabled[name]
	if !ok {
		return true
	}
	return value
}
