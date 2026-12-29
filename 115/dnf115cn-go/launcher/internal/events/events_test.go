package events

import (
	"bufio"
	"dnflocal-launcher/internal/testutil"
	"encoding/json"
	"os"
	"path/filepath"
	"testing"
)

func TestOpenAppendAndEmit(t *testing.T) {
	path := filepath.Join(testutil.TempDir(t), "launcher-events.jsonl")
	l, err := Open(path, "run-a")
	if err != nil {
		t.Fatal(err)
	}
	if err := l.Emit("launcher_start", map[string]any{"x": 1}); err != nil {
		t.Fatal(err)
	}
	if err := l.Emit("launcher_end", map[string]any{"exit_code": 0}); err != nil {
		t.Fatal(err)
	}
	if err := l.Close(); err != nil {
		t.Fatal(err)
	}

	l2, err := Open(path, "run-b")
	if err != nil {
		t.Fatal(err)
	}
	if err := l2.Emit("launcher_start", nil); err != nil {
		t.Fatal(err)
	}
	if err := l2.Close(); err != nil {
		t.Fatal(err)
	}

	f, err := os.Open(path)
	if err != nil {
		t.Fatal(err)
	}
	defer f.Close()
	var lines []map[string]any
	sc := bufio.NewScanner(f)
	for sc.Scan() {
		var rec map[string]any
		if err := json.Unmarshal(sc.Bytes(), &rec); err != nil {
			t.Fatalf("invalid JSON line %q: %v", sc.Text(), err)
		}
		lines = append(lines, rec)
	}
	if err := sc.Err(); err != nil {
		t.Fatal(err)
	}
	if len(lines) != 3 {
		t.Fatalf("got %d lines, want 3", len(lines))
	}
	if lines[0]["event"] != "launcher_start" || lines[0]["run_id"] != "run-a" {
		t.Fatalf("line 0 = %#v", lines[0])
	}
	if lines[1]["event"] != "launcher_end" || lines[1]["run_id"] != "run-a" {
		t.Fatalf("line 1 = %#v", lines[1])
	}
	if lines[2]["event"] != "launcher_start" || lines[2]["run_id"] != "run-b" {
		t.Fatalf("line 2 = %#v", lines[2])
	}
	if lines[0]["ts"] == nil {
		t.Fatalf("missing ts in %#v", lines[0])
	}
}
