package embedded

import (
	"bytes"
	"crypto/sha256"
	"encoding/hex"
	"fmt"
	"io"
	"io/fs"
	"os"
	"path/filepath"
	"strings"
)

// ReleaseResult 是一次「按需释放」的结果。三个切片都按包根相对路径（正斜杠）记录，
// 调用方据此写日志：Created 是这次新写的、Identical 是已经在盘上且一致的、
// SkippedExisting 是已经在盘上但内容与内置不同的（**没动它**）。
type ReleaseResult struct {
	Created         []string
	Identical       []string
	SkippedExisting []string // 已存在但与内置不同：保持现有文件（不覆盖）
	Failed          []Failure
}

// Failure 是单个文件释放失败。
type Failure struct {
	Path string
	Err  error
}

// Total 返回这次释放涉及的条目总数。
func (r ReleaseResult) Total() int {
	return len(r.Created) + len(r.Identical) + len(r.SkippedExisting) + len(r.Failed)
}

// CreatedAny 报告这次是否真的往盘上写了东西。
func (r ReleaseResult) CreatedAny() bool { return len(r.Created) > 0 }

// Release 把内嵌文件按需释放到包根 root 下。
//
// 语义（业主明确要求，逐条对应 release_test.go 的用例）：
//   - 目标文件不存在 → 写（先写同目录临时文件、fsync、再原子改名；父目录按需创建）；
//   - 目标文件已存在且 sha256 与内置一致 → **一个字节都不写**（mtime 不变）；
//   - 目标文件已存在但内容不同 → **不动它**，记进 SkippedExisting；
//   - 单个文件失败不中断整批（记进 Failed），调用方根据 Failed 决定要不要报警。
//
// root 为空表示「还没有包根」：直接返回空结果（调用方自己判断这种情况）。
func Release(root string) (ReleaseResult, error) {
	var result ReleaseResult
	if root == "" {
		return result, nil
	}
	err := fs.WalkDir(FS(), ".", func(rel string, d fs.DirEntry, walkErr error) error {
		if walkErr != nil {
			return walkErr
		}
		if d.IsDir() {
			return nil
		}
		// WalkDir 给的是以「.」开头的路径；落盘时用系统分隔符。
		target := filepath.Join(root, filepath.FromSlash(rel))
		status, err := releaseOne(rel, target)
		if err != nil {
			result.Failed = append(result.Failed, Failure{Path: rel, Err: err})
			return nil
		}
		switch status {
		case statusCreated:
			result.Created = append(result.Created, rel)
		case statusIdentical:
			result.Identical = append(result.Identical, rel)
		case statusKept:
			result.SkippedExisting = append(result.SkippedExisting, rel)
		}
		return nil
	})
	return result, err
}

// releaseStatus 是单个文件的处置结论。
type releaseStatus int

const (
	statusCreated releaseStatus = iota
	statusIdentical
	statusKept
)

// releaseOne 处置一个文件；返回它属于哪一类。
func releaseOne(rel, target string) (releaseStatus, error) {
	embeddedData, err := fs.ReadFile(FS(), rel)
	if err != nil {
		return statusKept, fmt.Errorf("读内嵌内容失败：%w", err)
	}
	want := sha256.Sum256(embeddedData)

	switch current, statErr := os.Stat(target); {
	case statErr == nil && current.Mode().IsRegular():
		got, hashErr := fileSHA256(target)
		if hashErr != nil {
			// 读不动它（被占用、权限）时按「保持现有文件」处理：绝不覆盖。
			return statusKept, nil
		}
		if got == hex.EncodeToString(want[:]) || sameTextIgnoringLineEndings(rel, target, embeddedData) {
			return statusIdentical, nil
		}
		return statusKept, nil
	case statErr == nil:
		// 同名目录之类：不碰，交给调用方报警。
		return statusKept, nil
	case !os.IsNotExist(statErr):
		return statusKept, fmt.Errorf("stat 目标失败：%w", statErr)
	}

	if err := os.MkdirAll(filepath.Dir(target), 0o755); err != nil {
		return statusKept, fmt.Errorf("创建目录失败：%w", err)
	}
	if err := writeFileAtomic(target, embeddedData); err != nil {
		return statusKept, err
	}
	return statusCreated, nil
}

