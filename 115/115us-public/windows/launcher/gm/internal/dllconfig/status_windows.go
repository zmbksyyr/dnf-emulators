//go:build windows

package dllconfig

import "dfolauncher/gm/internal/difficultyengine"

type Status struct {
	difficultyengine.Status
	Version   string `json:"version"`
	PID       uint32 `json:"pid"`
	Loaded    bool   `json:"loaded"`
	Enabled   bool   `json:"enabled"`
	Attached  bool   `json:"attached"`
	Revision  string `json:"revision"`
	Root      string `json:"root"`
	Restored  bool   `json:"restored"`
	Heartbeat int64  `json:"heartbeat"`
}
