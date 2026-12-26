package memforce

import (
	"context"
	"encoding/binary"
	"errors"
	"strings"
	"sync"
	"syscall"
	"testing"
	"time"
)

func testOptions() Options {
	return Options{
		FlagRVA:         0x1062dc35,
		FlagValue:       1,
		IpRVA:           0x1062dd20,
		IpValue:         0x0100007f,
		PortRVA:         0x1062dd24,
		PortValue:       40629,
		RetryIntervalMs: 5,
		TimeoutMs:       200,
		ReadBack:        true,
	}
}

func TestComputeAddressesAndEncoding(t *testing.T) {
	opts := testOptions()
	const base = uint64(0x140000000)
	addrs := ComputeAddresses(base, opts)
	if addrs.Flag != 0x15062dc35 || addrs.IP != 0x15062dd20 || addrs.Port != 0x15062dd24 {
		t.Fatalf("unexpected addresses: %+v", addrs)
	}
	if got := EncodeFlag(1); len(got) != 1 || got[0] != 1 {
		t.Fatalf("EncodeFlag(1)=%v", got)
	}
	if got := EncodeIP(0x0100007f); len(got) != 4 || got[0] != 0x7f || got[1] != 0 || got[2] != 0 || got[3] != 0x01 {
		t.Fatalf("EncodeIP(0x0100007f)=%v", got)
	}
	if got := EncodePort(40629); len(got) != 2 || got[0] != 0xb5 || got[1] != 0x9e {
		t.Fatalf("EncodePort(40629)=%v (want b5 9e)", got)
	}
	if binary.LittleEndian.Uint32(EncodeIP(0x0100007f)) != 0x0100007f {
		t.Fatal("IP round trip mismatch")
	}
	if binary.LittleEndian.Uint16(EncodePort(40629)) != 40629 {
		t.Fatal("port round trip mismatch")
	}
}

func TestNormalizeOptions(t *testing.T) {
	opts := testOptions()
	opts.RetryIntervalMs = 0
	opts.TimeoutMs = 0
	got, err := NormalizeOptions(opts)
	if err != nil {
		t.Fatalf("NormalizeOptions: %v", err)
	}
	if got.RetryIntervalMs != 200 || got.TimeoutMs != 30000 {
		t.Fatalf("defaults not applied: %+v", got)
	}
	bad := testOptions()
	bad.FlagRVA = 0
	if _, err := NormalizeOptions(bad); err == nil {
		t.Fatal("expected error for zero FlagRVA")
	}
	bad = testOptions()
	bad.PortValue = 0
	if _, err := NormalizeOptions(bad); err == nil {
		t.Fatal("expected error for zero PortValue")
	}
}

type eventRecord struct {
	event  string
	fields map[string]any
}

func newRecorder() (EventLogger, *[]eventRecord) {
	var recs []eventRecord
	return func(event string, fields map[string]any) {
		recs = append(recs, eventRecord{event: event, fields: fields})
	}, &recs
}

func findEvent(recs []eventRecord, name string) *eventRecord {
	for i := range recs {
		if recs[i].event == name {
			return &recs[i]
		}
	}
	return nil
}

// fakeTarget models the three globals and the two client behaviors we need to
// survive: a startup reset (values zeroed after an early write) and a
// successful auto-select (flag cleared while ip/port stay set).
type fakeTarget struct {
	mu                    sync.Mutex
	base                  uint64
	addrFlag              uint64
	addrIP                uint64
	addrPort              uint64
	flag                  uint8
	ip                    uint32
	port                  uint16
	writes                int
	flagReadsSinceWrite   int
	moduleFailures        int
	moduleCalls           int
	resetOnMonitor        bool
	resetDone             bool
	consumeAfterFlagReads int // 0 = never consume
	exitOnReadAfterWrite  bool
	exitErr               error
}

func newFakeTarget(opts Options) *fakeTarget {
	const base = uint64(0x140000000)
	addrs := ComputeAddresses(base, opts)
	return &fakeTarget{base: base, addrFlag: addrs.Flag, addrIP: addrs.IP, addrPort: addrs.Port}
}

func (f *fakeTarget) ModuleBase() (uint64, error) {
	f.mu.Lock()
	defer f.mu.Unlock()
	f.moduleCalls++
	if f.moduleFailures > 0 {
		f.moduleFailures--
		return 0, syscall.Errno(24) // ERROR_BAD_LENGTH while loader is still initializing
	}
	return f.base, nil
}

