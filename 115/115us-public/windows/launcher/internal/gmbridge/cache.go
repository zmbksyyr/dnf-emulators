package gmbridge

import (
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"sort"
	"strings"
	"sync"
	"time"
	"unsafe"

	"golang.org/x/sys/windows"
)

// 启动与清理共用文件锁，避免另一个窗口在进程快照之后启动旧组件。
func lockCacheMaintenance(wait time.Duration) (func(), error) {
	base, err := os.UserCacheDir()
	if err != nil {
		return nil, err
	}
	base = filepath.Join(base, "DFO-115US-Launcher")
	if err = os.MkdirAll(base, 0700); err != nil {
		return nil, err
	}
	name, err := windows.UTF16PtrFromString(filepath.Join(base, ".cache-maintenance.lock"))
	if err != nil {
		return nil, err
	}
	deadline := time.Now().Add(wait)
	for {
		h, err := windows.CreateFile(name, windows.GENERIC_READ|windows.GENERIC_WRITE, 0, nil, windows.OPEN_ALWAYS, windows.FILE_ATTRIBUTE_NORMAL, 0)
		if err == nil {
			var once sync.Once
			return func() { once.Do(func() { windows.CloseHandle(h) }) }, nil
		}
		if !errors.Is(err, windows.ERROR_SHARING_VIOLATION) || !time.Now().Before(deadline) {
			return nil, err
		}
		time.Sleep(50 * time.Millisecond)
	}
}

// 无法完整枚举时也不清理，避免把权限不足当成没有其他使用者。
func otherGMRunning(currentPID int) (bool, error) {
	snap, err := windows.CreateToolhelp32Snapshot(windows.TH32CS_SNAPPROCESS, 0)
	if err != nil {
		return true, err
	}
	defer windows.CloseHandle(snap)
	entry := windows.ProcessEntry32{Size: uint32(unsafe.Sizeof(windows.ProcessEntry32{}))}
	for err = windows.Process32First(snap, &entry); err == nil; err = windows.Process32Next(snap, &entry) {
		name := windows.UTF16ToString(entry.ExeFile[:])
		if int(entry.ProcessID) != currentPID && (strings.EqualFold(name, "gmbridge.exe") || strings.EqualFold(name, "gmtool.exe")) {
			return true, nil
		}
	}
	if !errors.Is(err, windows.ERROR_NO_MORE_FILES) {
		return true, err
	}
	return false, nil
}

func cacheHashName(name string) bool {
	_, err := hex.DecodeString(name)
	return len(name) == 64 && err == nil
}

// 仅接受缓存根目录内的直接子目录；不跟随链接或目录联接。
func cacheChild(base, path string) bool {
	base, err := filepath.Abs(base)
	if err != nil {
		return false
	}
	path, err = filepath.Abs(path)
	if err != nil || !strings.EqualFold(filepath.Dir(path), base) {
		return false
	}
	for _, p := range []string{base, path} {
		name, err := windows.UTF16PtrFromString(p)
		if err != nil {
			return false
		}
		attrs, err := windows.GetFileAttributes(name)
		if err != nil || attrs&windows.FILE_ATTRIBUTE_REPARSE_POINT != 0 || attrs&windows.FILE_ATTRIBUTE_DIRECTORY == 0 {
			return false
		}
	}
	return true
}

func completeResourceCache(dir string) bool {
	raw, err := os.ReadFile(filepath.Join(dir, "complete.json"))
	var sizes map[string]int64
	if err != nil || json.Unmarshal(raw, &sizes) != nil || len(sizes) < 12 {
		return false
	}
	for name, size := range sizes {
		if filepath.Base(name) != name || size < 0 {
			return false
		}
		st, err := os.Lstat(filepath.Join(dir, name))
		if err != nil || !st.Mode().IsRegular() || st.Size() != size {
			return false
		}
	}
	return true
}

