// Package modtool 管理已核实客户端版本的可恢复文本修正。
package modtool

import (
	"crypto/sha256"
	"encoding/hex"
	"fmt"
	"io"
	"os"
	"path/filepath"
	"strings"
	"sync"

	"dfolauncher/internal/proc"

	"golang.org/x/sys/windows"
)

const originalHash = "01c633dfda5c883ba126261246cb8067b0a0331500587d8062df368da175a836"

// pristineHash 是另一份已知原版客户端（2026-10-03 起**不再参与准入**，见 examine）：
// 保留它只是记下"这两份都能用"这个事实，`originalHash` 仍被 ensureBackup（回滚备份的可信
// 判定）与 MatchesManifest（体检兼容判定）使用。
const pristineHash = "c62952f65d1fdf171a4ee7ab0a1e08aba3d3c3034d5ce9c5859b5f44eeed77e1"
const enabledHash = "f2da01c49a71f5f052e8578900802967f745b609075829804a745fe150267c1f"
const textOffset int64 = 0xa856af8

// 当前 EXE 的 145549C4D 引用这条字符串，146E8C490 按 UTF-16 解码。
// 只替换同长度字符串记录：%s(%dEA) → %s(%d个)，不改指令或格式参数。
var originalText, _ = hex.DecodeString("00545d2ad14c029a19f06d4f531c0c73acf1507b940c")
var enabledText, _ = hex.DecodeString("00545d2ad14c029a19f06d4f531c633dc4f15ec97c64")
var operation sync.Mutex

type State struct {
	Status  string `json:"status"`
	Message string `json:"message"`
	Path    string `json:"path"`
	Backup  string `json:"backup"`
	Running bool   `json:"running"`
}

// MatchesManifest 仅认可这一组完整文件哈希，不绕过其它客户端文件的校验。
func MatchesManifest(expected, actual string) bool {
	return strings.EqualFold(expected, originalHash) && strings.EqualFold(actual, enabledHash)
}

func digest(r io.Reader) (string, error) {
	h := sha256.New()
	if _, err := io.Copy(h, r); err != nil {
		return "", err
	}
	return hex.EncodeToString(h.Sum(nil)), nil
}

// examine 报告客户端 exe 现在处于什么状态，供界面决定开关可用性与"禁用时要不要回写"。
//
// 2026-10-03 起**不再用整文件哈希做版本准入**（与上游 MR !18 "放宽汉化资源兼容、保留注入点
// 安全校验"对齐）：汉化本体是运行时注入，客户端结构对不对由 native 侧在注入前比对两个注入点
// 的指令来判；在这里硬绑三份整文件哈希，只会把"换了客户端 / 客户端更新过 / 用别人整合包"的
// 玩家挡在界面外（"当前客户端暂不支持"），而他们其实是能用的。
//
// 只剩一件事需要识别：**旧版静态修正的遗留**（整包哈希恰为 enabledHash 的那份），
// 禁用时要把那 22 字节回写掉。用整文件哈希识别是安全的 —— 只有精确匹配才动手。
func examine(f *os.File) (string, error) {
	if _, err := f.Seek(0, io.SeekStart); err != nil {
		return "", err
	}
	sum, err := digest(f)
	if err != nil {
		return "", err
	}
	if sum == enabledHash {
		return "enabled", nil
	}
	// 其余一律按"原版"处理：可安装、可禁用；不动它的任何字节。
	return "original", nil
}

func state(dir, status string) State {
	s := State{Status: status, Path: filepath.Join(dir, "DFO.exe"),
		Backup:  filepath.Join(dir, ".launcher-mods", "drop-quantity.original.exe"),
		Running: len(proc.FindByName("DFO.exe")) > 0}
	switch status {
	case "original":
		s.Message = "未启用"
	case "enabled":
		s.Message = "已启用"
	case "repairable":
		s.Message = "文本修正不完整，请恢复原版后重新启用"
	default:
		s.Message = "当前客户端版本未适配，不能应用此修正"
	}
	return s
}

func Inspect(dir string) (State, error) {
	operation.Lock()
	defer operation.Unlock()
	if dir == "" {
		return State{}, fmt.Errorf("请先在首页选择游戏客户端")
	}
	if RuntimeEnabled(dir) {
		return state(dir, "enabled"), nil
	}
	f, err := os.Open(filepath.Join(dir, "DFO.exe"))
	if err != nil {
		return State{}, fmt.Errorf("读取客户端失败：%w", err)
	}
	defer f.Close()
	status, err := examine(f)
	if status == "enabled" {
		// 旧版只有地面数量修正，不能算作新的整套运行时汉化。
		status = "original"
	}
	return state(dir, status), err
}