func (f *fakeTarget) Read(addr uint64, size int) ([]byte, error) {
	f.mu.Lock()
	defer f.mu.Unlock()
	if f.exitOnReadAfterWrite && f.writes > 0 {
		return nil, f.exitErr
	}
	switch addr {
	case f.addrFlag:
		if size != 1 {
			return nil, errors.New("bad flag size")
		}
		if f.writes > 0 {
			f.flagReadsSinceWrite++
			if f.resetOnMonitor && !f.resetDone && f.flagReadsSinceWrite >= 2 {
				f.flag, f.ip, f.port = 0, 0, 0
				f.resetDone = true
			} else if f.consumeAfterFlagReads > 0 && f.flagReadsSinceWrite >= f.consumeAfterFlagReads {
				f.flag = 0 // client consumed the primary target and cleared the flag
			}
		}
		return EncodeFlag(f.flag), nil
	case f.addrIP:
		return EncodeIP(f.ip), nil
	case f.addrPort:
		return EncodePort(f.port), nil
	default:
		return nil, errors.New("unexpected read address")
	}
}

func (f *fakeTarget) Write(addr uint64, data []byte) error {
	f.mu.Lock()
	defer f.mu.Unlock()
	switch addr {
	case f.addrFlag:
		f.flag = data[0]
	case f.addrIP:
		f.ip = binary.LittleEndian.Uint32(data)
	case f.addrPort:
		f.port = binary.LittleEndian.Uint16(data)
	default:
		return errors.New("unexpected write address")
	}
	f.writes++
	f.flagReadsSinceWrite = 0
	return nil
}

func TestForcePrimaryAppliedAndConsumed(t *testing.T) {
	opts := testOptions()
	ft := newFakeTarget(opts)
	ft.consumeAfterFlagReads = 2 // after-write read = 1, first monitor read = 2 -> consumed
	log, recs := newRecorder()
	res, err := forceWithTarget(context.Background(), ft, opts, log, 4242)
	if err != nil {
		t.Fatalf("forceWithTarget: %v", err)
	}
	if !res.OK || !res.Applied || !res.Consumed || res.Attempts != 1 {
		t.Fatalf("unexpected result: %+v", res)
	}
	if res.BaseAddress != 0x140000000 {
		t.Fatalf("base=%X", res.BaseAddress)
	}
	before := findEvent(*recs, "memforce_before")
	if before == nil {
		t.Fatal("missing memforce_before")
	}
	if before.fields["flag"].(int) != 0 || before.fields["port"].(int) != 0 {
		t.Fatalf("unexpected before fields: %v", before.fields)
	}
	applied := findEvent(*recs, "memforce_applied")
	if applied == nil {
		t.Fatal("missing memforce_applied")
	}
	if applied.fields["after_flag"].(int) != 1 || applied.fields["after_ip"].(uint32) != 0x0100007f || applied.fields["after_port"].(int) != 40629 {
		t.Fatalf("unexpected applied fields: %v", applied.fields)
	}
	done := findEvent(*recs, "memforce_done")
	if done == nil {
		t.Fatal("missing memforce_done")
	}
	if done.fields["ok"] != true || done.fields["attempts"].(int) != 1 {
		t.Fatalf("unexpected done fields: %v", done.fields)
	}
	if done.fields["after_flag"].(int) != 0 || done.fields["after_ip"].(uint32) != 0x0100007f || done.fields["after_port"].(int) != 40629 {
		t.Fatalf("unexpected consumed after values: %v", done.fields)
	}
	if ft.writes != 3 { // flag + ip + port once
		t.Fatalf("writes=%d, want 3", ft.writes)
	}
}

func TestForcePrimaryModuleBaseTransientRetry(t *testing.T) {
	opts := testOptions()
	opts.RetryIntervalMs = 5
	opts.TimeoutMs = 500
	ft := newFakeTarget(opts)
	ft.moduleFailures = 3
	ft.consumeAfterFlagReads = 2
	log, recs := newRecorder()
	res, err := forceWithTarget(context.Background(), ft, opts, log, 4247)
	if err != nil {
		t.Fatalf("forceWithTarget after transient module errors: %v", err)
	}
	if !res.OK || res.ModuleAttempts != 4 || ft.moduleCalls != 4 {
		t.Fatalf("unexpected retry accounting: res=%+v calls=%d", res, ft.moduleCalls)
	}
	if findEvent(*recs, "memforce_module_retry") == nil {
		t.Fatal("missing memforce_module_retry event")
	}
}

func TestForcePrimaryModuleBaseTimeout(t *testing.T) {
	opts := testOptions()
	opts.RetryIntervalMs = 5
	opts.TimeoutMs = 25
	ft := newFakeTarget(opts)
	ft.moduleFailures = 1000
	log, recs := newRecorder()
	res, err := forceWithTarget(context.Background(), ft, opts, log, 4248)
	if err == nil || !strings.Contains(err.Error(), "module_base") {
		t.Fatalf("expected module_base failure, got %v", err)
	}
	if res.OK || res.ModuleAttempts < 2 {
		t.Fatalf("unexpected result: %+v", res)
	}
	failed := findEvent(*recs, "memforce_failed")
	if failed == nil || failed.fields["stage"] != "module_base" {
		t.Fatalf("unexpected failed event: %v", failed)
	}
}

