package notice

import (
	"errors"
	"golang.org/x/sys/windows"
)

func show(text string) error {
	body, err := windows.UTF16PtrFromString(text)
	if err != nil {
		return err
	}
	title, _ := windows.UTF16PtrFromString("墨客开源 · 游戏服务端")
	id, err := windows.MessageBox(0, body, title, windows.MB_OKCANCEL|windows.MB_ICONINFORMATION)
	if err != nil {
		return err
	}
	if id != 1 {
		return errors.New("已取消服务端启动")
	}
	return nil
}
