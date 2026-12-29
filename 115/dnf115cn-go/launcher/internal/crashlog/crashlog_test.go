package crashlog

import (
	"bytes"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"
)

func testTempDir(t *testing.T) string {
	t.Helper()
	dir, err := os.MkdirTemp("", "crashlog-test-*")
	if err != nil {
		t.Fatalf("MkdirTemp: %v", err)
	}
	t.Cleanup(func() {
		// Windows may briefly hold freshly written files (indexer/AV); retry
		// cleanup so a transient delete lock does not fail an otherwise
		// passing test.
		for i := 0; i < 10; i++ {
			if err := os.RemoveAll(dir); err == nil || os.IsNotExist(err) {
				return
			}
			time.Sleep(50 * time.Millisecond)
		}
	})
	return dir
}

func TestFormatHeader(t *testing.T) {
	loc := time.FixedZone("CST", 8*3600)
	got := FormatHeader(time.Date(2026, 12, 25, 20, 1, 2, 0, loc), "v3", "run-42", "boom")
	wantPrefix := "[2026-12-25 20:01:02 +08:00] launcher=v3 run_id=run-42 panic: boom\n"
	if got != wantPrefix {
		t.Fatalf("header mismatch:\n got %q\nwant %q", got, wantPrefix)
	}
	if got := FormatHeader(time.Date(2026, 12, 25, 20, 1, 2, 0, loc), "v3", "", "x"); !strings.Contains(got, "run_id=- ") {
		t.Fatalf("empty run id should become '-': %q", got)
	}
}

func TestCaptureWritesVersionRunIDPanicAndStack(t *testing.T) {
	oldNow := nowFunc
	defer func() { nowFunc = oldNow }()
	nowFunc = func() time.Time { return time.Date(2026, 12, 25, 20, 1, 2, 0, time.FixedZone("CST", 8*3600)) }

	path := filepath.Join(testTempDir(t), "launcher-error.log")
	stack := []byte("goroutine 7 [running]:\nmain.main.func1()\n\tmain.go:10\n")
	if err := Capture(path, "v3", "run-123", "test panic", stack); err != nil {
		t.Fatalf("Capture: %v", err)
	}
	raw, err := os.ReadFile(path)
	if err != nil {
		t.Fatal(err)
	}
	text := string(raw)
	for _, want := range []string{
		"[2026-12-25 20:01:02 +08:00] launcher=v3 run_id=run-123 panic: test panic\n",
		"goroutine 7 [running]:",
		"main.main.func1()",
	} {
		if !strings.Contains(text, want) {
			t.Fatalf("missing %q in %q", want, text)
		}
	}
	if !strings.HasSuffix(text, "\n") {
		t.Fatal("crash log should end with newline")
	}
}

func TestCaptureAppendsBelowThreshold(t *testing.T) {
	path := filepath.Join(testTempDir(t), "launcher-error.log")
	if err := Capture(path, "v3", "r1", "first", []byte("stack-one\n")); err != nil {
		t.Fatal(err)
	}
	if err := Capture(path, "v3", "r2", "second", []byte("stack-two\n")); err != nil {
		t.Fatal(err)
	}
	raw, _ := os.ReadFile(path)
	text := string(raw)
	if !strings.Contains(text, "panic: first") || !strings.Contains(text, "panic: second") {
		t.Fatalf("expected both records appended, got %q", text)
	}
	if _, err := os.Stat(path + ".old"); !os.IsNotExist(err) {
		t.Fatalf("unexpected .old below threshold: %v", err)
	}
}

