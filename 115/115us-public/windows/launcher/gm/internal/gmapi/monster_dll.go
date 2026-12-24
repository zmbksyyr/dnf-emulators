//go:build windows

package gmapi

import (
	"dfolauncher/gm/internal/dllbridge"
	"dfolauncher/gm/internal/dllconfig"
	"dfolauncher/gm/internal/gmrules"
	"dfolauncher/gm/internal/mempatch"
	"fmt"
	"os"
	"path/filepath"
	"strings"
	"sync"
	"time"
)

type monsterLiveState struct{ mu sync.Mutex }

func (s *Server) monsterLiveStatus() (LiveStatus, bool) {
	status := LiveStatus{Available: true, Engine: "monster-dll", ToolElevated: mempatch.IsElevated(), Notes: []string{"DLL独立读取规则；关闭工具后继续执行。停用会恢复存活怪物，DLL保留在进程中直到游戏退出。"}}
	client, err := s.ResolveClientDir()
	if err != nil {
		status.LastError = err.Error()
		return status, true
	}
	status.ClientPath = filepath.Join(client, mempatch.ProcessName)
	status.AutoLoad, err = dllbridge.VerifyInstalled(client)
	if err != nil {
		status.LastError = err.Error()
	}
	c, configErr := dllconfig.ReadConfig(dllconfig.ConfigPath(client))
	if configErr == nil {
		status.ConfigEnabled = c.Enabled
	}
	pid, err := mempatch.FindProcess(mempatch.ProcessName)
	if err != nil {
		return status, true
	}
	actual, err := mempatch.MainModulePath(pid)
	if err != nil || !strings.EqualFold(filepath.Clean(actual), filepath.Clean(status.ClientPath)) {
		status.LastError = "正在运行的游戏与所选客户端路径不一致"
		return status, true
	}
	status.GameRunning, status.GamePID = true, pid
	loaded, err := mempatch.LoadedDLL(pid, dllconfig.DLLName)
	if err != nil {
		status.LastError = err.Error()
		return status, true
	}
	if loaded == "" {
		return status, true
	}
	if !strings.EqualFold(filepath.Clean(loaded), filepath.Join(dllconfig.Dir(client), dllconfig.DLLName)) {
		status.Conflict = "游戏已加载其他位置的同名难度DLL：" + loaded
		return status, true
	}
	status.DLLLoaded = true
	var state dllconfig.Status
	if err := dllconfig.Read(dllconfig.StatusPath(client, pid), &state); err != nil {
		status.LastError = "DLL已加载，等待初始化状态"
		return status, true
	}
	if state.PID != pid || time.Now().UnixMilli()-state.Heartbeat > 4000 {
		status.LastError = "DLL状态已过期，执行器未确认存活"
		return status, true
	}
	status.Attached = state.Attached
	status.DLLVersion = state.Version
	status.DungeonID, status.RuleName = state.DungeonID, state.RuleName
	status.Monsters, status.Applied, status.Rates = state.Monsters, state.Applied, state.Rates
	status.UpdatedAt, status.LastError = state.UpdatedAt, state.LastError
	if state.Attached && !strings.EqualFold(filepath.Clean(state.Root), filepath.Clean(s.paths.root)) {
		status.Conflict = "DLL使用另一服务端的规则；请停用后重新加载"
	}
	if configErr == nil && state.Revision != c.Revision && status.LastError == "" {
		status.LastError = "等待DLL读取新配置"
	}
	return status, true
}

func (s *Server) MonsterAudit() (any, error) {
	pid, err := mempatch.FindProcess(mempatch.ProcessName)
	if err != nil {
		return nil, err
	}
	r, err := mempatch.NewMonsterRuntimeReadOnly(pid)
	if err != nil {
		return nil, err
	}
	defer r.Close()
	scene, err := r.Snapshot()
	if err != nil {
		return nil, err
	}
	return map[string]any{"readOnly": true, "dungeonId": scene.DungeonID, "monsters": r.Audit(scene)}, nil
}

