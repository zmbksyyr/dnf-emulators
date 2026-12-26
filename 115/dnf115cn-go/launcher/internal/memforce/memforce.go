//go:build windows

// Package memforce writes the DNF primary-channel globals into an already
// running DNF.exe process from outside the process (no DLL injection, no
// remote thread). All offsets and values come from configuration; this
// package never guesses a client version.
package memforce

import (
	"context"
	"encoding/binary"
	"errors"
	"fmt"
	"runtime"
	"strings"
	"syscall"
	"time"
	"unsafe"
)

const (
	processVMOperation = 0x0008
	processVMRead      = 0x0010
	processVMWrite     = 0x0020
	processQueryInfo   = 0x0400
	processAccess      = processVMOperation | processVMRead | processVMWrite | processQueryInfo

	th32csSnapModule   = 0x00000008
	th32csSnapModule32 = 0x00000010
	pageReadWrite      = 0x04

	errorInvalidHandle syscall.Errno = 6
	errorPartialCopy   syscall.Errno = 299
	errorNoMoreFiles   syscall.Errno = 18

	moduleEntrySize = 1080 // sizeof(MODULEENTRY32W) on amd64
	maxModuleName   = 256
	maxModulePath   = 260
)

// Options describes the three primary-channel globals to write. All values
// are little-endian in the target process.
type Options struct {
	FlagRVA         uint64
	FlagValue       uint8
	IpRVA           uint64
	IpValue         uint32
	PortRVA         uint64
	PortValue       uint16
	RetryIntervalMs int
	TimeoutMs       int
	ReadBack        bool
}

// Addresses are absolute virtual addresses derived from the DNF.exe module base.
type Addresses struct {
	Flag uint64
	IP   uint64
	Port uint64
}

// Values is one decoded readback of the three globals.
type Values struct {
	Flag uint8
	IP   uint32
	Port uint16
}

// Result describes one ForcePrimary invocation.
type Result struct {
	PID            uint32
	OK             bool
	Attempts       int
	ModuleAttempts int
	ElapsedMs      int64
	BaseAddress    uint64
	Applied        bool
	Consumed       bool
	Last           Values
}

// EventLogger receives structured event names and fields. The caller maps it
// to the launcher JSONL log (same run_id).
type EventLogger func(event string, fields map[string]any)

// ComputeAddresses returns base + configured RVAs.
func ComputeAddresses(base uint64, opts Options) Addresses {
	return Addresses{
		Flag: base + opts.FlagRVA,
		IP:   base + opts.IpRVA,
		Port: base + opts.PortRVA,
	}
}

// EncodeFlag encodes the u8 flag value (little-endian trivially).
func EncodeFlag(v uint8) []byte { return []byte{v} }

// EncodeIP encodes the u32 IPv4 value in little-endian order.
func EncodeIP(v uint32) []byte {
	b := make([]byte, 4)
	binary.LittleEndian.PutUint32(b, v)
	return b
}

// EncodePort encodes the u16 port value in little-endian order.
func EncodePort(v uint16) []byte {
	b := make([]byte, 2)
	binary.LittleEndian.PutUint16(b, v)
	return b
}

// NormalizeOptions fills defaults for intervals and validates required fields.
func NormalizeOptions(opts Options) (Options, error) {
	if opts.FlagRVA == 0 || opts.IpRVA == 0 || opts.PortRVA == 0 {
		return opts, errors.New("memforce: FlagRVA, IpRVA and PortRVA are required and must be non-zero")
	}
	if opts.FlagRVA > (^uint64(0))-1 || opts.IpRVA > (^uint64(0))-4 || opts.PortRVA > (^uint64(0))-2 {
		return opts, errors.New("memforce: RVA overflows address space")
	}
	if opts.PortValue == 0 {
		return opts, errors.New("memforce: PortValue must be 1..65535")
	}
	if opts.RetryIntervalMs == 0 {
		opts.RetryIntervalMs = 200
	}
	if opts.TimeoutMs == 0 {
		opts.TimeoutMs = 30000
	}
	if opts.RetryIntervalMs < 1 {
		return opts, fmt.Errorf("memforce: RetryIntervalMs must be > 0, got %d", opts.RetryIntervalMs)
	}
	if opts.TimeoutMs < 1 {
		return opts, fmt.Errorf("memforce: TimeoutMs must be > 0, got %d", opts.TimeoutMs)
	}
	return opts, nil
}

