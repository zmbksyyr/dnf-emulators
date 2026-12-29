// Package crashlog writes unhandled launcher panics to a size-rotated file
// next to the executable. It uses only the Go standard library and never
// panics itself.
package crashlog

import (
	"fmt"
	"os"
	"runtime/debug"
	"strings"
	"time"
)

// MaxSize is the rotation threshold for launcher-error.log (512 KiB).
const MaxSize int64 = 512 * 1024

// nowFunc is replaceable in tests; production uses time.Now.
var nowFunc = time.Now

// FormatHeader builds the required first line of a crash record.
func FormatHeader(now time.Time, version, runID string, recovered any) string {
	runID = strings.TrimSpace(runID)
	if runID == "" {
		runID = "-"
	}
	stamp := now.In(time.Local).Format("2006-01-02 15:04:05 -07:00")
	return fmt.Sprintf("[%s] launcher=%s run_id=%s panic: %v\n", stamp, version, runID, recovered)
}

// Capture appends a panic record to path. The record contains the formatted
// header followed by the raw stack text (and a trailing newline). If appending
// would exceed MaxSize, the existing file is renamed to path+".old" and a new
// file is started with only the new record. A single record larger than
// MaxSize is written as-is without further rotation.
func Capture(path, version, runID string, recovered any, stack []byte) error {
	if strings.TrimSpace(path) == "" {
		return fmt.Errorf("crash log path is empty")
	}
	var content []byte
	content = append(content, FormatHeader(nowFunc(), version, runID, recovered)...)
	content = append(content, stack...)
	if len(content) == 0 || content[len(content)-1] != '\n' {
		content = append(content, '\n')
	}

	exists := false
	var currentSize int64
	if st, err := os.Stat(path); err == nil {
		if st.IsDir() {
			return fmt.Errorf("crash log path is a directory: %s", path)
		}
		exists = true
		currentSize = st.Size()
	} else if !os.IsNotExist(err) {
		return fmt.Errorf("stat crash log %s: %w", path, err)
	}

	if exists && currentSize+int64(len(content)) > MaxSize {
		if err := os.Rename(path, path+".old"); err != nil {
			return fmt.Errorf("rotate crash log %s: %w", path, err)
		}
	}

	f, err := os.OpenFile(path, os.O_CREATE|os.O_APPEND|os.O_WRONLY, 0o644)
	if err != nil {
		return fmt.Errorf("open crash log %s: %w", path, err)
	}
	defer f.Close()
	if _, err := f.Write(content); err != nil {
		return fmt.Errorf("write crash log %s: %w", path, err)
	}
	if err := f.Sync(); err != nil {
		return fmt.Errorf("sync crash log %s: %w", path, err)
	}
	return nil
}

// Recover is intended for use as a deferred function in a goroutine (or any
// function). It recovers a panic, writes it through Capture with
// debug.Stack(), and invokes extra with the Capture error (nil on success).
// where is accepted for call-site clarity and is reported by the caller's
// extra callback/event.
func Recover(path, version, runID, where string, extra func(error)) {
	r := recover()
	if r == nil {
		return
	}
	_ = where
	err := Capture(path, version, runID, r, debug.Stack())
	if extra != nil {
		extra(err)
	}
}
