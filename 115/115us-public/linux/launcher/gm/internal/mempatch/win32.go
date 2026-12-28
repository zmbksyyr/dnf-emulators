//go:build windows

package mempatch

import (
	"encoding/binary"
	"fmt"
	"syscall"
	"unsafe"
)

// win32.go —— 只用 stdlib syscall 调 kernel32（本机 x/sys/windows 版本太旧，
// 缺 ReadProcessMemory / VirtualProtectEx / MODULEENTRY32W 这些；而且这样零新依赖）。

var (
	kernel32                 = syscall.NewLazyDLL("kernel32.dll")
	procOpenProcess          = kernel32.NewProc("OpenProcess")
	procCloseHandle          = kernel32.NewProc("CloseHandle")
	procReadProcessMemory    = kernel32.NewProc("ReadProcessMemory")
	procWriteProcessMemory   = kernel32.NewProc("WriteProcessMemory")
	procVirtualProtectEx     = kernel32.NewProc("VirtualProtectEx")
	procCreateToolhelp32Snap = kernel32.NewProc("CreateToolhelp32Snapshot")
	procProcess32FirstW      = kernel32.NewProc("Process32FirstW")
	procProcess32NextW       = kernel32.NewProc("Process32NextW")
	procModule32FirstW       = kernel32.NewProc("Module32FirstW")
	procModule32NextW        = kernel32.NewProc("Module32NextW")
	procGetExitCodeProcess   = kernel32.NewProc("GetExitCodeProcess")
)

const (
	th32csSnapProcess  = 0x00000002
	th32csSnapModule   = 0x00000008
	th32csSnapModule32 = 0x00000010

	processVMOperation      = 0x0008
	processVMRead           = 0x0010
	processVMWrite          = 0x0020
	processQueryInformation = 0x0400
	pageExecuteReadWrite    = 0x40
	pageReadWrite           = 0x04
	stillActive             = 259
	invalidHandleValue      = ^uintptr(0)
	maxPath                 = 260
)

type processEntry32 struct {
	Size            uint32
	CntUsage        uint32
	ProcessID       uint32
	DefaultHeapID   uintptr
	ModuleID        uint32
	CntThreads      uint32
	ParentProcessID uint32
	PriClassBase    int32
	Flags           uint32
	ExeFile         [maxPath]uint16
}

// moduleEntry32 必须与 Windows 的 MODULEENTRY32W **逐字段一致**（总大小 1080 字节）：
// 之前把 szModule 写成 [32]uint16（应为 256），导致 dwSize=632，
// Module32FirstW 直接返回 ERROR_BAD_LENGTH（"command length is incorrect"）。
type moduleEntry32 struct {
	Size         uint32
	ModuleID     uint32
	ProcessID    uint32
	GlblcntUsage uint32
	ProccntUsage uint32
	ModBaseAddr  uintptr
	ModBaseSize  uint32
	Module       uintptr
	ModuleName   [256]uint16 // MAX_MODULE_NAME32+1
	ExePath      [maxPath]uint16
}

func openProcess(pid uint32) (syscall.Handle, error) {
	ret, _, err := procOpenProcess.Call(
		uintptr(processVMOperation|processVMRead|processVMWrite|processQueryInformation),
		0, uintptr(pid))
	if ret == 0 {
		if errno, ok := err.(syscall.Errno); ok && errno == 5 { // ERROR_ACCESS_DENIED
			return 0, fmt.Errorf("%w：游戏可能是以管理员身份启动的，请用「以管理员身份重启工具」再试（OpenProcess 错误：%v）",
				ErrAccessDenied, err)
		}
		return 0, fmt.Errorf("OpenProcess(%d) 失败：%v", pid, err)
	}
	return syscall.Handle(ret), nil
}

// currentProcess 返回当前进程的伪句柄。
func currentProcess() syscall.Handle {
	ret, _, _ := kernel32.NewProc("GetCurrentProcess").Call()
	return syscall.Handle(ret)
}

