//go:build !windows

package gmapi

import "errors"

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

type monsterLiveState struct{}
var errClientPatchUnavailable = errors.New("Windows client DLL operations are unavailable on the Linux server")
func (s *Server) PatchLiveStatus() LiveStatus { return LiveStatus{Available: false, LastError: errClientPatchUnavailable.Error()} }
func (s *Server) PatchLiveStart(PatchRequest) (LiveStatus, error) { return s.PatchLiveStatus(), errClientPatchUnavailable }
func (s *Server) PatchLiveStop() (LiveStatus, error) { return s.PatchLiveStatus(), errClientPatchUnavailable }
func (s *Server) DLLRemove() (LiveStatus, error) { return s.PatchLiveStatus(), errClientPatchUnavailable }
