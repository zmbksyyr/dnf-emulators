//go:build windows && cgo

package main

/*
#include <stdint.h>
*/
import "C"

import (
	"dfolauncher/gm/internal/difficultyengine"
	"dfolauncher/gm/internal/dllconfig"
	"dfolauncher/gm/internal/gmrules"
	"dfolauncher/gm/internal/mempatch"
	"fmt"
	"os"
	"path/filepath"
	"strings"
	"syscall"
	"time"
	"unsafe"
)

//export DifficultyABI
func DifficultyABI() C.uint32_t { return 3 }

func init() { go run() }
func main() {}

func moduleDirectory() (string, error) {
	k := syscall.NewLazyDLL("kernel32.dll")
	name, _ := syscall.UTF16PtrFromString(dllconfig.DLLName)
	h, _, err := k.NewProc("GetModuleHandleW").Call(uintptr(unsafe.Pointer(name)))
	if h == 0 {
		return "", err
	}
	buf := make([]uint16, 32768)
	n, _, err := k.NewProc("GetModuleFileNameW").Call(h, uintptr(unsafe.Pointer(&buf[0])), uintptr(len(buf)))
	if n == 0 || n >= uintptr(len(buf)) {
		return "", fmt.Errorf("DLL路径读取失败: %v", err)
	}
	return filepath.Dir(syscall.UTF16ToString(buf[:n])), nil
}

func run() {
	dir, err := moduleDirectory()
	if err != nil {
		return
	}
	pid := uint32(os.Getpid())
	statusFile := filepath.Join(dir, fmt.Sprintf("status-%d.json", pid))
	state := dllconfig.Status{Version: dllconfig.Version, PID: pid, Loaded: true, Restored: true}
	var engine *difficultyengine.Engine
	var active dllconfig.Config
	var failedRestore string
	publish := func() {
		state.Heartbeat = time.Now().UnixMilli()
		state.UpdatedAt = time.Now().Format(time.RFC3339)
		_ = dllconfig.Write(statusFile, state)
	}
	defer func() {
		if x := recover(); x != nil {
			state.LastError = fmt.Sprintf("DLL执行器异常，已停止：%v", x)
			state.Restored = false
			if engine != nil {
				if e := engine.Runtime.Close(); e == nil {
					state.Restored = true
				}
			}
			state.Attached = false
			publish()
		}
	}()
	exe, err := os.Executable()
	if err != nil || !strings.EqualFold(filepath.Base(exe), mempatch.ProcessName) {
		state.LastError = "当前进程不是DFO.exe，DLL仅加载、不执行"
		publish()
		return
	}
	for {
		config, err := dllconfig.ReadConfig(filepath.Join(dir, dllconfig.ConfigName))
		if err != nil {
			// Do not continue applying stale rules when the configuration disappears.
			if engine != nil {
				if e := engine.Runtime.Close(); e != nil {
					failedRestore = e.Error()
				}
				engine = nil
			}
			state.Attached, state.Enabled = false, false
			state.Restored = failedRestore == ""
			state.LastError = "读取DLL配置：" + err.Error()
		} else {
			if engine != nil && (!config.Enabled || active.Root != config.Root || active.RulesPath != config.RulesPath || active.CatalogPath != config.CatalogPath) {
				if e := engine.Runtime.Close(); e != nil {
					failedRestore = e.Error()
				}
				engine = nil
			}
			state.Revision, state.Root, state.Enabled = config.Revision, config.Root, config.Enabled
			state.LastError = failedRestore
			if config.Enabled && engine == nil && failedRestore == "" {
				var catalog gmrules.Catalog
				err = dllconfig.Read(config.CatalogPath, &catalog)
				if err == nil {
					var r *mempatch.MonsterRuntime
					r, err = mempatch.NewMonsterRuntime(pid)
					if err == nil {
						engine = &difficultyengine.Engine{Runtime: r, Store: gmrules.Store{Path: config.RulesPath, CatalogVersion: catalog.Version}, ByID: catalog.Index()}
						active = config
					}
				}
				if err != nil {
					state.LastError = err.Error()
				}
			}
			state.Attached = engine != nil
			state.Restored = engine == nil && failedRestore == ""
			if engine != nil {
				state.Status = engine.Tick()
			}
			if !config.Enabled && failedRestore == "" {
				state.Rates = "已停用 · 存活怪物已恢复原值"
				state.RuleName = ""
			}
		}
		publish()
		time.Sleep(200 * time.Millisecond)
	}
}
