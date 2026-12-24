//go:build windows

package gmapi

import (
	"fmt"
	"os"
	"path/filepath"
)

type PatchRequest struct{}
type LiveStatus struct {
	DLLLoaded     bool   `json:"dllLoaded"`
	DLLVersion    string `json:"dllVersion,omitempty"`
	AutoLoad      bool   `json:"autoLoad"`
	ConfigEnabled bool   `json:"configEnabled"`
	Engine        string `json:"engine,omitempty"`
	DungeonID     uint32 `json:"dungeonId,omitempty"`
	RuleName      string `json:"ruleName,omitempty"`
	Monsters      int    `json:"monsters,omitempty"`
	Applied       int    `json:"applied,omitempty"`
	// Available 表示这台机器支持实时模式（Windows）。
	Available bool `json:"available"`
	// GameRunning 表示当前是否找到 DFO.exe 进程。
	GameRunning  bool     `json:"gameRunning"`
	GamePID      uint32   `json:"gamePid,omitempty"`
	Attached     bool     `json:"attached"`
	Rates        string   `json:"rates,omitempty"`
	ClientPath   string   `json:"clientPath,omitempty"`
	Conflict     string   `json:"conflict,omitempty"`
	LastError    string   `json:"lastError,omitempty"`
	ToolElevated bool     `json:"toolElevated"`
	UpdatedAt    string   `json:"updatedAt,omitempty"`
	Notes        []string `json:"notes,omitempty"`
}

func (s *Server) ResolveClientDir() (string, error) {
	d := s.paths.clientDir
	if !filepath.IsAbs(d) {
		return "", fmt.Errorf("启动器未提供绝对客户端目录")
	}
	if info, e := os.Stat(filepath.Join(d, "DFO.exe")); e != nil || info.IsDir() {
		return "", fmt.Errorf("所选客户端缺少DFO.exe")
	}
	return filepath.Clean(d), nil
}
func (s *Server) PatchLiveStatus() LiveStatus { status, _ := s.monsterLiveStatus(); return status }
func (s *Server) PatchLiveStop() (LiveStatus, error) {
	err := s.stopMonsterLive()
	return s.PatchLiveStatus(), err
}