// Target abstracts the process memory operations so the retry/timeout state
// machine can be unit-tested without a real process.
type Target interface {
	ModuleBase() (uint64, error)
	Read(addr uint64, size int) ([]byte, error)
	Write(addr uint64, data []byte) error
}

// ForcePrimary opens pid, locates DNF.exe's main module dynamically, and
// writes the configured primary-channel globals. It retries every
// RetryIntervalMs until the client consumes the write (flag cleared while the
// primary ip/port remain set) or TimeoutMs elapses. It never touches the
// launcher's proxy DLL or login-info delivery.
func ForcePrimary(ctx context.Context, pid uint32, opts Options, log EventLogger) (Result, error) {
	if log == nil {
		log = func(string, map[string]any) {}
	}
	opts, err := NormalizeOptions(opts)
	if err != nil {
		log("memforce_failed", map[string]any{"error": err.Error(), "pid": pid})
		return Result{}, err
	}
	t, err := newWinTarget(pid)
	if err != nil {
		log("memforce_failed", map[string]any{"error": err.Error(), "pid": pid, "stage": "open_process"})
		return Result{}, err
	}
	defer func() { _ = t.Close() }()
	res, err := forceWithTarget(ctx, t, opts, log, pid)
	res.PID = pid
	return res, err
}