// sameTextIgnoringLineEndings 报告"盘上那份与内嵌那份只差行尾"。
//
// 为什么需要（2026-10-06 业主给的玩家日志 C:\Users\Ricar\Desktop\logs 现场）：exe 里的内嵌件是
// **LF**（git 的标准形态），而盘上那份的行尾取决于它是怎么来的 ——
//   - 整合包解压 / Windows 上 git 检出 → CRLF；
//   - 更新通道写下的（上游 blob）→ LF；
//   - 玩家用编辑器存过 → 多半 CRLF。
//
// 只按字节比的话，同一份配置会因为行尾被逐次判成"已存在且与内置版本不同"，玩家每次启动都要看
// 三行警告（`已存在且与内置版本不同，保持现有文件：…`），而这两份内容其实一个字都不差；
// `Drift`（自检那一项）也会跟着误报。
//
// 只在原样 sha256 已经对不上时才走这条路（调用方先比哈希），所以常规路径没有额外读盘开销。
// 判据两条边界：只对文本类扩展名做（二进制不做行尾归一，免得把两份不同的二进制判成相同）；
// 内容里出现 NUL 字节也当二进制（扩展名骗人的情况）。
func sameTextIgnoringLineEndings(rel, target string, embeddedData []byte) bool {
	if !textExt(rel) || bytes.IndexByte(embeddedData, 0) >= 0 {
		return false
	}
	disk, err := os.ReadFile(target)
	if err != nil || bytes.IndexByte(disk, 0) >= 0 {
		return false
	}
	return bytes.Equal(normalizeLF(disk), normalizeLF(embeddedData))
}

// textExt 报告扩展名是否属于"行尾可能被换过"的文本类文件（内嵌树里只有 .json/.md/.txt 这一类）。
func textExt(rel string) bool {
	switch strings.ToLower(filepath.Ext(rel)) {
	case ".json", ".md", ".txt", ".lua", ".cfg", ".ini":
		return true
	}
	return false
}

// normalizeLF 把 CRLF 统一成 LF（单独的 CR 不动：那不是 Windows 的行尾，改了反而动到内容）。
func normalizeLF(b []byte) []byte {
	if bytes.IndexByte(b, '\r') < 0 {
		return b
	}
	out := make([]byte, 0, len(b))
	for i := 0; i < len(b); i++ {
		if b[i] == '\r' && i+1 < len(b) && b[i+1] == '\n' {
			continue
		}
		out = append(out, b[i])
	}
	return out
}

// writeFileAtomic 写一份新文件：同目录临时文件 → 落盘 → 原子改名。
//
// 为什么不用 os.WriteFile：启动器可能被快速重复启动（玩家双击两下、或脚本与界面并发），
// 直写会让后一个进程读到半份 JSON（服务端解析失败，表现为「网关一起来就退出」）。
// 临时文件与目标同目录 ⇒ 同一卷 ⇒ os.Rename 是原子的。
func writeFileAtomic(target string, data []byte) error {
	dir := filepath.Dir(target)
	tmp, err := os.CreateTemp(dir, ".dfolauncher-embedded-*.tmp")
	if err != nil {
		return fmt.Errorf("建临时文件失败：%w", err)
	}
	tmpName := tmp.Name()
	// 失败路径上必须清掉临时文件，否则包根里会攒一堆 .tmp 垃圾。
	defer func() {
		_ = tmp.Close()
		_ = os.Remove(tmpName)
	}()
	if _, err := tmp.Write(data); err != nil {
		return fmt.Errorf("写临时文件失败：%w", err)
	}
	if err := tmp.Sync(); err != nil {
		return fmt.Errorf("落盘失败：%w", err)
	}
	if err := tmp.Close(); err != nil {
		return fmt.Errorf("关闭临时文件失败：%w", err)
	}
	if err := os.Rename(tmpName, target); err != nil {
		return fmt.Errorf("原子改名失败：%w", err)
	}
	return nil
}

// fileSHA256 返回文件内容的 sha256（小写十六进制）。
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
