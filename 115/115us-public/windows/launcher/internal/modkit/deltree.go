package modkit

import (
	"errors"
	"fmt"
	"io/fs"
	"os"
	"path/filepath"
)

// 目录删除在 Windows 上不能只靠 os.RemoveAll。
//
// # 为什么
//
// os.RemoveAll 走的是 POSIX 删除语义：先递归删内容，最后对**目录本身**调
// unlinkat。而 Windows 上传���目录要求 DELETE 权限，很多受管目录（工作区的
// ACL 里带 `Everyone: Deny DeleteSubdirectoriesAndFiles`）会拒掉它，
// 报 `unlinkat <dir>: Access is denied`；可经典 Win32 RemoveDirectory 却能成功。
//
// 实测（本机 115 工作区）：同一个 Go 进程
//   - os.RemoveAll(mods/x)            → unlinkat: Access is denied
//   - os.Remove(每个子项); os.Remove(mods/x) → 成功
//
// 这不是"环境特例"——受管/加固目录在企业机器上很常见。所以引擎自带一条
// 回退路径：RemoveAll 失败就显式逐项删除（深度优先），再删空目录。
// 这样既保留 RemoveAll 在普通情况下的效率，也不会在加固目录上整个功能失效。

// removeTree 删除一棵目录树，失败时回退到显式逐项删除。
//
// 语义与 os.RemoveAll 一致：目标不存在算成功。
func removeTree(path string) error {
	err := os.RemoveAll(path)
	if err == nil {
		return nil
	}
	if _, statErr := os.Lstat(path); errors.Is(statErr, fs.ErrNotExist) {
		return nil // 其实已经没了
	}
	fallbackErr := removeTreeExplicit(path)
	if fallbackErr == nil {
		return nil
	}
	// 两条路都失败：把两个错误都报出来，便于定位（哪个原语被拒很关键）。
	return fmt.Errorf("删除 %s 失败：RemoveAll=%v；逐项删除=%v", path, err, fallbackErr)
}

// removeTreeExplicit 显式深度优先删除：先删子项，再用 os.Remove 删空目录。
func removeTreeExplicit(path string) error {
	entries, err := os.ReadDir(path)
	if err != nil {
		if errors.Is(err, fs.ErrNotExist) {
			return nil
		}
		return err
	}
	for _, e := range entries {
		full := filepath.Join(path, e.Name())
		if e.IsDir() {
			if err := removeTreeExplicit(full); err != nil {
				return err
			}
			continue
		}
		// 只读文件会挡住删除，先清位再删。
		if err := os.Remove(full); err != nil {
			if chmodErr := os.Chmod(full, 0o666); chmodErr == nil {
				if err2 := os.Remove(full); err2 == nil {
					continue
				}
			}
			return err
		}
	}
	// 目录本身可能是只读属性。
	if err := os.Remove(path); err != nil {
		if chmodErr := os.Chmod(path, 0o777); chmodErr == nil {
			if err2 := os.Remove(path); err2 == nil {
				return nil
			}
		}
		return err
	}
	return nil
}