// readProcessMemoryBestEffort 尽量多读一段内存：
//  1. 先按所在区域的边界裁剪（ReadProcessMemory 要求整段都可读，跨到区域末尾就会整体失败）；
//  2. 仍失败就不断减半，直到能读出来（至少 16 字节）。
//
// 载荷页常常正好贴在区域末尾，必须这样读，否则会"整段失败、什么都拿不到"。
func readProcessMemoryBestEffort(handle syscall.Handle, address uint64, size int) []byte {
	if size <= 0 {
		return nil
	}
	if _, regionBase, err := RegionTypeAt(handle, address); err == nil {
		// 取区域大小：再用 VirtualQueryEx 读一次完整信息
		proc := kernel32.NewProc("VirtualQueryEx")
		buffer := make([]byte, unsafe.Sizeof(memoryBasicInformation{}))
		if ret, _, _ := proc.Call(uintptr(handle), uintptr(address), uintptr(unsafe.Pointer(&buffer[0])), uintptr(len(buffer))); ret != 0 {
			info := (*memoryBasicInformation)(unsafe.Pointer(&buffer[0]))
			end := uint64(info.BaseAddress) + uint64(info.RegionSize)
			if end > address && end-address < uint64(size) {
				size = int(end - address)
			}
		}
		_ = regionBase
	}
	for size >= 16 {
		if buf, err := readProcessMemoryBytes(handle, address, size); err == nil {
			return buf
		}
		size /= 2
	}
	return nil
}

// readProcessMemoryBytes 读一段内存（按长度分配切片，便于测试与校验用）。
func readProcessMemoryBytes(handle syscall.Handle, address uint64, size int) ([]byte, error) {
	buf := make([]byte, size)
	if err := readProcessMemory(handle, address, buf); err != nil {
		return nil, err
	}
	return buf, nil
}

// memoryRegion 是一段可读的目标进程内存。
type memoryRegion struct {
	Base uint64
	Size uint64
	// Private 为真表示 MEM_PRIVATE（堆/栈等运行时数据）；映射文件与镜像为假
	Private bool
	// Executable 表示该区域可执行（用于扫描已安装的钩子）
	Executable bool
}

// memoryBasicInformation 对应 MEMORY_BASIC_INFORMATION（x64）。
type memoryBasicInformation struct {
	BaseAddress       uintptr
	AllocationBase    uintptr
	AllocationProtect uint32
	_                 uint32
	RegionSize        uintptr
	State             uint32
	Protect           uint32
	Type              uint32
	_                 uint32
}

// RegionProtectAt 查某个地址所在区域的保护属性（用于判断目标页是不是可执行的载荷页）。
func RegionProtectAt(handle syscall.Handle, address uint64) (uint32, error) {
	proc := kernel32.NewProc("VirtualQueryEx")
	buffer := make([]byte, unsafe.Sizeof(memoryBasicInformation{}))
	ret, _, err := proc.Call(uintptr(handle), uintptr(address), uintptr(unsafe.Pointer(&buffer[0])), uintptr(len(buffer)))
	if ret == 0 {
		return 0, err
	}
	info := (*memoryBasicInformation)(unsafe.Pointer(&buffer[0]))
	return info.Protect, nil
}

// virtualAllocExNear 尽量在 near 地址附近申请一页内存（保护由调用方给）。
// 为什么需要：`E9 rel32` 与 rip 相对寻址都只能覆盖 ±2GB，载荷/数据页必须放在镜像附近；
// 测试里如果随便申请，可能跑到几 TB 之外，钩子根本跳不过去（这个坑踩过）。
func virtualAllocExNear(handle syscall.Handle, near uint64, size uintptr, protect uint32) (uint64, error) {
	const memCommitReserve = 0x3000
	proc := kernel32.NewProc("VirtualAllocEx")
	// 在 ±1GB 内按 16MB 步进扫空位（曾在 02:23 因为近处被占满而退回系统地址，
	// 结果载荷离函数超过 2GB、jmp 编不出来 → 跟踪装不上）。
	candidates := make([]uint64, 0, 128)
	for step := uint64(0x1000000); step <= 0x40000000; step += 0x1000000 {
		candidates = append(candidates, near+0x08000000+step)
		candidates = append(candidates, near+0x08000000-step)
	}
	for _, candidate := range candidates {
		if candidate < 0x10000 || candidate > 0x7FFFFFFFFFFF {
			continue
		}
		ret, _, _ := proc.Call(uintptr(handle), uintptr(candidate), size, memCommitReserve, uintptr(protect))
		if ret != 0 {
			return uint64(ret), nil
		}
	}
	// 退路：让系统自己挑地址。挑远了也还有救 —— 载荷生成时会核 rip 相对位移能不能编出来，
	// 编不出来就明确报错，绝不会写出一个跳歪的钩子（那才是真的会把游戏弄退）。
	ret, _, err := proc.Call(uintptr(handle), 0, size, memCommitReserve, uintptr(protect))
	if ret == 0 {
		return 0, fmt.Errorf("在 %#x 附近申请内存失败：%v", near, err)
	}
	return uint64(ret), nil
}