func TestCaptureRotatesAtRealThreshold(t *testing.T) {
	dir := testTempDir(t)
	path := filepath.Join(dir, "launcher-error.log")
	// Put the file just 10 bytes short of the real 512 KiB threshold; the
	// next small record must rotate it to .old and create a fresh file.
	oldContent := bytes.Repeat([]byte("x"), int(MaxSize)-10)
	if err := os.WriteFile(path, oldContent, 0o644); err != nil {
		t.Fatal(err)
	}
	stack := []byte("goroutine 1 [running]:\nstack-after-rotate\n")
	if err := Capture(path, "v3", "r2", "second", stack); err != nil {
		t.Fatal(err)
	}
	oldRaw, err := os.ReadFile(path + ".old")
	if err != nil {
		t.Fatalf("read .old: %v", err)
	}
	if len(oldRaw) != len(oldContent) || !bytes.Equal(oldRaw[:16], oldContent[:16]) {
		t.Fatalf(".old should contain the previous file (got %d bytes, want %d)", len(oldRaw), len(oldContent))
	}
	curRaw, err := os.ReadFile(path)
	if err != nil {
		t.Fatal(err)
	}
	text := string(curRaw)
	if strings.Contains(text, "xxxx") {
		t.Fatal("fresh file after rotation must contain only the new record")
	}
	if !strings.Contains(text, "panic: second") || !strings.Contains(text, "stack-after-rotate") {
		t.Fatalf("fresh file missing new record: %q", text)
	}
}

func TestCaptureRotationOverwritesOld(t *testing.T) {
	dir := testTempDir(t)
	path := filepath.Join(dir, "launcher-error.log")
	if err := os.WriteFile(path+".old", []byte("stale-old\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	oldContent := bytes.Repeat([]byte("y"), int(MaxSize)-5)
	if err := os.WriteFile(path, oldContent, 0o644); err != nil {
		t.Fatal(err)
	}
	if err := Capture(path, "v3", "r3", "third", []byte("new-stack\n")); err != nil {
		t.Fatal(err)
	}
	oldRaw, err := os.ReadFile(path + ".old")
	if err != nil {
		t.Fatal(err)
	}
	if strings.Contains(string(oldRaw), "stale-old") || len(oldRaw) != len(oldContent) {
		t.Fatalf(".old was not overwritten by the previous current log (size=%d want %d)", len(oldRaw), len(oldContent))
	}
	curRaw, _ := os.ReadFile(path)
	if !strings.Contains(string(curRaw), "panic: third") {
		t.Fatalf("new current log missing record: %q", curRaw)
	}
}

func TestCaptureOversizedRecordWrittenOnce(t *testing.T) {
	dir := testTempDir(t)
	path := filepath.Join(dir, "launcher-error.log")
	bigStack := bytes.Repeat([]byte("B"), int(MaxSize)+123)
	if err := Capture(path, "v3", "r-big", "oversized", bigStack); err != nil {
		t.Fatal(err)
	}
	st, err := os.Stat(path)
	if err != nil {
		t.Fatal(err)
	}
	if st.Size() <= MaxSize {
		t.Fatalf("expected oversized record to be written as-is, size=%d", st.Size())
	}
	if _, err := os.Stat(path + ".old"); !os.IsNotExist(err) {
		t.Fatalf("oversized first record should not rotate: %v", err)
	}
}

func TestCaptureUnwritablePathReturnsError(t *testing.T) {
	dir := testTempDir(t)
	blocker := filepath.Join(dir, "not-a-dir")
	if err := os.WriteFile(blocker, []byte("x"), 0o644); err != nil {
		t.Fatal(err)
	}
	path := filepath.Join(blocker, "launcher-error.log")
	if err := Capture(path, "v3", "r", "x", []byte("stack\n")); err == nil {
		t.Fatal("expected error for unwritable path")
	}
}

func TestRecoverWritesLogAndCallsExtra(t *testing.T) {
	path := filepath.Join(testTempDir(t), "launcher-error.log")
	var gotErr error
	called := false
	func() {
		defer Recover(path, "v3", "run-9", "test", func(err error) {
			called = true
			gotErr = err
		})
		panic("recover me")
	}()
	if !called || gotErr != nil {
		t.Fatalf("extra called=%v err=%v", called, gotErr)
	}
	raw, err := os.ReadFile(path)
	if err != nil {
		t.Fatal(err)
	}
	text := string(raw)
	if !strings.Contains(text, "launcher=v3") || !strings.Contains(text, "run_id=run-9") || !strings.Contains(text, "panic: recover me") || !strings.Contains(text, "goroutine ") {
		t.Fatalf("unexpected recovered log: %q", text)
	}
}