func forceWithTarget(ctx context.Context, t Target, opts Options, log EventLogger, pid uint32) (Result, error) {
	start := time.Now()
	var res Result
	finishFailed := func(err error, stage string, extra map[string]any) (Result, error) {
		res.ElapsedMs = time.Since(start).Milliseconds()
		fields := map[string]any{
			"pid":         pid,
			"error":       err.Error(),
			"stage":       stage,
			"attempts":    res.Attempts,
			"elapsed_ms":  res.ElapsedMs,
			"applied":     res.Applied,
			"last_flag":   int(res.Last.Flag),
			"last_ip":     res.Last.IP,
			"last_ip_hex": fmt.Sprintf("0x%08x", res.Last.IP),
			"last_port":   int(res.Last.Port),
		}
		for k, v := range extra {
			fields[k] = v
		}
		log("memforce_failed", fields)
		return res, err
	}
	abort := func(reason string, err error, extra map[string]any) (Result, error) {
		res.ElapsedMs = time.Since(start).Milliseconds()
		fields := map[string]any{
			"pid":         pid,
			"reason":      reason,
			"attempts":    res.Attempts,
			"elapsed_ms":  res.ElapsedMs,
			"applied":     res.Applied,
			"last_flag":   int(res.Last.Flag),
			"last_ip":     res.Last.IP,
			"last_ip_hex": fmt.Sprintf("0x%08x", res.Last.IP),
			"last_port":   int(res.Last.Port),
		}
		if err != nil {
			fields["error"] = err.Error()
		}
		for k, v := range extra {
			fields[k] = v
		}
		log("memforce_aborted", fields)
		if err != nil {
			return res, err
		}
		return res, errors.New(reason)
	}

	deadline := start.Add(time.Duration(opts.TimeoutMs) * time.Millisecond)
	interval := time.Duration(opts.RetryIntervalMs) * time.Millisecond

	// Right after CreateProcess the loader may not have finished setting up
	// the module list; CreateToolhelp32Snapshot returns ERROR_BAD_LENGTH (24)
	// for a short window. Retry the module lookup until the overall deadline.
	var base uint64
	moduleAttempts := 0
	for {
		moduleAttempts++
		res.ModuleAttempts = moduleAttempts
		b, merr := t.ModuleBase()
		if merr == nil {
			base = b
			break
		}
		if isProcessGone(merr) {
			return abort("process_exited", merr, map[string]any{"stage": "module_base"})
		}
		if ctxErr := ctx.Err(); ctxErr != nil {
			return abort("context_cancelled", ctxErr, map[string]any{"stage": "module_base"})
		}
		if !time.Now().Before(deadline) {
			return finishFailed(fmt.Errorf("module_base timeout after %dms: %w", opts.TimeoutMs, merr), "module_base", map[string]any{"module_attempts": moduleAttempts})
		}
		if moduleAttempts == 1 || moduleAttempts%5 == 0 {
			log("memforce_module_retry", map[string]any{
				"pid":        pid,
				"attempt":    moduleAttempts,
				"error":      merr.Error(),
				"elapsed_ms": time.Since(start).Milliseconds(),
			})
		}
		wait := interval
		if rem := time.Until(deadline); rem < wait {
			wait = rem
		}
		timer := time.NewTimer(wait)
		select {
		case <-ctx.Done():
			timer.Stop()
			return abort("context_cancelled", ctx.Err(), map[string]any{"stage": "module_base"})
		case <-timer.C:
		}
	}
	res.ModuleAttempts = moduleAttempts
	res.BaseAddress = base
	addrs := ComputeAddresses(base, opts)
	before, err := readValues(t, addrs)
	if err != nil {
		if isProcessGone(err) {
			return abort("process_exited", err, map[string]any{"stage": "read_before"})
		}
		return finishFailed(err, "read_before", nil)
	}
	res.Last = before
	log("memforce_before", map[string]any{
		"pid":          pid,
		"base_address": fmt.Sprintf("0x%X", base),
		"flag_addr":    fmt.Sprintf("0x%X", addrs.Flag),
		"ip_addr":      fmt.Sprintf("0x%X", addrs.IP),
		"port_addr":    fmt.Sprintf("0x%X", addrs.Port),
		"flag":         int(before.Flag),
		"ip":           before.IP,
		"ip_hex":       fmt.Sprintf("0x%08x", before.IP),
		"port":         int(before.Port),
	})

	applied := false
	appliedLogged := false

	for {
		if err := ctx.Err(); err != nil {
			return abort("context_cancelled", err, nil)
		}
		if time.Now().After(deadline) {
			err := fmt.Errorf("memforce timeout after %dms: %d attempts, applied=%v, consumed=false", opts.TimeoutMs, res.Attempts, applied)
			return finishFailed(err, "timeout", nil)
		}

		if !applied {
			curBefore, rerr := readValues(t, addrs)
			if rerr != nil {
				if isProcessGone(rerr) {
					return abort("process_exited", rerr, map[string]any{"stage": "attempt_read_before"})
				}
				return finishFailed(rerr, "attempt_read_before", nil)
			}
			res.Last = curBefore
			werr := writeValues(t, addrs, opts)
			res.Attempts++
			after, raerr := readValues(t, addrs)
			if werr != nil || raerr != nil {
				opErr := werr
				if opErr == nil {
					opErr = raerr
				}
				log("memforce_attempt", map[string]any{
					"pid":           pid,
					"attempt":       res.Attempts,
					"before_flag":   int(curBefore.Flag),
					"before_ip":     curBefore.IP,
					"before_ip_hex": fmt.Sprintf("0x%08x", curBefore.IP),
					"before_port":   int(curBefore.Port),
					"ok":            false,
					"write_error":   errString(werr),
					"read_error":    errString(raerr),
					"elapsed_ms":    time.Since(start).Milliseconds(),
				})
				if isProcessGone(opErr) {
					return abort("process_exited", opErr, map[string]any{"stage": "attempt_after_write"})
				}
				return finishFailed(opErr, "attempt_write", nil)
			}
			res.Last = after
			matched := after.Flag == opts.FlagValue && after.IP == opts.IpValue && after.Port == opts.PortValue
			log("memforce_attempt", map[string]any{
				"pid":           pid,
				"attempt":       res.Attempts,
				"before_flag":   int(curBefore.Flag),
				"before_ip":     curBefore.IP,
				"before_ip_hex": fmt.Sprintf("0x%08x", curBefore.IP),
				"before_port":   int(curBefore.Port),
				"after_flag":    int(after.Flag),
				"after_ip":      after.IP,
				"after_ip_hex":  fmt.Sprintf("0x%08x", after.IP),
				"after_port":    int(after.Port),
				"ok":            matched,
				"elapsed_ms":    time.Since(start).Milliseconds(),
			})
			if matched {
				applied = true
				res.Applied = true
				if !appliedLogged {
					appliedLogged = true
					log("memforce_applied", map[string]any{
						"pid":          pid,
						"attempt":      res.Attempts,
						"base_address": fmt.Sprintf("0x%X", base),
						"after_flag":   int(after.Flag),
						"after_ip":     after.IP,
						"after_ip_hex": fmt.Sprintf("0x%08x", after.IP),
						"after_port":   int(after.Port),
						"elapsed_ms":   time.Since(start).Milliseconds(),
					})
				}
				if !opts.ReadBack {
					// Caller explicitly disabled readback verification; treat the
					// first successful write as complete.
					res.OK = true
					res.ElapsedMs = time.Since(start).Milliseconds()
					log("memforce_done", map[string]any{
						"pid":          pid,
						"attempts":     res.Attempts,
						"elapsed_ms":   res.ElapsedMs,
						"ok":           true,
						"read_back":    false,
						"after_flag":   int(after.Flag),
						"after_ip":     after.IP,
						"after_ip_hex": fmt.Sprintf("0x%08x", after.IP),
						"after_port":   int(after.Port),
					})
					return res, nil
				}
			}
		} else {
			cur, rerr := readValues(t, addrs)
			if rerr != nil {
				if isProcessGone(rerr) {
					return abort("process_exited", rerr, map[string]any{"stage": "monitor"})
				}
				return finishFailed(rerr, "monitor", nil)
			}
			res.Last = cur
			stillApplied := cur.Flag == opts.FlagValue && cur.IP == opts.IpValue && cur.Port == opts.PortValue
			if stillApplied {
				// Keep monitoring without rewriting; the client will clear the
				// flag once its auto-select path consumes the primary target.
			} else if cur.Flag == 0 && cur.IP == opts.IpValue && cur.Port == opts.PortValue {
				res.OK = true
				res.Consumed = true
				res.ElapsedMs = time.Since(start).Milliseconds()
				log("memforce_done", map[string]any{
					"pid":          pid,
					"attempts":     res.Attempts,
					"elapsed_ms":   res.ElapsedMs,
					"ok":           true,
					"consumed":     true,
					"base_address": fmt.Sprintf("0x%X", base),
					"after_flag":   int(cur.Flag),
					"after_ip":     cur.IP,
					"after_ip_hex": fmt.Sprintf("0x%08x", cur.IP),
					"after_port":   int(cur.Port),
				})
				return res, nil
			} else {
				// The client reset our values before using them (for example
				// during startup initialization). Rewrite immediately.
				log("memforce_reset_detected", map[string]any{
					"pid":        pid,
					"attempts":   res.Attempts,
					"flag":       int(cur.Flag),
					"ip":         cur.IP,
					"ip_hex":     fmt.Sprintf("0x%08x", cur.IP),
					"port":       int(cur.Port),
					"elapsed_ms": time.Since(start).Milliseconds(),
				})
				applied = false
				continue
			}
		}

		wait := time.Until(deadline)
		if wait <= 0 {
			continue
		}
		timer := time.NewTimer(minDuration(interval, wait))
		select {
		case <-ctx.Done():
			timer.Stop()
			return abort("context_cancelled", ctx.Err(), nil)
		case <-timer.C:
		}
	}
}

