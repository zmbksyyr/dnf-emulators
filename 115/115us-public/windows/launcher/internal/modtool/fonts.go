package modtool

import (
	"encoding/json"
	"fmt"
	"io"
	"os"
	"path/filepath"
	"strings"

	"golang.org/x/sys/windows"
)

type fontState struct {
	Name      string `json:"name"`
	Original  string `json:"original"`
	Installed string `json:"installed"`
}

func fontHash(path string) (string, error) {
	f, err := os.Open(path)
	if os.IsNotExist(err) {
		return "", nil
	}
	if err != nil {
		return "", err
	}
	defer f.Close()
	return digest(f)
}

func validFontName(name string) bool {
	ext := strings.ToLower(filepath.Ext(name))
	return filepath.Base(name) == name && !strings.ContainsAny(name, "\\/:\x00") &&
		(ext == ".ttf" || ext == ".otf" || ext == ".ttc")
}

// 同目录临时文件写完并同步后再替换，避免半写字体；失败时保留原文件。
func replaceFontFile(source, target string) error {
	in, err := os.Open(source)
	if err != nil {
		return err
	}
	defer in.Close()
	return writeLocalizationFile(target, func(out io.Writer) error {
		_, err := io.Copy(out, in)
		return err
	})
}

// 字体和内置汉化资源共用原子写入，校验或落盘失败时不替换旧文件。
func writeLocalizationFile(target string, write func(io.Writer) error) error {
	if err := os.MkdirAll(filepath.Dir(target), 0700); err != nil {
		return err
	}
	out, err := os.CreateTemp(filepath.Dir(target), ".localization-*")
	if err != nil {
		return err
	}
	defer os.Remove(out.Name())
	err = write(out)
	if err == nil {
		err = out.Sync()
	}
	closeErr := out.Close()
	if err == nil {
		err = closeErr
	}
	if err != nil {
		return err
	}
	from, err := windows.UTF16PtrFromString(out.Name())
	if err != nil {
		return err
	}
	to, err := windows.UTF16PtrFromString(target)
	if err != nil {
		return err
	}
	return windows.MoveFileEx(from, to, windows.MOVEFILE_REPLACE_EXISTING|windows.MOVEFILE_WRITE_THROUGH)
}

func readFontState(client string) ([]fontState, error) {
	b, err := os.ReadFile(filepath.Join(runtimeDir(client), "fonts-state.json"))
	if os.IsNotExist(err) {
		return nil, nil
	}
	if err != nil {
		return nil, err
	}
	var state []fontState
	if err = json.Unmarshal(b, &state); err != nil {
		return nil, err
	}
	seen := map[string]bool{}
	for _, row := range state {
		if !validFontName(row.Name) || seen[strings.ToLower(row.Name)] || len(row.Installed) != 64 ||
			(row.Original != "" && len(row.Original) != 64) {
			return nil, fmt.Errorf("字体恢复记录无效")
		}
		seen[strings.ToLower(row.Name)] = true
	}
	return state, nil
}

func applyFonts(client string) error {
	dir := runtimeDir(client)
	b, err := os.ReadFile(filepath.Join(dir, "fonts.json"))
	if err != nil {
		return fmt.Errorf("读取汉化字体清单：%w", err)
	}
	var assets map[string]string
	if err = json.Unmarshal(b, &assets); err != nil || len(assets) == 0 {
		return fmt.Errorf("汉化字体清单无效")
	}
	state, err := readFontState(client)
	if err != nil {
		return err
	}
	for name, expected := range assets {
		if !validFontName(name) || len(expected) != 64 {
			return fmt.Errorf("汉化字体条目无效")
		}
		actual, e := fontHash(filepath.Join(dir, "fonts", name))
		if e != nil || actual != expected {
			return fmt.Errorf("汉化字体校验失败：%s", name)
		}
	}
	if len(state) > 0 {
		changed := len(state) != len(assets)
		for _, row := range state {
			changed = changed || assets[row.Name] != row.Installed
		}
		if changed {
			// 更新字体包时先按旧记录恢复原字体，再创建新备份；不把旧汉化字体当原版。
			if err = restoreFonts(client); err != nil {
				return err
			}
			state = nil
		}
	}
	if len(state) == 0 {
		for name, expected := range assets {
			original, e := fontHash(filepath.Join(client, "Fonts", name))
			if e != nil {
				return e
			}
			if original != "" {
				backup := filepath.Join(dir, "fonts-original", name)
				if e = replaceFontFile(filepath.Join(client, "Fonts", name), backup); e != nil {
					return e
				}
				check, e := fontHash(backup)
				if e != nil || check != original {
					return fmt.Errorf("原字体备份校验失败：%s", name)
				}
			}
			state = append(state, fontState{name, original, expected})
		}
		// 先记录全部备份，再替换任何字体；中途失败可按记录恢复。
		b, err = json.Marshal(state)
		if err != nil {
			return err
		}
		if err = os.WriteFile(filepath.Join(dir, "fonts-state.json"), b, 0600); err != nil {
			return err
		}
	}
	if len(state) != len(assets) {
		return fmt.Errorf("字体资源已更新，请先关闭再启用汉化补丁")
	}
	for _, row := range state {
		if assets[row.Name] != row.Installed {
			return fmt.Errorf("字体资源已更新，请先关闭再启用汉化补丁")
		}
		live := filepath.Join(client, "Fonts", row.Name)
		actual, e := fontHash(live)
		if e != nil {
			return e
		}
		if actual == row.Installed {
			continue
		}
		if actual != row.Original {
			return fmt.Errorf("字体已被其他程序修改，保留现场：%s", row.Name)
		}
		if e = replaceFontFile(filepath.Join(dir, "fonts", row.Name), live); e != nil {
			return fmt.Errorf("应用字体 %s 失败，请确认游戏已退出：%w", row.Name, e)
		}
	}
	return nil
}

func restoreFonts(client string) error {
	state, err := readFontState(client)
	if err != nil || len(state) == 0 {
		return err
	}
	for _, row := range state {
		live := filepath.Join(client, "Fonts", row.Name)
		actual, e := fontHash(live)
		if e != nil {
			return e
		}
		if actual == row.Original {
			continue
		}
		if actual != row.Installed {
			return fmt.Errorf("字体已被其他程序修改，未覆盖：%s", row.Name)
		}
		if row.Original == "" {
			// 只移除清单中由补丁新增且哈希仍一致的字体，组件目录保留副本。
			if e = os.Remove(live); e != nil {
				return e
			}
		} else {
			backup := filepath.Join(runtimeDir(client), "fonts-original", row.Name)
			check, e := fontHash(backup)
			if e != nil || check != row.Original {
				return fmt.Errorf("原字体备份损坏：%s", row.Name)
			}
			if e = replaceFontFile(backup, live); e != nil {
				return e
			}
		}
	}
	return os.Remove(filepath.Join(runtimeDir(client), "fonts-state.json"))
}
