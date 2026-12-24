package gmbridge

import (
	"archive/zip"
	"bytes"
	"crypto/sha256"
	"embed"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"io"
	"os"
	"path/filepath"
)

// GM 程序与专用数据随启动器发布；服务端只提供游戏规则及玩家存档。
//
//go:embed assets/bundle.zip assets/manifest.json
var bundleFS embed.FS

type bundleFile struct {
	Path   string `json:"path"`
	SHA256 string `json:"sha256"`
	Size   int64  `json:"size"`
}

func bundleFileMatches(path string, file bundleFile) bool {
	f, err := os.Open(path)
	if err != nil {
		return false
	}
	defer f.Close()
	h := sha256.New()
	n, err := io.Copy(h, f)
	return err == nil && n == file.Size && hex.EncodeToString(h.Sum(nil)) == file.SHA256
}

func extractBundle() (string, error) {
	manifest, err := bundleFS.ReadFile("assets/manifest.json")
	if err != nil {
		return "", err
	}
	var files []bundleFile
	if err = json.Unmarshal(manifest, &files); err != nil {
		return "", err
	}
	cache, err := os.UserCacheDir()
	if err != nil {
		return "", fmt.Errorf("读取 GM 缓存目录：%w", err)
	}
	dir := filepath.Join(cache, "DFO-115US-Launcher", "gm", fmt.Sprintf("%x", sha256.Sum256(manifest)))
	if err = os.MkdirAll(dir, 0700); err != nil {
		return "", err
	}
	payload, err := bundleFS.ReadFile("assets/bundle.zip")
	if err != nil {
		return "", err
	}
	archive, err := zip.NewReader(bytes.NewReader(payload), int64(len(payload)))
	if err != nil {
		return "", err
	}
	entries := map[string]*zip.File{}
	for _, entry := range archive.File {
		entries[entry.Name] = entry
	}
	for _, file := range files {
		if !filepath.IsLocal(file.Path) || file.Size < 0 {
			return "", fmt.Errorf("GM 资源清单路径无效")
		}
		target := filepath.Join(dir, filepath.FromSlash(file.Path))
		if bundleFileMatches(target, file) {
			continue
		}
		// 动画表会补充当前客户端的动画缓存，保留已有的同版本有效缓存。
		if file.Path == "configs/appearance.anim.json" {
			if data, e := os.ReadFile(target); e == nil && json.Valid(data) {
				continue
			}
		}
		entry := entries[file.Path]
		if entry == nil || entry.UncompressedSize64 != uint64(file.Size) {
			return "", fmt.Errorf("GM 资源缺失：%s", file.Path)
		}
		if err = os.MkdirAll(filepath.Dir(target), 0700); err != nil {
			return "", err
		}
		input, err := entry.Open()
		if err != nil {
			return "", err
		}
		tmp, err := os.CreateTemp(filepath.Dir(target), ".gm-*")
		if err != nil {
			input.Close()
			return "", err
		}
		h := sha256.New()
		n, copyErr := io.Copy(io.MultiWriter(tmp, h), io.LimitReader(input, file.Size+1))
		input.Close()
		closeErr := tmp.Close()
		if copyErr != nil || closeErr != nil || n != file.Size || hex.EncodeToString(h.Sum(nil)) != file.SHA256 {
			os.Remove(tmp.Name())
			return "", fmt.Errorf("GM 资源校验失败：%s", file.Path)
		}
		if err = os.Rename(tmp.Name(), target); err != nil {
			os.Remove(tmp.Name())
			// 另一个启动器窗口可能已经释放了同一版本。
			if !bundleFileMatches(target, file) {
				return "", fmt.Errorf("释放 GM 资源：%w", err)
			}
		}
	}
	exe := filepath.Join(dir, "gmbridge.exe")
	if entries["gmbridge.exe"] == nil {
		return "", fmt.Errorf("启动器缺少内置 GM 程序，请更新启动器")
	}
	return exe, nil
}
