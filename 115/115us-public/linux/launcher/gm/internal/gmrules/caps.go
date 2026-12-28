package gmrules

import (
	"encoding/json"
	"errors"
	"os"
	"path/filepath"
	"time"
)

// 能力位不是本工具猜出来的，而是「客户端补丁自己报的」：
// 补丁启动时把能力位写进 runtime/storage/dungeon-rules.caps.json，
// GM 只读它。理由：能力位决定界面上哪些控件可用、导入时哪些字段算非法，
// 这些判断必须以「实际会在客户端生效的那份补丁」为准，而不是以版本号猜。
const CapsFileName = "dungeon-rules.caps.json"

// CapabilityProfile 是能力位文件的信封。
type CapabilityProfile struct {
	// Source 写清楚是谁报的（例如 client-patch / launcher / manual）。
	Source string `json:"source,omitempty"`
	// PatchVersion 是客户端补丁自己的版本串，便于排查「补丁旧了」。
	PatchVersion string `json:"patchVersion,omitempty"`
	// UpdatedAt 是写入时间（RFC3339）。
	UpdatedAt string `json:"updatedAt,omitempty"`
	// Note 是补丁留给使用者的一句话说明。
	Note         string       `json:"note,omitempty"`
	Capabilities Capabilities `json:"capabilities"`
}

// Present 表示这份能力位是「真的有补丁上报过」，而不是默认全 false。
func (p CapabilityProfile) Present() bool {
	return p.Source != "" || p.PatchVersion != "" || p.Capabilities.Any()
}

// Summary 返回一行给界面用的人话。
func (p CapabilityProfile) Summary() string {
	if p.Source == "monster-fields" {
		return "21 项原生怪物属性已集成，开始实时后生效"
	}
	if !p.Present() {
		return "未检测到客户端难度补丁：规则可以正常编辑与导出，但暂时不会在游戏里生效"
	}
	who := p.Source
	if p.PatchVersion != "" {
		who += " " + p.PatchVersion
	}
	return "客户端难度补丁已就位（" + who + "）"
}

// CapsPath 返回能力位文件路径。
func CapsPath(storageDir string) string { return filepath.Join(storageDir, CapsFileName) }

// LoadCapabilities 读取能力位文件。文件不存在时返回零值 profile（全部不支持）。
func LoadCapabilities(storageDir string) (CapabilityProfile, error) {
	var profile CapabilityProfile
	data, err := os.ReadFile(CapsPath(storageDir))
	if err != nil {
		if os.IsNotExist(err) {
			return profile, nil
		}
		return profile, err
	}
	if err := json.Unmarshal(data, &profile); err != nil {
		return CapabilityProfile{}, err
	}
	return profile, nil
}

// SaveCapabilities 写入能力位文件（客户端补丁用；GM 侧只读，保留这个函数便于测试与手工演练）。
func SaveCapabilities(storageDir string, profile CapabilityProfile) error {
	if storageDir == "" {
		return errors.New("能力位目录为空")
	}
	profile.UpdatedAt = time.Now().Format(time.RFC3339)
	data, err := json.MarshalIndent(profile, "", "  ")
	if err != nil {
		return err
	}
	data = append(data, '\n')
	if err := os.MkdirAll(storageDir, 0o755); err != nil {
		return err
	}
	return writeAtomic(CapsPath(storageDir), data)
}