func TestForcePrimaryResetThenReapplied(t *testing.T) {
	opts := testOptions()
	opts.TimeoutMs = 500
	ft := newFakeTarget(opts)
	ft.resetOnMonitor = true
	ft.consumeAfterFlagReads = 3 // after rewrite: after-read=1, monitor1=2, monitor2=3 -> consumed
	log, recs := newRecorder()
	res, err := forceWithTarget(context.Background(), ft, opts, log, 4243)
	if err != nil {
		t.Fatalf("forceWithTarget: %v", err)
	}
	if !res.OK || !res.Consumed || res.Attempts != 2 {
		t.Fatalf("expected 2 attempts after startup reset, got %+v", res)
	}
	if findEvent(*recs, "memforce_reset_detected") == nil {
		t.Fatal("missing memforce_reset_detected")
	}
	done := findEvent(*recs, "memforce_done")
	if done == nil || done.fields["attempts"].(int) != 2 {
		t.Fatalf("unexpected done: %v", done)
	}
}

func TestForcePrimaryTimeout(t *testing.T) {
	opts := testOptions()
	opts.RetryIntervalMs = 5
	opts.TimeoutMs = 30
	ft := newFakeTarget(opts)
	// consumeAfterFlagReads stays 0: values stay applied but client never consumes.
	log, recs := newRecorder()
	start := time.Now()
	res, err := forceWithTarget(context.Background(), ft, opts, log, 4244)
	if err == nil || !strings.Contains(err.Error(), "timeout") {
		t.Fatalf("expected timeout error, got %v", err)
	}
	if res.OK || !res.Applied {
		t.Fatalf("unexpected result: %+v", res)
	}
	if time.Since(start) > time.Second {
		t.Fatalf("timeout took too long: %v", time.Since(start))
	}
	failed := findEvent(*recs, "memforce_failed")
	if failed == nil {
		t.Fatal("missing memforce_failed")
	}
	if !strings.Contains(failed.fields["error"].(string), "timeout") {
		t.Fatalf("unexpected failure error: %v", failed.fields["error"])
	}
	if failed.fields["attempts"].(int) != 1 {
		t.Fatalf("attempts=%v", failed.fields["attempts"])
	}
}

func TestForcePrimaryProcessExited(t *testing.T) {
	opts := testOptions()
	opts.TimeoutMs = 2000
	ft := newFakeTarget(opts)
	ft.exitOnReadAfterWrite = true
	ft.exitErr = syscall.Errno(6) // ERROR_INVALID_HANDLE
	log, recs := newRecorder()
	start := time.Now()
	res, err := forceWithTarget(context.Background(), ft, opts, log, 4245)
	if err == nil || !errors.Is(err, syscall.Errno(6)) {
		t.Fatalf("expected ERROR_INVALID_HANDLE, got %v", err)
	}
	if res.OK {
		t.Fatalf("unexpected OK result: %+v", res)
	}
	if time.Since(start) > time.Second {
		t.Fatalf("process-exit abort took too long: %v", time.Since(start))
	}
	aborted := findEvent(*recs, "memforce_aborted")
	if aborted == nil {
		t.Fatal("missing memforce_aborted")
	}
	if aborted.fields["reason"] != "process_exited" {
		t.Fatalf("unexpected abort reason: %v", aborted.fields["reason"])
	}
}

func TestForcePrimaryContextCancelled(t *testing.T) {
	opts := testOptions()
	opts.RetryIntervalMs = 5
	opts.TimeoutMs = 2000
	ft := newFakeTarget(opts)
	ft.consumeAfterFlagReads = 0 // never consumes, so we stay in the monitor loop
	log, recs := newRecorder()
	ctx, cancel := context.WithCancel(context.Background())
	go func() {
		time.Sleep(20 * time.Millisecond)
		cancel()
	}()
	res, err := forceWithTarget(ctx, ft, opts, log, 4246)
	if !errors.Is(err, context.Canceled) {
		t.Fatalf("expected context.Canceled, got %v", err)
	}
	if res.OK {
		t.Fatalf("unexpected OK result: %+v", res)
	}
	aborted := findEvent(*recs, "memforce_aborted")
	if aborted == nil || aborted.fields["reason"] != "context_cancelled" {
		t.Fatalf("unexpected abort event: %v", aborted)
	}
}
