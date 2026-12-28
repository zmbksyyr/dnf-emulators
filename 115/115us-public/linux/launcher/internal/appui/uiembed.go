package appui

import (
	"crypto/sha256"
	"embed"
	"encoding/hex"
	"fmt"
	"io"
	"io/fs"
	"os"
	"path/filepath"
)

//go:embed all:ui
var uiFS embed.FS

// liveBG 是内置的动态背景（4K WebM，约 26 MB）。单独一个 embed 根，不混进 uiFS：
// 见 extractLiveBG 的说明——它不能参与每次启动的内容哈希。
//
//go:embed livebg/default.webm
var liveBG embed.FS

// liveBGName 是释放到 <uiDir>\assets 下之后的文件名（与 bg.jpg 同目录、同样用相对路径引用）。
const liveBGName = "live-bg.webm"

// extractUI 把内嵌的 UI 资源释放到 <appDir>/ui，返回该目录。
// 以"文件清单哈希"作为版本标记：未变化时跳过写入，避免每次启动重复落盘。
func extractUI(appDir string) (string, error) {
	dest := filepath.Join(appDir, "ui")
	rev := uiRevision()
	marker := filepath.Join(dest, ".ui-revision")

	if data, err := os.ReadFile(marker); err == nil && string(data) == rev {
		return dest, nil
	}

	if err := os.MkdirAll(dest, 0o755); err != nil {
		return "", err
	}
	err := fs.WalkDir(uiFS, "ui", func(p string, d fs.DirEntry, err error) error {
		if err != nil {
			return err
		}
		rel, err := filepath.Rel("ui", p)
		if err != nil {
			return err
		}
		target := filepath.Join(dest, rel)
		if d.IsDir() {
			return os.MkdirAll(target, 0o755)
		}
		data, err := uiFS.ReadFile(p)
		if err != nil {
			return err
		}
		return os.WriteFile(target, data, 0o644)
	})
	if err != nil {
		return "", err
	}
	if err := os.WriteFile(marker, []byte(rev), 0o644); err != nil {
		return "", err
	}
	return dest, nil
}

// uiRevision 依据路径与内容计算短哈希，等长修改也必须刷新。
func uiRevision() string {
	h := sha256.New()
	_ = fs.WalkDir(uiFS, "ui", func(p string, d fs.DirEntry, err error) error {
		if err != nil {
			return err
		}
		info, ierr := d.Info()
		if ierr != nil {
			return nil
		}
		fmt.Fprintf(h, "%s:%d;", p, info.Size())
		if !d.IsDir() {
			data, err := uiFS.ReadFile(p)
			if err == nil {
				_, _ = h.Write(data)
			}
		}
		return nil
	})
	return hex.EncodeToString(h.Sum(nil))[:16]
}

// liveBGRel / liveBGSize / liveBGSHA256 描述内置背景：换素材时三个都要跟着更新
// （uiembed_test.go 会拿真实内嵌字节核对大小与哈希，写漏了就红灯）。
//
// 素材只带视频轨：音频轨已剥掉，所以界面没有音量开关。`<video>` 上留着的 muted
// 只是"万一以后换成带声素材也别自动外放"的保险，也顺带让自动播放必定成立。
const (
	liveBGRel    = "assets/" + liveBGName
	liveBGSize   = int64(26860756)
	liveBGSHA256 = "effa590c72f67258a93d08d7382dfadee0092f19d10ecd9da7a15941688e854b"
)

// extractLiveBG 把内置背景释放到 <uiDir>\assets\live-bg.webm，返回相对 ui 目录的文件名，
// 界面按相对路径引用（与已经验证可用的 assets/bg.jpg 走同一条加载路径）。
//
// 为什么不并进 extractUI：那条路每次启动都要把内嵌文件全读一遍算内容哈希，
// 再在任一文件变化时整批重写 —— 摊上 26 MB 的视频就是每次启动白读一遍、
// 改个 CSS 就重刷一遍。这里改成"大小对得上再验一次哈希"，正常启动只 stat 一次。
//
// 释放失败不拦启动：背景是装饰，读不到就回落到静态原画。
func extractLiveBG(uiDir string) (string, error) {
	target := filepath.Join(uiDir, "assets", liveBGName)
	if info, err := os.Stat(target); err == nil && info.Size() == liveBGSize {
		if sum, err := fileSHA256(target); err == nil && sum == liveBGSHA256 {
			return liveBGRel, nil
		}
	}
	data, err := liveBG.ReadFile("livebg/default.webm")
	if err != nil {
		return "", err
	}
	if err := os.MkdirAll(filepath.Dir(target), 0o755); err != nil {
		return "", err
	}
	// 先写临时文件再改名：二十多 MB 写到一半时断电/被杀，下次会因哈希不符重写，
	// 而不是留下一个"大小正好但内容坏了"的视频。
	tmp := target + ".part"
	if err := os.WriteFile(tmp, data, 0o644); err != nil {
		return "", err
	}
	if err := os.Rename(tmp, target); err != nil {
		_ = os.Remove(tmp)
		return "", err
	}
	return liveBGRel, nil
}

func fileSHA256(path string) (string, error) {
	f, err := os.Open(path)
	if err != nil {
		return "", err
	}
	defer f.Close()
	h := sha256.New()
	if _, err := io.Copy(h, f); err != nil {
		return "", err
	}
	return hex.EncodeToString(h.Sum(nil)), nil
}
