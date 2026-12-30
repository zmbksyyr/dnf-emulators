//go:build !windows

package notice

import (
	"os"
	"os/exec"
)

func show(text string) error {
	if os.Getenv("DISPLAY") == "" && os.Getenv("WAYLAND_DISPLAY") == "" {
		return nil
	}
	return exec.Command("zenity", "--info", "--title=墨客开源 · 游戏服务端", "--text="+text).Run()
}