func (s *Server) stopMonsterLive() error {
	s.monsters.mu.Lock()
	defer s.monsters.mu.Unlock()
	client, err := s.ResolveClientDir()
	if err != nil {
		return nil
	}
	c, err := dllconfig.ReadConfig(dllconfig.ConfigPath(client))
	if os.IsNotExist(err) {
		return nil
	}
	if err != nil {
		return err
	}
	c.Enabled = false
	c.Stamp()
	if err = dllconfig.Write(dllconfig.ConfigPath(client), c); err != nil {
		return err
	}
	pid, err := mempatch.FindProcess(mempatch.ProcessName)
	if err != nil {
		return nil
	}
	loaded, err := mempatch.LoadedDLL(pid, dllconfig.DLLName)
	if err != nil {
		return err
	}
	if loaded == "" {
		return nil
	}
	if !strings.EqualFold(filepath.Clean(loaded), filepath.Join(dllconfig.Dir(client), dllconfig.DLLName)) {
		return fmt.Errorf("同名DLL来自其他目录，无法确认恢复")
	}
	deadline := time.Now().Add(5 * time.Second)
	for time.Now().Before(deadline) {
		var status dllconfig.Status
		if dllconfig.Read(dllconfig.StatusPath(client, pid), &status) == nil && status.PID == pid && status.Revision == c.Revision && !status.Attached {
			if !status.Restored || status.LastError != "" {
				return fmt.Errorf("DLL停止恢复：%s", status.LastError)
			}
			return nil
		}
		time.Sleep(100 * time.Millisecond)
	}
	return fmt.Errorf("DLL已设为停用，但未在5秒内确认恢复；请查看状态或退出游戏")
}

func (s *Server) PatchLiveStart(req PatchRequest) (LiveStatus, error) {
	s.monsters.mu.Lock()
	defer s.monsters.mu.Unlock()
	client, err := s.ResolveClientDir()
	if err != nil {
		return LiveStatus{}, err
	}
	catalog, err := s.rulesCatalog()
	if err != nil {
		return LiveStatus{}, err
	}
	c := dllconfig.Config{Schema: 1, Enabled: true, Root: s.paths.root, RulesPath: filepath.Join(s.rulesStorageDir(), gmrules.FileName), CatalogPath: filepath.Join(dllconfig.Dir(client), "catalog.json")}
	c.Stamp()
	pid, findErr := mempatch.FindProcess(mempatch.ProcessName)
	if findErr == nil {
		actual, e := mempatch.MainModulePath(pid)
		if e != nil || !strings.EqualFold(filepath.Clean(actual), filepath.Join(client, mempatch.ProcessName)) {
			return LiveStatus{}, fmt.Errorf("运行中的游戏与所选客户端不一致")
		}
		// Validate field fingerprints before loading the worker.
		check, e := mempatch.NewMonsterRuntimeReadOnly(pid)
		if e != nil {
			return LiveStatus{}, e
		}
		check.Close()
		loaded, e := mempatch.LoadedDLL(pid, dllconfig.DLLName)
		if e != nil {
			return LiveStatus{}, e
		}
		if loaded != "" {
			if !strings.EqualFold(filepath.Clean(loaded), filepath.Join(dllconfig.Dir(client), dllconfig.DLLName)) {
				return LiveStatus{}, fmt.Errorf("同名DLL已从其他目录加载：%s", loaded)
			}
			var state dllconfig.Status
			if dllconfig.Read(dllconfig.StatusPath(client, pid), &state) == nil {
				if state.Version != dllconfig.Version {
					return LiveStatus{}, fmt.Errorf("游戏仍加载旧版DLL，请重启游戏再更新")
				}
				if state.Attached && !strings.EqualFold(filepath.Clean(state.Root), filepath.Clean(s.paths.root)) {
					return LiveStatus{}, fmt.Errorf("DLL正在使用另一服务端的规则，请先停用")
				}
			}
		}
	}
	if err = dllbridge.Install(client, c, catalog); err != nil {
		return LiveStatus{}, err
	}
	if findErr == nil {
		if err = mempatch.LoadDLL(pid, filepath.Join(dllconfig.Dir(client), dllconfig.DLLName)); err != nil {
			return s.PatchLiveStatus(), err
		}
		deadline := time.Now().Add(6 * time.Second)
		for time.Now().Before(deadline) {
			status := s.PatchLiveStatus()
			if status.Attached {
				return status, nil
			}
			time.Sleep(100 * time.Millisecond)
		}
		status := s.PatchLiveStatus()
		return status, fmt.Errorf("DLL已安装，但尚未启动执行器：%s", status.LastError)
	}
	return s.PatchLiveStatus(), nil
}

func (s *Server) DLLRemove() (LiveStatus, error) {
	s.monsters.mu.Lock()
	defer s.monsters.mu.Unlock()
	client, err := s.ResolveClientDir()
	if err != nil {
		return LiveStatus{}, err
	}
	if _, err = mempatch.FindProcess(mempatch.ProcessName); err == nil {
		return LiveStatus{}, fmt.Errorf("请先退出115游戏再卸载DLL")
	}
	c, err := dllconfig.ReadConfig(dllconfig.ConfigPath(client))
	if err != nil {
		return LiveStatus{}, err
	}
	c.Enabled = false
	c.Stamp()
	if err = dllconfig.Write(dllconfig.ConfigPath(client), c); err != nil {
		return LiveStatus{}, err
	}
	if err = dllbridge.Remove(client); err != nil {
		return LiveStatus{}, err
	}
	return s.PatchLiveStatus(), nil
}