func ensureBackup(f *os.File, path string, original bool) error {
	check := func() error {
		b, err := os.Open(path)
		if err != nil {
			return err
		}
		defer b.Close()
		sum, err := digest(b)
		if err != nil {
			return err
		}
		if sum != originalHash {
			return fmt.Errorf("原版备份校验失败，停止修改：%s", path)
		}
		return nil
	}
	if _, err := os.Stat(path); err == nil {
		return check()
	} else if !os.IsNotExist(err) {
		return err
	}
	if !original {
		return fmt.Errorf("缺少原版备份，停止修改：%s", path)
	}
	if err := os.MkdirAll(filepath.Dir(path), 0755); err != nil {
		return err
	}
	b, err := os.OpenFile(path, os.O_CREATE|os.O_EXCL|os.O_WRONLY, 0600)
	if err != nil {
		return err
	}
	_, err = f.Seek(0, io.SeekStart)
	if err == nil {
		_, err = io.Copy(b, f)
	}
	if err == nil {
		err = b.Sync()
	}
	closeErr := b.Close()
	if err == nil {
		err = closeErr
	}
	if err != nil {
		_ = os.Remove(path) // 只清理由本次创建且未写完的备份。
		return err
	}
	return check()
}

func Set(dir string, enabled bool) (State, error) {
	operation.Lock()
	defer operation.Unlock()
	if dir == "" {
		return State{}, fmt.Errorf("请先在首页选择游戏客户端")
	}
	if len(proc.FindByName("DFO.exe")) > 0 {
		return State{}, fmt.Errorf("请先退出游戏，再修改 MOD")
	}
	if enabled {
		return enableRuntime(dir)
	}
	if err := restoreInventoryImages(dir); err != nil {
		return State{}, err
	}
	if err := restoreFonts(dir); err != nil {
		return State{}, err
	}
	if err := os.Remove(filepath.Join(runtimeDir(dir), "enabled")); err != nil && !os.IsNotExist(err) {
		return State{}, err
	}
	path := filepath.Join(dir, "DFO.exe")
	p, err := windows.UTF16PtrFromString(path)
	if err != nil {
		return State{}, err
	}
	// 持有写句柄，禁止其他写入和重命名；运行中的映像由 Windows 拒绝写入。
	h, err := windows.CreateFile(p, windows.GENERIC_READ|windows.GENERIC_WRITE,
		windows.FILE_SHARE_READ, nil, windows.OPEN_EXISTING, windows.FILE_ATTRIBUTE_NORMAL, 0)
	if err != nil {
		return State{}, fmt.Errorf("无法锁定客户端，请确认游戏已退出：%w", err)
	}
	f := os.NewFile(uintptr(h), path)
	defer f.Close()
	status, err := examine(f)
	if err != nil {
		return State{}, err
	}
	s := state(dir, status)
	if status == "unsupported" || (enabled && status == "repairable") {
		return s, fmt.Errorf("%s", s.Message)
	}
	if (enabled && status == "enabled") || (!enabled && status == "original") {
		return s, nil
	}
	if err = ensureBackup(f, s.Backup, status == "original"); err != nil {
		return s, err
	}
	old := make([]byte, len(originalText))
	if _, err = f.ReadAt(old, textOffset); err != nil {
		return s, err
	}
	replacement, expected := originalText, "original"
	if enabled {
		replacement, expected = enabledText, "enabled"
	}
	write := func(data []byte) error {
		n, err := f.WriteAt(data, textOffset)
		if err == nil && n != len(data) {
			err = io.ErrShortWrite
		}
		if err == nil {
			err = f.Sync()
		}
		return err
	}
	err = write(replacement)
	if err == nil {
		var actual string
		actual, err = examine(f)
		if err == nil && actual != expected {
			err = fmt.Errorf("修改后完整文件校验失败")
		}
	}
	if err != nil {
		if restoreErr := write(old); restoreErr != nil {
			return s, fmt.Errorf("修改失败：%v；回滚失败：%v；原版备份：%s", err, restoreErr, s.Backup)
		}
		return s, fmt.Errorf("修改失败，已回滚：%w", err)
	}
	return state(dir, expected), nil
}
