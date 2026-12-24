// Package autofire 实现「自定义按键连发」：
// 玩家指定若干按键，按住（或按热键开关）时由启动器以固定间隔自动重复该键。
//
// 实现依据（2026-09-19 在本机 DFO 115us 客户端上的实机验证结论）：
//
//   - DFO.exe 通过 DirectInput 读键，SendInput 必须使用**扫描码**
//     （KEYEVENTF_SCANCODE）；用虚拟键码发送在游戏里完全无效。
//   - 合成按键同样会写进 DirectInput 的键位数组，所以监听真实按键必须能
//     区分注入事件（WH_KEYBOARD_LL + LLKHF_INJECTED 过滤），否则会自激
//     （松开后仍持续连发）。
//   - 只有目标进程处于前台时才发送（避免在聊天/其它窗口里乱按键）。
//   - 本包不注入客户端、不安装驱动，只做系统级模拟输入。
package autofire

import (
	"fmt"
	"strconv"
	"strings"
)

// 键名表。仅收录连发与触发键会用到的部分。
var keyNames = map[string]uint16{
	"BACK": 0x08, "TAB": 0x09, "RETURN": 0x0D, "ENTER": 0x0D, "SHIFT": 0x10,
	"CTRL": 0x11, "CONTROL": 0x11, "ALT": 0x12, "PAUSE": 0x13, "CAPITAL": 0x14,
	"ESCAPE": 0x1B, "ESC": 0x1B, "SPACE": 0x20, "PGUP": 0x21, "PGDN": 0x22,
	"END": 0x23, "HOME": 0x24, "LEFT": 0x25, "UP": 0x26, "RIGHT": 0x27,
	"DOWN": 0x28, "SNAPSHOT": 0x2C, "PRINTSCREEN": 0x2C, "INSERT": 0x2D,
	"DELETE": 0x2E, "SCROLL": 0x91, "SCROLLLOCK": 0x91,
	"OEM1": 0xBA, "OEM2": 0xBF, "OEM3": 0xC0, "OEM4": 0xDB, "OEM5": 0xDC,
	"OEM6": 0xDD, "OEM7": 0xDE, "OEM8": 0xDF,
	"MULTIPLY": 0x6A, "ADD": 0x6B, "SUBTRACT": 0x6D, "DECIMAL": 0x6E, "DIVIDE": 0x6F,
	"NUMPAD0": 0x60, "NUMPAD1": 0x61, "NUMPAD2": 0x62, "NUMPAD3": 0x63,
	"NUMPAD4": 0x64, "NUMPAD5": 0x65, "NUMPAD6": 0x66, "NUMPAD7": 0x67,
	"NUMPAD8": 0x68, "NUMPAD9": 0x69,
}

// ParseKey 把键名解析成虚拟键码。
// 支持："X"、"5"、"F10"、"NUM0"、"SCROLL"、"0x58"（忽略大小写，可带 VK_ 前缀）。
func ParseKey(s string) (uint16, error) {
	t := strings.ToUpper(strings.TrimSpace(s))
	t = strings.TrimPrefix(t, "VK_")
	if t == "" {
		return 0, fmt.Errorf("按键名为空")
	}
	if len(t) == 1 {
		if c := t[0]; (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') {
			return uint16(c), nil
		}
	}
	if strings.HasPrefix(t, "0X") {
		v, err := strconv.ParseUint(t[2:], 16, 16)
		if err != nil {
			return 0, fmt.Errorf("无法解析十六进制按键名 %q", s)
		}
		return uint16(v), nil
	}
	if strings.HasPrefix(t, "F") && len(t) > 1 {
		if n, err := strconv.Atoi(t[1:]); err == nil && n >= 1 && n <= 24 {
			return uint16(0x70 + n - 1), nil
		}
	}
	if strings.HasPrefix(t, "NUM") && len(t) > 3 {
		if n, err := strconv.Atoi(t[3:]); err == nil && n >= 0 && n <= 9 {
			return uint16(0x60 + n), nil
		}
	}
	if v, ok := keyNames[t]; ok {
		return v, nil
	}
	return 0, fmt.Errorf("不认识的按键 %q（可用 A-Z、0-9、F1-F24、SPACE、SCROLL、NUM0 或 0x58）", s)
}

// KeyName 把虚拟键码还原为可读名字（用于日志与界面显示）。
func KeyName(vk uint16) string {
	if vk >= 0x70 && vk <= 0x87 {
		return fmt.Sprintf("F%d", 1+int(vk-0x70))
	}
	if vk >= 0x60 && vk <= 0x69 {
		return fmt.Sprintf("NUM%d", int(vk-0x60))
	}
	if (vk >= 'A' && vk <= 'Z') || (vk >= '0' && vk <= '9') {
		return string(rune(vk))
	}
	for name, v := range keyNames {
		if v == vk {
			return name
		}
	}
	return fmt.Sprintf("0x%02X", vk)
}

// KeyOptions 返回界面下拉框可选的键（name/value），保持固定顺序。
func KeyOptions() []KeyOption {
	out := make([]KeyOption, 0, 64)
	for c := byte('A'); c <= 'Z'; c++ {
		out = append(out, KeyOption{Name: string(rune(c)), Value: string(rune(c))})
	}
	for c := byte('0'); c <= '9'; c++ {
		out = append(out, KeyOption{Name: string(rune(c)), Value: string(rune(c))})
	}
	for i := 1; i <= 12; i++ {
		out = append(out, KeyOption{Name: fmt.Sprintf("F%d", i), Value: fmt.Sprintf("F%d", i)})
	}
	for i := 0; i <= 9; i++ {
		out = append(out, KeyOption{Name: fmt.Sprintf("小键盘%d", i), Value: fmt.Sprintf("NUM%d", i)})
	}
	// ???????? →→+Z???
	for _, d := range [][2]string{{"LEFT", "←"}, {"UP", "↑"}, {"RIGHT", "→"}, {"DOWN", "↓"}} {
		out = append(out, KeyOption{Name: d[1], Value: d[0]})
	}
	for _, n := range []string{"SCROLL", "PAUSE", "SNAPSHOT", "OEM3", "SPACE", "TAB"} {
		out = append(out, KeyOption{Name: n, Value: n})
	}
	return out
}

// KeyOption 是一个可选的键（供界面使用）。
type KeyOption struct {
	Name  string `json:"name"`
	Value string `json:"value"`
}