func minDuration(a, b time.Duration) time.Duration {
	if a < b {
		return a
	}
	return b
}

func errString(err error) string {
	if err == nil {
		return ""
	}
	return err.Error()
}

func readValues(t Target, a Addresses) (Values, error) {
	var v Values
	fb, err := t.Read(a.Flag, 1)
	if err != nil {
		return v, err
	}
	if len(fb) != 1 {
		return v, fmt.Errorf("read flag: expected 1 byte, got %d", len(fb))
	}
	v.Flag = fb[0]
	ib, err := t.Read(a.IP, 4)
	if err != nil {
		return v, err
	}
	if len(ib) != 4 {
		return v, fmt.Errorf("read ip: expected 4 bytes, got %d", len(ib))
	}
	v.IP = binary.LittleEndian.Uint32(ib)
	pb, err := t.Read(a.Port, 2)
	if err != nil {
		return v, err
	}
	if len(pb) != 2 {
		return v, fmt.Errorf("read port: expected 2 bytes, got %d", len(pb))
	}
	v.Port = binary.LittleEndian.Uint16(pb)
	return v, nil
}

func writeValues(t Target, a Addresses, opts Options) error {
	if err := t.Write(a.Flag, EncodeFlag(opts.FlagValue)); err != nil {
		return fmt.Errorf("write flag: %w", err)
	}
	if err := t.Write(a.IP, EncodeIP(opts.IpValue)); err != nil {
		return fmt.Errorf("write ip: %w", err)
	}
	if err := t.Write(a.Port, EncodePort(opts.PortValue)); err != nil {
		return fmt.Errorf("write port: %w", err)
	}
	return nil
}

