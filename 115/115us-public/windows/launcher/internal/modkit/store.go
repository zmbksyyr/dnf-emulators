package modkit

import (
	"crypto/sha256"
	"encoding/hex"
	"fmt"
	"hash"
	"io"
	"os"
	"path/filepath"
	"strings"

	"golang.org/x/sys/windows"
)

func renameReplace(from, to string) error {
	f, err := windows.UTF16PtrFromString(from)
	if err != nil {
		return err
	}
	t, err := windows.UTF16PtrFromString(to)
	if err != nil {
		return err
	}
	return windows.MoveFileEx(f, t, windows.MOVEFILE_REPLACE_EXISTING|windows.MOVEFILE_WRITE_THROUGH)
}

// hashWriter 在拷贝流的同时计算 SHA-256，4GB 级文件只读一遍。
type hashWriter struct {
	h hash.Hash
	n int64
}

func (w *hashWriter) Write(p []byte) (int, error) {
	w.n += int64(len(p))
	return w.h.Write(p)
}

func (w *hashWriter) hex() string { return hex.EncodeToString(w.h.Sum(nil)) }

// copyFileVerified 把 source 原子写到 target，途中校验大小与哈希；
// 任何一步失败都保留现场原文件。wantSize/wantSHA 传 0/"" 表示不校验该项。
func copyFileVerified(source, target string, wantSize int64, wantSHA string) error {
	if err := os.MkdirAll(filepath.Dir(target), 0755); err != nil {
		return err
	}
	in, err := os.Open(source)
	if err != nil {
		return err
	}
	defer in.Close()
	out, err := os.CreateTemp(filepath.Dir(target), ".modkit-*")
	if err != nil {
		return err
	}
	defer os.Remove(out.Name())
	hw := &hashWriter{h: sha256.New()}
	// 边拷边算：同时写入临时目标文件与哈希器。
	n, copyErr := io.Copy(io.MultiWriter(out, hw), in)
	if copyErr == nil {
		copyErr = out.Sync()
	}
	closeErr := out.Close()
	if copyErr == nil {
		copyErr = closeErr
	}
	if copyErr == nil && wantSize > 0 && n != wantSize {
		copyErr = fmt.Errorf("大小不符：期望 %d，实际 %d", wantSize, n)
	}
	if copyErr == nil && wantSHA != "" && !strings.EqualFold(hw.hex(), wantSHA) {
		copyErr = fmt.Errorf("哈希不符：期望 %s，实际 %s", short(wantSHA), short(hw.hex()))
	}
	if copyErr != nil {
		return copyErr
	}
	return renameReplace(out.Name(), target)
}

// backupFile 把现场文件复制进备份区并返回备份路径；哈希当场复核。
// 备份已存在且哈希一致时直接复用（重装场景不重复占盘）。
//
// 既有备份与现场不一致时**拒绝覆盖**：这是 file.replace 的语义 —— 还原凭据是"最初那份原版"，
// 重装不该把它换成中途被第三方改过的版本。exe.patch 用的是下面的 refresh 口径（见 applyExePatch）。
func backupFile(client, modID, target, liveSHA string) (string, error) {
	return backupFileOpt(client, modID, target, liveSHA, false)
}

// backupFileOpt 与 backupFile 相同，只是多一个 refresh 开关：
// 既有备份与现场不符时，refresh=true **用现场刷新它**，而不是拒绝。
//
// 为什么 exe.patch 需要 refresh（2026-10-06「去除 hash 校验」的必然推论）：整文件哈希门去掉之后，
// 现场可能是任何一个 EXE（玩家换过客户端、重打过包、或上一次尝试根本没落位成功）。
// 那时留着一份与现场不符的旧备份只有两种下场：卸载还原出一份玩家早就不用的 EXE，
// 或者因为"备份与登记不符"直接拒绝还原。还原凭据必须以**现场**为准，所以这里刷新它。
func backupFileOpt(client, modID, target, liveSHA string, refresh bool) (string, error) {
	backup := filepath.Join(backupRoot(client, modID), filepath.FromSlash(target))
	if h, _, err := FileSHA256(backup); err == nil && h != "" {
		if strings.EqualFold(h, liveSHA) {
			return backup, nil
		}
		if !refresh {
			return "", fmt.Errorf("既有备份与现场不一致，拒绝覆盖备份：%s", backup)
		}
	}
	if err := os.MkdirAll(filepath.Dir(backup), 0755); err != nil {
		return "", err
	}
	src := filepath.Join(client, filepath.FromSlash(target))
	out, err := os.CreateTemp(filepath.Dir(backup), ".modkit-*")
	if err != nil {
		return "", err
	}
	defer os.Remove(out.Name())
	in, err := os.Open(src)
	if err != nil {
		return "", err
	}
	defer in.Close()
	hw := &hashWriter{h: sha256.New()}
	// 同时写入备份文件与哈希器：边拷边算，且保证备份真的拿到字节。
	if _, err = io.Copy(io.MultiWriter(out, hw), in); err == nil {
		err = out.Sync()
	}
	closeErr := out.Close()
	if err == nil {
		err = closeErr
	}
	if err == nil {
		err = renameReplace(out.Name(), backup)
	}
	if err != nil {
		return "", err
	}
	if got, _, err := FileSHA256(backup); err != nil || !strings.EqualFold(got, liveSHA) {
		return "", fmt.Errorf("备份复核失败：%s", target)
	}
	return backup, nil
}

// removeVerified 删除"由本 mod 新增"的文件：哈希不符（现场被第三方动过）时拒绝。
func removeVerified(client, target, installedSHA string) error {
	live, _, err := FileSHA256(filepath.Join(client, filepath.FromSlash(target)))
	if err != nil {
		return err
	}
	if live == "" {
		return nil // 已经不在，视为完成
	}
	if !strings.EqualFold(live, installedSHA) {
		return fmt.Errorf("现场被第三方改动，保留现场不删除：%s（现场 %s）", target, short(live))
	}
	return os.Remove(filepath.Join(client, filepath.FromSlash(target)))
}

// restoreVerified 用备份还原目标：备份必须先通过哈希复核，现场必须是
// "我们装上去的状态"或"本来就是原状"才动手，其余一律保留现场。
func restoreVerified(client, target, backup, originalSHA, installedSHA string) error {
	live, _, err := FileSHA256(filepath.Join(client, filepath.FromSlash(target)))
	if err != nil {
		return err
	}
	if live == "" || strings.EqualFold(live, originalSHA) {
		return nil // 目标不存在或已经是原状
	}
	if !strings.EqualFold(live, installedSHA) {
		return fmt.Errorf("现场被第三方改动，保留现场不还原：%s（现场 %s）", target, short(live))
	}
	bh, _, err := FileSHA256(backup)
	if err != nil {
		return err
	}
	if bh == "" || !strings.EqualFold(bh, originalSHA) {
		return fmt.Errorf("备份损坏或缺失，拒绝还原：%s", backup)
	}
	return copyFileVerified(backup, filepath.Join(client, filepath.FromSlash(target)), 0, originalSHA)
}
