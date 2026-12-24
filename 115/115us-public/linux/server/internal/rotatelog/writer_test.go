package rotatelog

import (
	"os"
	"path/filepath"
	"strings"
	"sync"
	"testing"
	"time"
)

func TestBoundAndOversizedRecord(t *testing.T) {
	path := filepath.Join(t.TempDir(), "events.jsonl")
	w, err := Open(path, 16, 2)
	if err != nil {
		t.Fatal(err)
	}
	for i := 0; i < 100; i++ {
		if _, err = w.Write([]byte("12345678")); err != nil {
			t.Fatal(err)
		}
	}
	if _, err = w.Write([]byte(strings.Repeat("x", 17))); err == nil {
		t.Fatal("oversized record accepted")
	}
	w.Close()
	files, _ := filepath.Glob(path + "*")
	if len(files) != 3 {
		t.Fatalf("files=%v", files)
	}
	for _, p := range files {
		st, _ := os.Stat(p)
		if st.Size() > 16 {
			t.Fatalf("%s: %d", p, st.Size())
		}
	}
}
func TestDayChangeAndRestart(t *testing.T) {
	path := filepath.Join(t.TempDir(), "server.log")
	os.WriteFile(path, []byte("yesterday"), 0600)
	old := time.Date(2026, 1, 1, 15, 59, 0, 0, time.UTC)
	os.Chtimes(path, old, old)
	w, err := Open(path, 100, 2)
	if err != nil {
		t.Fatal(err)
	}
	w.now = func() time.Time { return old.Add(2 * time.Minute) }
	if _, err = w.Write([]byte("today")); err != nil {
		t.Fatal(err)
	}
	w.Close()
	got, _ := os.ReadFile(path)
	_, previousErr := os.Stat(path + ".1")
	if string(got) != "today" || !os.IsNotExist(previousErr) {
		t.Fatalf("active=%q previousErr=%v", got, previousErr)
	}
}
func TestMidnightCleanupWithoutNewWrites(t *testing.T) {
	path := filepath.Join(t.TempDir(), "server.log")
	w, err := Open(path, 16, 3)
	if err != nil {
		t.Fatal(err)
	}
	defer w.Close()
	w.Write([]byte("yesterday"))
	os.WriteFile(path+".1", []byte("older"), 0600)
	old := w.now()
	w.now = func() time.Time { return old.Add(24 * time.Hour) }
	w.mu.Lock()
	err = w.clearYesterday()
	w.mu.Unlock()
	if err != nil {
		t.Fatal(err)
	}
	st, _ := os.Stat(path)
	if st.Size() != 0 {
		t.Fatal("old active log retained")
	}
	if _, err = os.Stat(path + ".1"); !os.IsNotExist(err) {
		t.Fatal("old rotation retained")
	}
	w.Write([]byte("today"))
	got, _ := os.ReadFile(path)
	if string(got) != "today" {
		t.Fatalf("post-clean write: %q", got)
	}
}
func TestConcurrentWrites(t *testing.T) {
	path := filepath.Join(t.TempDir(), "server.log")
	w, err := Open(path, 100, 3)
	if err != nil {
		t.Fatal(err)
	}
	var group sync.WaitGroup
	for i := 0; i < 8; i++ {
		group.Add(1)
		go func() {
			defer group.Done()
			for j := 0; j < 100; j++ {
				if _, err := w.Write([]byte("line\n")); err != nil {
					t.Error(err)
					return
				}
			}
		}()
	}
	group.Wait()
	w.Close()
	files, _ := filepath.Glob(path + "*")
	if len(files) > 4 {
		t.Fatalf("files=%v", files)
	}
	for _, p := range files {
		b, _ := os.ReadFile(p)
		if len(b) > 100 || len(b)%5 != 0 {
			t.Fatalf("broken lines in %s", p)
		}
	}
}
