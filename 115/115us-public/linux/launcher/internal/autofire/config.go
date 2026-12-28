package autofire

import (
	"encoding/json"
	"fmt"
	"strings"

	"dfolauncher/internal/config"
)

// settingsField 是 launcher.settings.json 中本功能的字段名。
const settingsField = "autofire"

// 条目类型。
const (
	// TypeRapid 按住连发：按住某个键时，以固定间隔重复按该键。
	TypeRapid = "rapid"
	// TypeCombo 一键连招 / 一键搓招：按一次触发键，按顺序发送一组按键。
	//
	// 两者结构相同，区别只在"节奏"——技能连招建议 40~80ms（让每个技能都放出来），
	// 搓招（如 →→Z）建议 15~30ms（让游戏识别成一次连续输入）。
	TypeCombo = "combo"
)

// Step 是一键连招里的一个按键动作。
type Step struct {
	Key    string `json:"key"`    // 要按的键
	HoldMs int    `json:"holdMs"` // 按下保持的毫秒数
	GapMs  int    `json:"gapMs"`  // 与下一个动作之间的间隔
}

// Entry 是一条配置：要么「按住连发」，要么「一键连招 / 一键搓招」。
type Entry struct {
	Type string `json:"type"` // rapid | combo

	// rapid
	Key        string `json:"key"`        // 要连发的键
	IntervalMs int    `json:"intervalMs"` // 两次点击的间隔（含按下时间）
	HoldMs     int    `json:"holdMs"`     // 每次按下保持的毫秒数

	// combo
	Trigger string `json:"trigger"` // 触发键（按一次打一整套）
	Steps   []Step `json:"steps"`   // 按键序列

	Enabled bool `json:"enabled"`
}

// Config 是连发 / 连招功能的整体配置。
type Config struct {
	AutoPickup bool     `json:"autoPickup"` // 独立于连发，下次完整启动游戏环境生效
	Enabled    bool     `json:"enabled"`    // 启动器侧总开关
	Mute       bool     `json:"mute"`       // 静音：开关功能时不发提示音
	Hotkey     string   `json:"hotkey"`     // 总开关热键（默认 F10）
	Targets    []string `json:"targets"`    // 只有这些进程在前台时才发送
	Entries    []Entry  `json:"entries"`
}

// DefaultHotkey 是功能总开关的默认热键。
const DefaultHotkey = "F10"

// 默认节奏（毫秒）。
const (
	defaultRapidInterval = 30
	defaultRapidHold     = 15
	defaultStepHold      = 30
	defaultStepGap       = 40
)

// DefaultConfig 返回首次使用的默认配置：空列表，只做安全门控。
func DefaultConfig() Config {
	return Config{
		Enabled: false,
		Hotkey:  DefaultHotkey,
		Targets: []string{"dfo.exe"},
		Entries: []Entry{},
	}
}

// normalize 修正越界值（间隔过小会淹没游戏输入）。
// 同时兼容旧配置：早期版本用 mode:"hold"/"toggle" 表示按住连发/开关连发，
// 现在只有 rapid / combo 两种；缺 type 的一律按 rapid 处理（老配置不会失效）。
func (c *Config) normalize() {
	if len(c.Targets) == 0 {
		c.Targets = []string{"dfo.exe"}
	}
	c.Hotkey = strings.ToUpper(strings.TrimSpace(c.Hotkey))
	if c.Hotkey == "" {
		c.Hotkey = DefaultHotkey
	}
	if len(c.Entries) == 0 {
		c.Entries = []Entry{}
	}
	for i := range c.Entries {
		e := &c.Entries[i]
		if e.Type != TypeCombo {
			e.Type = TypeRapid
		}
		switch e.Type {
		case TypeCombo:
			e.Trigger = strings.ToUpper(strings.TrimSpace(e.Trigger))
			for j := range e.Steps {
				s := &e.Steps[j]
				s.Key = strings.ToUpper(strings.TrimSpace(s.Key))
				if s.HoldMs < 1 {
					s.HoldMs = defaultStepHold
				}
				if s.HoldMs > 500 {
					s.HoldMs = 500
				}
				if s.GapMs < 0 {
					s.GapMs = 0
				}
				if s.GapMs > 1000 {
					s.GapMs = 1000
				}
			}
		default:
			e.Key = strings.ToUpper(strings.TrimSpace(e.Key))
			if e.IntervalMs < 10 {
				e.IntervalMs = defaultRapidInterval
			}
			if e.IntervalMs > 1000 {
				e.IntervalMs = 1000
			}
			if e.HoldMs < 1 {
				e.HoldMs = defaultRapidHold
			}
			if e.HoldMs > e.IntervalMs {
				e.HoldMs = e.IntervalMs
			}
		}
	}
}

