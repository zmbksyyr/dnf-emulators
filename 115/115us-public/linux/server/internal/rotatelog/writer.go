// Package rotatelog bounds diagnostic files without truncating an open inode.
package rotatelog

import (
	"fmt"
	"io"
	"os"
	"path/filepath"
	"sync"
	"time"
)

// Writer owns one active file plus keep rotated files. Callers must use one
// Writer per path; this is not a cross-process logging transport.
type Writer struct {
	mu    sync.Mutex
	path  string
	limit int64
	keep  int
	file  *os.File
	size  int64
	day   string
	now   func() time.Time
	done  chan struct{}
	stop  sync.Once
}

func Open(path string, limit int64, keep int) (*Writer, error) {
	if limit < 1 || keep < 1 {
		return nil, fmt.Errorf("invalid log bounds")
	}
	if err := os.MkdirAll(filepath.Dir(path), 0700); err != nil {
		return nil, err
	}
	w := &Writer{path: path, limit: limit, keep: keep, now: time.Now, done: make(chan struct{})}
	if err := w.open(); err != nil {
		return nil, err
	}
	go w.midnightCleanup()
	return w, nil
}

// Called under the same mutex as Write, so midnight cannot discard a new-day record.
func (w *Writer) clearYesterday() error {
	if w.day == w.dayKey(w.now()) {
		return nil
	}
	if err := os.Truncate(w.path, 0); err != nil {
		return err
	}
	for i := 1; i <= w.keep; i++ {
		if err := os.Remove(fmt.Sprintf("%s.%d", w.path, i)); err != nil && !os.IsNotExist(err) {
			return err
		}
	}
	w.size = 0
	w.day = w.dayKey(w.now())
	return nil
}
func (w *Writer) midnightCleanup() {
	zone := time.FixedZone("UTC+8", 8*3600)
	for {
		now := time.Now().In(zone)
		next := time.Date(now.Year(), now.Month(), now.Day()+1, 0, 0, 0, 0, zone)
		timer := time.NewTimer(time.Until(next))
		select {
		case <-w.done:
			timer.Stop()
			return
		case <-timer.C:
			w.mu.Lock()
			if w.file != nil {
				_ = w.clearYesterday()
			}
			w.mu.Unlock()
		}
	}
}
func (w *Writer) dayKey(t time.Time) string {
	return t.In(time.FixedZone("UTC+8", 8*3600)).Format("2006-01-02")
}
func (w *Writer) open() error {
	f, err := os.OpenFile(w.path, os.O_CREATE|os.O_WRONLY|os.O_APPEND, 0600)
	if err != nil {
		return err
	}
	st, err := f.Stat()
	if err != nil {
		f.Close()
		return err
	}
	w.file = f
	w.size = st.Size()
	w.day = w.dayKey(st.ModTime())
	return nil
}
func (w *Writer) rotate() error {
	if err := w.file.Close(); err != nil {
		w.file = nil
		return err
	}
	w.file = nil
	if err := os.Remove(fmt.Sprintf("%s.%d", w.path, w.keep)); err != nil && !os.IsNotExist(err) {
		return err
	}
	for i := w.keep - 1; i >= 1; i-- {
		if err := os.Rename(fmt.Sprintf("%s.%d", w.path, i), fmt.Sprintf("%s.%d", w.path, i+1)); err != nil && !os.IsNotExist(err) {
			return err
		}
	}
	if err := os.Rename(w.path, w.path+".1"); err != nil && !os.IsNotExist(err) {
		return err
	}
	if err := w.open(); err != nil {
		return err
	}
	w.day = w.dayKey(w.now())
	return nil
}
func (w *Writer) Write(p []byte) (int, error) {
	w.mu.Lock()
	defer w.mu.Unlock()
	if w.file == nil {
		return 0, os.ErrClosed
	}
	if err := w.clearYesterday(); err != nil {
		return 0, err
	}
	// A single oversized record is rejected, so the configured disk bound also
	// holds for packet dumps or malformed diagnostic input.
	if int64(len(p)) > w.limit {
		return 0, fmt.Errorf("diagnostic record exceeds %d bytes", w.limit)
	}
	if w.size > 0 && w.size+int64(len(p)) > w.limit {
		if err := w.rotate(); err != nil {
			return 0, err
		}
	}
	n, err := w.file.Write(p)
	w.size += int64(n)
	if err == nil && n < len(p) {
		err = io.ErrShortWrite
	}
	return n, err
}
func (w *Writer) Close() error {
	w.stop.Do(func() { close(w.done) })
	w.mu.Lock()
	defer w.mu.Unlock()
	if w.file == nil {
		return nil
	}
	err := w.file.Close()
	w.file = nil
	return err
}