func pruneCacheVersions(base, current string, resources bool) error {
	if !cacheHashName(filepath.Base(current)) || !cacheChild(base, current) {
		return fmt.Errorf("当前缓存路径未通过检查")
	}
	if resources && !completeResourceCache(current) {
		return fmt.Errorf("当前资源缓存尚未完整")
	}
	now := time.Now()
	// 单独记录使用时间，不受图标写入或目录创建时间影响。
	marker := filepath.Join(current, ".last-used")
	if err := os.WriteFile(marker, []byte(now.Format(time.RFC3339)), 0600); err != nil {
		return err
	}
	entries, err := os.ReadDir(base)
	if err != nil {
		return err
	}
	type version struct {
		path     string
		used     time.Time
		complete bool
	}
	var versions []version
	for _, entry := range entries {
		path := filepath.Join(base, entry.Name())
		// 异常退出遗留的准备目录只在没有其他 GM 且超过一天后回收。
		if resources && stalePreparation(entry, now) && cacheChild(base, path) {
			if err := os.RemoveAll(path); err != nil {
				return err
			}
			continue
		}
		if strings.EqualFold(path, current) || !cacheHashName(entry.Name()) || !cacheChild(base, path) {
			continue
		}
		info, err := entry.Info()
		if err != nil {
			continue
		}
		used := info.ModTime()
		if st, err := os.Stat(filepath.Join(path, ".last-used")); err == nil {
			used = st.ModTime()
		}
		complete := completeResourceCache(path)
		if !resources {
			st, err := os.Stat(filepath.Join(path, "gmbridge.exe"))
			complete = err == nil && st.Mode().IsRegular() && st.Size() > 0
		}
		versions = append(versions, version{path, used, complete})
	}
	sort.Slice(versions, func(i, j int) bool { return versions[i].used.After(versions[j].used) })
	kept := false
	var failures []error
	for _, v := range versions {
		if !kept && v.complete {
			kept = true
			continue
		}
		// 删除目录前再次核对边界；运行中的旧版 EXE 删除失败时保留整套组件。
		if !cacheChild(base, v.path) {
			continue
		}
		if !resources {
			if err := os.Remove(filepath.Join(v.path, "gmbridge.exe")); err != nil && !os.IsNotExist(err) {
				failures = append(failures, err)
				continue
			}
		}
		if err := os.RemoveAll(v.path); err != nil {
			failures = append(failures, err)
		}
	}
	return errors.Join(failures...)
}

func stalePreparation(entry os.DirEntry, now time.Time) bool {
	name := strings.TrimSuffix(strings.TrimPrefix(entry.Name(), "prepare-"), "-old")
	if !strings.HasPrefix(entry.Name(), "prepare-") || name == "" {
		return false
	}
	for _, c := range name {
		if c < '0' || c > '9' {
			return false
		}
	}
	info, err := entry.Info()
	return err == nil && now.Sub(info.ModTime()) > 24*time.Hour
}

// 只在新映射有效时更新完整性清单，再删除已被替代的映射。
func compactAppearanceCache(dir string) error {
	obsolete := []string{"avatar.appearance.json", "avatar.appearance-v2.json"}
	version := 4
	path := filepath.Join(dir, "avatar.appearance-v4.json")
	raw, err := os.ReadFile(path)
	if os.IsNotExist(err) {
		version = 3
		path = filepath.Join(dir, "avatar.appearance-v3.json")
		raw, err = os.ReadFile(path)
	} else {
		obsolete = append(obsolete, "avatar.appearance-v3.json")
	}
	if os.IsNotExist(err) {
		return nil
	}
	if err != nil {
		return err
	}
	needed := false
	for _, name := range obsolete {
		if _, err := os.Lstat(filepath.Join(dir, name)); err == nil {
			needed = true
		} else if !os.IsNotExist(err) {
			return err
		}
	}
	if !needed {
		return nil
	}
	var current struct {
		Version int
		Items   json.RawMessage
	}
	if json.Unmarshal(raw, &current) != nil || current.Version < version || len(current.Items) <= 2 {
		return fmt.Errorf("新时装映射无效，保留旧缓存")
	}
	manifest := filepath.Join(dir, "complete.json")
	b, err := os.ReadFile(manifest)
	if err != nil {
		return err
	}
	var sizes map[string]int64
	if json.Unmarshal(b, &sizes) != nil || len(sizes) < 12 {
		return fmt.Errorf("缓存完整性清单无效")
	}
	sizes[filepath.Base(path)] = int64(len(raw))
	for _, name := range obsolete {
		delete(sizes, name)
	}
	b, err = json.Marshal(sizes)
	if err != nil {
		return err
	}
	tmp, err := os.CreateTemp(dir, ".complete-*")
	if err != nil {
		return err
	}
	defer os.Remove(tmp.Name())
	_, writeErr := tmp.Write(b)
	closeErr := tmp.Close()
	if err = errors.Join(writeErr, closeErr); err != nil {
		return err
	}
	if err = os.Rename(tmp.Name(), manifest); err != nil {
		return err
	}
	for _, name := range obsolete {
		if err := os.Remove(filepath.Join(dir, name)); err != nil && !os.IsNotExist(err) {
			return err
		}
	}
	return nil
}

func cleanupGMCaches(exe, resourceDir string, pid int) error {
	unlock, err := lockCacheMaintenance(100 * time.Millisecond)
	if err != nil {
		return err
	}
	defer unlock()
	busy, err := otherGMRunning(pid)
	if err != nil || busy {
		return err
	}
	base, err := os.UserCacheDir()
	if err != nil {
		return err
	}
	base = filepath.Join(base, "DFO-115US-Launcher")
	resourceBase := filepath.Join(base, "gm-resources")
	if !cacheChild(resourceBase, resourceDir) || !cacheHashName(filepath.Base(resourceDir)) || !completeResourceCache(resourceDir) {
		return fmt.Errorf("未确认当前资源缓存，跳过清理")
	}
	return errors.Join(
		pruneCacheVersions(filepath.Join(base, "gm"), filepath.Dir(exe), false),
		pruneCacheVersions(resourceBase, resourceDir, true),
		compactAppearanceCache(resourceDir),
	)
}