// virtualFreeEx 释放 virtualAllocExNear 申请的那块（MEM_RELEASE=0x8000，要传 size=0）。
func virtualFreeEx(handle syscall.Handle, va uint64) error {
	proc := kernel32.NewProc("VirtualFreeEx")
	ret, _, err := proc.Call(uintptr(handle), uintptr(va), 0, 0x8000)
	if ret == 0 {
		return fmt.Errorf("VirtualFreeEx(%#x) 失败：%v", va, err)
	}
	return nil
}

// readImageSize 从目标进程的 PE 头读 SizeOfImage（用于区分镜像内外）。
func readImageSize(handle syscall.Handle, base uint64) uint64 {
	header := make([]byte, 0x400)
	if err := readProcessMemory(handle, base, header); err != nil {
		return 0
	}
	if header[0] != 'M' || header[1] != 'Z' {
		return 0
	}
	peOffset := binary.LittleEndian.Uint32(header[0x3C:])
	if uint64(peOffset)+0x60 > uint64(len(header)) {
		return 0
	}
	// COFF 头 20 字节 + 可选头偏移 0x38 处是 SizeOfImage
	sizeOfImage := binary.LittleEndian.Uint32(header[peOffset+0x18+0x38:])
	return uint64(sizeOfImage)
}

// memoryRegions 枚举目标进程里"可读且已提交"的内存区域（用于扫描数据表）。
func memoryRegions(handle syscall.Handle) ([]memoryRegion, error) {
	const (
		memCommit    = 0x1000
		pageNoAccess = 0x01
		pageGuard    = 0x100
		maxAddress   = 0x7FFFFFFFFFFF
	)
	proc := kernel32.NewProc("VirtualQueryEx")
	var regions []memoryRegion
	buffer := make([]byte, unsafe.Sizeof(memoryBasicInformation{}))
	address := uint64(0)
	for address < maxAddress {
		ret, _, _ := proc.Call(uintptr(handle), uintptr(address), uintptr(unsafe.Pointer(&buffer[0])), uintptr(len(buffer)))
		if ret == 0 {
			break
		}
		info := (*memoryBasicInformation)(unsafe.Pointer(&buffer[0]))
		base := uint64(info.BaseAddress)
		size := uint64(info.RegionSize)
		if size == 0 {
			break
		}
		if info.State == memCommit && info.Protect&pageNoAccess == 0 && info.Protect&pageGuard == 0 {
			const memPrivate = 0x20000
			executable := info.Protect&0x10 != 0 || info.Protect&0x20 != 0 || info.Protect&0x40 != 0 || info.Protect&0x80 != 0
			regions = append(regions, memoryRegion{Base: base, Size: size, Private: info.Type == memPrivate, Executable: executable})
		}
		address = base + size
	}
	return regions, nil
}

// 内存区域类型（MEMORY_BASIC_INFORMATION.Type）
const (
	MemImage   = 0x1000000
	MemMapped  = 0x40000
	MemPrivate = 0x20000
)

// RegionTypeAt 查某个地址所在内存区域的类型与基址。
// 用途：判断一个跳转目标是不是"补丁 DLL 自己申请的可执行页"（MEM_PRIVATE），
// 而不是客户端镜像里的原代码（MEM_IMAGE）。这是区分"真被接管"和"客户端自己的 call"的关键。
func RegionTypeAt(handle syscall.Handle, address uint64) (uint32, uint64, error) {
	proc := kernel32.NewProc("VirtualQueryEx")
	buffer := make([]byte, unsafe.Sizeof(memoryBasicInformation{}))
	ret, _, err := proc.Call(uintptr(handle), uintptr(address), uintptr(unsafe.Pointer(&buffer[0])), uintptr(len(buffer)))
	if ret == 0 {
		return 0, 0, err
	}
	info := (*memoryBasicInformation)(unsafe.Pointer(&buffer[0]))
	return info.Type, uint64(info.BaseAddress), nil
}