func errnoOf(err error) syscall.Errno {
	var e syscall.Errno
	if errors.As(err, &e) {
		return e
	}
	return 0
}

func isProcessGone(err error) bool {
	e := errnoOf(err)
	return e == errorInvalidHandle || e == errorPartialCopy
}

// ---- Windows implementation ----

var (
	kernel32               = syscall.NewLazyDLL("kernel32.dll")
	procModule32FirstW     = kernel32.NewProc("Module32FirstW")
	procModule32NextW      = kernel32.NewProc("Module32NextW")
	procReadProcessMemory  = kernel32.NewProc("ReadProcessMemory")
	procWriteProcessMemory = kernel32.NewProc("WriteProcessMemory")
	procVirtualProtectEx   = kernel32.NewProc("VirtualProtectEx")
)

type moduleEntry32W struct {
	Size              uint32
	ModuleID          uint32
	ProcessID         uint32
	GlobalUsageCount  uint32
	ProcessUsageCount uint32
	BaseAddr          uintptr
	BaseSize          uint32
	ModuleHandle      uintptr
	ModuleName        [maxModuleName]uint16
	ExePath           [maxModulePath]uint16
}

type winTarget struct {
	handle syscall.Handle
	pid    uint32
}

func newWinTarget(pid uint32) (*winTarget, error) {
	h, err := syscall.OpenProcess(processAccess, false, pid)
	if err != nil {
		return nil, fmt.Errorf("OpenProcess(pid=%d, access=0x%X): %w", pid, processAccess, err)
	}
	return &winTarget{handle: h, pid: pid}, nil
}

func (w *winTarget) Close() error {
	return syscall.CloseHandle(w.handle)
}

func (w *winTarget) ModuleBase() (uint64, error) {
	snap, err := syscall.CreateToolhelp32Snapshot(th32csSnapModule|th32csSnapModule32, w.pid)
	if err != nil {
		return 0, fmt.Errorf("CreateToolhelp32Snapshot(pid=%d): %w", w.pid, err)
	}
	defer syscall.CloseHandle(snap)
	var me moduleEntry32W
	me.Size = uint32(unsafe.Sizeof(me))
	if me.Size != moduleEntrySize {
		return 0, fmt.Errorf("MODULEENTRY32W size mismatch: go sizeof=%d want=%d", me.Size, moduleEntrySize)
	}
	r1, _, callErr := procModule32FirstW.Call(uintptr(snap), uintptr(unsafe.Pointer(&me)))
	runtime.KeepAlive(&me)
	if r1 == 0 {
		return 0, wrapLastErr("Module32FirstW", callErr)
	}
	for {
		name := syscall.UTF16ToString(me.ModuleName[:])
		if strings.EqualFold(name, "DNF.exe") {
			base := uint64(me.BaseAddr)
			if base == 0 {
				return 0, fmt.Errorf("DNF.exe module found in pid %d but BaseAddr is zero", w.pid)
			}
			return base, nil
		}
		me.Size = uint32(unsafe.Sizeof(me))
		r1, _, callErr = procModule32NextW.Call(uintptr(snap), uintptr(unsafe.Pointer(&me)))
		runtime.KeepAlive(&me)
		if r1 == 0 {
			if errnoOf(callErr) == errorNoMoreFiles {
				return 0, fmt.Errorf("DNF.exe module not found in pid %d", w.pid)
			}
			return 0, wrapLastErr("Module32NextW", callErr)
		}
	}
}

