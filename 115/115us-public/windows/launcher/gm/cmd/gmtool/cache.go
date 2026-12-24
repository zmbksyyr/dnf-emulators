package main

import (
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
	"sync"
	"time"
)

// resourceCache 是运行时资源缓存层：首次从 PVF/NPK 读取后序列化为 JSON 配置文件，
// 后续直接反序列化配置文件，避免重复读取大型归档。
//
// 缓存目录：%LOCALAPPDATA%/DFO-115US-Launcher/resource-cache/
// 缓存键：输入文件指纹（PVF路径+大小+修改时间）的 SHA256
// 失效策略：输入文件变化时自动重建
type resourceCache struct {
	mu       sync.RWMutex
	cacheDir string
	fingerprint string
}

// cacheEntry 是缓存条目的元数据。
type cacheEntry struct {
	Key       string    `json:"key"`
	CreatedAt time.Time `json:"created_at"`
	Fingerprint string  `json:"fingerprint"`
}

// newResourceCache 创建资源缓存实例。
func newResourceCache() *resourceCache {
	cacheDir, err := os.UserCacheDir()
	if err != nil {
		cacheDir = os.TempDir()
	}
	dir := filepath.Join(cacheDir, "DFO-115US-Launcher", "resource-cache")
	return &resourceCache{cacheDir: dir}
}

// computeFingerprint 计算输入文件的指纹（用于缓存失效检测）。
func (c *resourceCache) computeFingerprint(files ...string) string {
	h := sha256.New()
	for _, f := range files {
		info, err := os.Stat(f)
		if err != nil {
			continue
		}
		fmt.Fprintf(h, "%s:%d:%d\n", filepath.Base(f), info.Size(), info.ModTime().UnixNano())
	}
	return hex.EncodeToString(h.Sum(nil))
}

// get 从缓存读取数据。返回 nil 表示缓存未命中。
func (c *resourceCache) get(key string, target any) bool {
	c.mu.RLock()
	defer c.mu.RUnlock()

	path := filepath.Join(c.cacheDir, c.fingerprint, key+".json")
	raw, err := os.ReadFile(path)
	if err != nil {
		return false
	}
	if err := json.Unmarshal(raw, target); err != nil {
		return false
	}
	return true
}

// set 将数据写入缓存。
func (c *resourceCache) set(key string, data any) error {
	c.mu.Lock()
	defer c.mu.Unlock()

	dir := filepath.Join(c.cacheDir, c.fingerprint)
	if err := os.MkdirAll(dir, 0o755); err != nil {
		return err
	}

	raw, err := json.Marshal(data)
	if err != nil {
		return err
	}

	path := filepath.Join(dir, key+".json")
	return os.WriteFile(path, raw, 0o644)
}

// setFingerprint 设置当前缓存指纹（在读取输入文件后调用）。
func (c *resourceCache) setFingerprint(fp string) {
	c.mu.Lock()
	defer c.mu.Unlock()
	c.fingerprint = fp
}

// cleanup 清理旧缓存（保留最近 N 个指纹目录）。
func (c *resourceCache) cleanup(keep int) error {
	c.mu.Lock()
	defer c.mu.Unlock()

	entries, err := os.ReadDir(c.cacheDir)
	if err != nil {
		if os.IsNotExist(err) {
			return nil
		}
		return err
	}

	type dirInfo struct {
		name    string
		modTime time.Time
	}
	var dirs []dirInfo
	for _, e := range entries {
		if e.IsDir() {
			info, err := e.Info()
			if err != nil {
				continue
			}
			dirs = append(dirs, dirInfo{name: e.Name(), modTime: info.ModTime()})
		}
	}

	// 按修改时间降序排序
	for i := 0; i < len(dirs); i++ {
		for j := i + 1; j < len(dirs); j++ {
			if dirs[j].modTime.After(dirs[i].modTime) {
				dirs[i], dirs[j] = dirs[j], dirs[i]
			}
		}
	}

	// 删除超出保留数量的目录
	for i := keep; i < len(dirs); i++ {
		os.RemoveAll(filepath.Join(c.cacheDir, dirs[i].name))
	}

	return nil
}