// virtualAllocEx 在目标进程里申请一块内存（用于放试验载荷）。
func virtualAllocEx(handle syscall.Handle, size uintptr) (uint64, error) {
	proc := kernel32.NewProc("VirtualAllocEx")
	const memCommitReserve = 0x3000
	const pageExecuteReadWrite = 0x40
	ret, _, err := proc.Call(uintptr(handle), 0, size, memCommitReserve, pageExecuteReadWrite)
	if ret == 0 {
		return 0, fmt.Errorf("VirtualAllocEx(%d) 失败：%v", size, err)
	}
	return uint64(ret), nil
}

// executablePath 返回本程序完整路径。
func executablePath() (string, error) {
	buf := make([]uint16, maxPath*4)
	ret, _, err := kernel32.NewProc("GetModuleFileNameW").Call(0,
		uintptr(unsafe.Pointer(&buf[0])), uintptr(len(buf)))
	if ret == 0 {
		return "", fmt.Errorf("GetModuleFileNameW 失败：%v", err)
	}
	return syscall.UTF16ToString(buf[:ret]), nil
}

func closeHandle(handle syscall.Handle) {
	if handle != 0 {
		_, _, _ = procCloseHandle.Call(uintptr(handle))
	}
}

func readProcessMemory(handle syscall.Handle, va uint64, buf []byte) error {
	if len(buf) == 0 {
		return nil
	}
	var read uintptr
	ret, _, err := procReadProcessMemory.Call(uintptr(handle), uintptr(va),
		uintptr(unsafe.Pointer(&buf[0])), uintptr(len(buf)), uintptr(unsafe.Pointer(&read)))
	if ret == 0 {
		return fmt.Errorf("ReadProcessMemory(%#x) 失败：%v", va, err)
	}
	if int(read) != len(buf) {
		return fmt.Errorf("只读到 %d/%d 字节", read, len(buf))
	}
	return nil
}

func writeProcessMemory(handle syscall.Handle, va uint64, buf []byte) error {
	if len(buf) == 0 {
		return nil
	}
	var written uintptr
	ret, _, err := procWriteProcessMemory.Call(uintptr(handle), uintptr(va),
		uintptr(unsafe.Pointer(&buf[0])), uintptr(len(buf)), uintptr(unsafe.Pointer(&written)))
	if ret == 0 {
		return fmt.Errorf("WriteProcessMemory(%#x) 失败：%v", va, err)
	}
	if int(written) != len(buf) {
		return fmt.Errorf("只写入 %d/%d 字节", written, len(buf))
	}
	return nil
}

func virtualProtectEx(handle syscall.Handle, va uint64, size uintptr, protect uint32) (uint32, error) {
	var old uint32
	ret, _, err := procVirtualProtectEx.Call(uintptr(handle), uintptr(va), size,
		uintptr(protect), uintptr(unsafe.Pointer(&old)))
	if ret == 0 {
		return 0, fmt.Errorf("VirtualProtectEx(%#x, %d) 失败：%v", va, size, err)
	}
	return old, nil
}

func snapshot(flags uint32, pid uint32) (syscall.Handle, error) {
	ret, _, err := procCreateToolhelp32Snap.Call(uintptr(flags), uintptr(pid))
	if ret == invalidHandleValue || ret == 0 {
		return 0, fmt.Errorf("CreateToolhelp32Snapshot 失败：%v", err)
	}
	return syscall.Handle(ret), nil
}

func processAlive(handle syscall.Handle) bool {
	if handle == 0 {
		return false
	}
	var code uint32
	ret, _, _ := procGetExitCodeProcess.Call(uintptr(handle), uintptr(unsafe.Pointer(&code)))
	if ret == 0 {
		return false
	}
	return code == stillActive
}