func (w *winTarget) Read(addr uint64, size int) ([]byte, error) {
	if size <= 0 {
		return nil, fmt.Errorf("ReadProcessMemory: invalid size %d", size)
	}
	buf := make([]byte, size)
	var n uintptr
	r1, _, callErr := procReadProcessMemory.Call(
		uintptr(w.handle), uintptr(addr), uintptr(unsafe.Pointer(&buf[0])), uintptr(size), uintptr(unsafe.Pointer(&n)),
	)
	runtime.KeepAlive(buf)
	if r1 == 0 {
		return nil, wrapLastErr(fmt.Sprintf("ReadProcessMemory(0x%X,%d)", addr, size), callErr)
	}
	if int(n) != size {
		return nil, fmt.Errorf("ReadProcessMemory(0x%X,%d): short read %d", addr, size, n)
	}
	return buf, nil
}

func (w *winTarget) Write(addr uint64, data []byte) error {
	if len(data) == 0 {
		return errors.New("WriteProcessMemory: empty data")
	}
	var oldProtect uint32
	r1, _, callErr := procVirtualProtectEx.Call(
		uintptr(w.handle), uintptr(addr), uintptr(len(data)), uintptr(pageReadWrite), uintptr(unsafe.Pointer(&oldProtect)),
	)
	runtime.KeepAlive(&oldProtect)
	if r1 == 0 {
		return wrapLastErr(fmt.Sprintf("VirtualProtectEx(0x%X,%d,PAGE_READWRITE)", addr, len(data)), callErr)
	}
	var written uintptr
	r1, _, callErr = procWriteProcessMemory.Call(
		uintptr(w.handle), uintptr(addr), uintptr(unsafe.Pointer(&data[0])), uintptr(len(data)), uintptr(unsafe.Pointer(&written)),
	)
	runtime.KeepAlive(data)
	writeErr := error(nil)
	if r1 == 0 {
		writeErr = wrapLastErr(fmt.Sprintf("WriteProcessMemory(0x%X,%d)", addr, len(data)), callErr)
	} else if int(written) != len(data) {
		writeErr = fmt.Errorf("WriteProcessMemory(0x%X,%d): short write %d", addr, len(data), written)
	}
	// Always try to restore the original protection, even if the write failed.
	var ignored uint32
	r1, _, restoreCallErr := procVirtualProtectEx.Call(
		uintptr(w.handle), uintptr(addr), uintptr(len(data)), uintptr(oldProtect), uintptr(unsafe.Pointer(&ignored)),
	)
	runtime.KeepAlive(&ignored)
	if r1 == 0 && writeErr == nil {
		writeErr = wrapLastErr(fmt.Sprintf("VirtualProtectEx(0x%X, restore 0x%X)", addr, oldProtect), restoreCallErr)
	}
	return writeErr
}

func wrapLastErr(op string, callErr error) error {
	if callErr != nil {
		if e, ok := callErr.(syscall.Errno); ok && e == 0 {
			return fmt.Errorf("%s: failed with last error 0", op)
		}
		return fmt.Errorf("%s: %w", op, callErr)
	}
	return fmt.Errorf("%s: failed", op)
}
