package ui

import (
	"fmt"
	"os"
	"syscall"
	"unsafe"
)

const (
	mbOK            = 0x00000000
	mbIconError     = 0x00000010
	mbSetForeground = 0x00010000
)

// ShowError writes a concise error to stderr and, when allowDialog is true,
// displays a native Windows error dialog. The dialog is only used for real
// interactive launcher failures; automated/CLI runs pass --no-dialog.
func ShowError(allowDialog bool, title, message string) {
	_, _ = fmt.Fprintf(os.Stderr, "[%s] %s\n", title, message)
	if !allowDialog {
		return
	}
	user32 := syscall.NewLazyDLL("user32.dll")
	messageBox := user32.NewProc("MessageBoxW")
	titlePtr, err := syscall.UTF16PtrFromString(title)
	if err != nil {
		return
	}
	messagePtr, err := syscall.UTF16PtrFromString(message)
	if err != nil {
		return
	}
	_, _, _ = messageBox.Call(
		0,
		uintptr(unsafe.Pointer(messagePtr)),
		uintptr(unsafe.Pointer(titlePtr)),
		uintptr(mbOK|mbIconError|mbSetForeground),
	)
}
