//go:build windows

package mempatch

import (
	"fmt"
	"path/filepath"
	"strings"
	"syscall"
	"unsafe"
)

// LoadedDLL returns a module's actual path, without loading code into the editor.
func LoadedDLL(pid uint32, name string) (string, error) {
	snap, err := snapshot(th32csSnapModule|th32csSnapModule32, pid)
	if err != nil {
		return "", err
	}
	defer closeHandle(snap)
	var entry moduleEntry32
	entry.Size = uint32(unsafe.Sizeof(entry))
	ret, _, err := procModule32FirstW.Call(uintptr(snap), uintptr(unsafe.Pointer(&entry)))
	if ret == 0 {
		return "", err
	}
	for {
		if strings.EqualFold(syscall.UTF16ToString(entry.ModuleName[:]), name) {
			return syscall.UTF16ToString(entry.ExePath[:]), nil
		}
		ret, _, _ = procModule32NextW.Call(uintptr(snap), uintptr(unsafe.Pointer(&entry)))
		if ret == 0 {
			return "", nil
		}
	}
}

// LoadDLL uses the target's LoadLibraryW address (including forwarded exports).
// The remote buffer contains only a UTF-16 path, never executable payload bytes.
func LoadDLL(pid uint32, path string) error {
	if !filepath.IsAbs(path) {
		return fmt.Errorf("DLL路径必须是绝对路径")
	}
	loaded, err := LoadedDLL(pid, filepath.Base(path))
	if err != nil {
		return err
	}
	if loaded != "" {
		if !strings.EqualFold(filepath.Clean(loaded), filepath.Clean(path)) {
			return fmt.Errorf("同名DLL已从其他位置加载：%s", loaded)
		}
		return nil
	}
	ptr, err := syscall.UTF16FromString(path)
	if err != nil {
		return err
	}
	load := kernel32.NewProc("LoadLibraryW")
	if err = load.Find(); err != nil {
		return err
	}
	address := load.Addr()
	var module uintptr
	ok, _, err := kernel32.NewProc("GetModuleHandleExW").Call(6, address, uintptr(unsafe.Pointer(&module)))
	if ok == 0 {
		return err
	}
	buf := make([]uint16, 32768)
	n, _, err := kernel32.NewProc("GetModuleFileNameW").Call(module, uintptr(unsafe.Pointer(&buf[0])), uintptr(len(buf)))
	if n == 0 {
		return err
	}
	remoteBase, err := moduleBase(pid, filepath.Base(syscall.UTF16ToString(buf[:n])))
	if err != nil {
		return err
	}
	start := uintptr(remoteBase) + address - module
	h, _, err := procOpenProcess.Call(uintptr(0x0002|processVMOperation|processVMRead|processVMWrite|processQueryInformation), 0, uintptr(pid))
	if h == 0 {
		return fmt.Errorf("无法加载DLL，请以管理员身份运行：%v", err)
	}
	defer closeHandle(syscall.Handle(h))
	size := uintptr(len(ptr) * 2)
	allocation, _, err := kernel32.NewProc("VirtualAllocEx").Call(h, 0, size, 0x3000, pageReadWrite)
	if allocation == 0 {
		return err
	}
	freeBuffer := true
	defer func() {
		if freeBuffer {
			kernel32.NewProc("VirtualFreeEx").Call(h, allocation, 0, 0x8000)
		}
	}()
	var written uintptr
	ok, _, err = procWriteProcessMemory.Call(h, allocation, uintptr(unsafe.Pointer(&ptr[0])), size, uintptr(unsafe.Pointer(&written)))
	if ok == 0 || written != size {
		return fmt.Errorf("写入DLL路径失败：%v", err)
	}
	thread, _, err := kernel32.NewProc("CreateRemoteThread").Call(h, 0, 0, start, allocation, 0, 0)
	if thread == 0 {
		return fmt.Errorf("创建DLL加载线程失败：%v", err)
	}
	defer closeHandle(syscall.Handle(thread))
	wait, _, err := kernel32.NewProc("WaitForSingleObject").Call(thread, 10000)
	if wait != 0 {
		// The loading thread may still be using the path; never free it on timeout.
		freeBuffer = false
		return fmt.Errorf("DLL加载等待未完成（%d）：%v；请查看状态后再试", wait, err)
	}
	// A thread exit code truncates HMODULE on x64; enumerate modules instead.
	loaded, err = LoadedDLL(pid, filepath.Base(path))
	if err != nil {
		return err
	}
	if !strings.EqualFold(filepath.Clean(loaded), filepath.Clean(path)) {
		return fmt.Errorf("客户端未加载指定DLL")
	}
	return nil
}