// Validate 检查配置是否可以运行，并拦住会互相打架的键位。
func (c Config) Validate() error {
	hotVK, err := ParseKey(c.Hotkey)
	if err != nil {
		return fmt.Errorf("总开关热键无效：%w", err)
	}
	rapidKeys := map[uint16]string{}   // 连发键 → 条目
	triggerKeys := map[uint16]string{} // 触发键 → 条目

	for i, e := range c.Entries {
		if !e.Enabled {
			continue
		}
		label := fmt.Sprintf("第 %d 条", i+1)
		if e.Type == TypeCombo {
			if e.Trigger == "" {
				return fmt.Errorf("第 %d 条（一键连招）必须设置触发键", i+1)
			}
			tvk, err := ParseKey(e.Trigger)
			if err != nil {
				return fmt.Errorf("%s的触发键无效：%w", label, err)
			}
			if tvk == hotVK {
				return fmt.Errorf("%s的触发键 %s 与总开关热键相同", label, KeyName(tvk))
			}
			if len(e.Steps) == 0 {
				return fmt.Errorf("第 %d 条（一键连招）至少要有一个按键步骤", i+1)
			}
			for j, s := range e.Steps {
				if _, err := ParseKey(s.Key); err != nil {
					return fmt.Errorf("%s的第 %d 个步骤无效：%w", label, j+1, err)
				}
			}
			triggerKeys[tvk] = label
			continue
		}
		vk, err := ParseKey(e.Key)
		if err != nil {
			return fmt.Errorf("%s的连发键无效：%w", label, err)
		}
		if vk == hotVK {
			return fmt.Errorf("%s的连发键 %s 与总开关热键相同", label, KeyName(vk))
		}
		rapidKeys[vk] = label
	}

	// 触发键与连发键不能重合：否则"按住 X 连发"会顺手触发掉一键连招
	for vk, label := range triggerKeys {
		if other, ok := rapidKeys[vk]; ok {
			return fmt.Errorf("%s的触发键 %s 与%s的连发键相同，二者会互相干扰",
				label, KeyName(vk), other)
		}
	}
	return nil
}

// remarshal 把 Doc 里读出的 any 转成目标结构（字段缺失即保持零值）。
func remarshal(v any, dst any) error {
	b, err := json.Marshal(v)
	if err != nil {
		return err
	}
	return json.Unmarshal(b, dst)
}

// Load 从 launcher.settings.json 读取配置（缺失时返回默认配置）。
func Load(root string) (Config, error) {
	cfg := DefaultConfig()
	d, err := config.LoadSettings(root)
	if err != nil {
		return cfg, err
	}
	raw := d.GetAny(settingsField)
	if raw == nil {
		return cfg, nil
	}
	if err := remarshal(raw, &cfg); err != nil {
		return DefaultConfig(), fmt.Errorf("读取连发配置失败：%w", err)
	}
	cfg.normalize()
	return cfg, nil
}

// Save 把配置写回 launcher.settings.json（保留文件中的其它字段）。
func Save(root string, cfg Config) error {
	cfg.normalize()
	d, err := config.LoadSettings(root)
	if err != nil {
		return err
	}
	d.Set(settingsField, cfg)
	return d.Save()
}
