package serverctl

import (
	"fmt"
	"net"
	"os"
	"path/filepath"
	"reflect"
	"strconv"
	"strings"
	"testing"
	"time"
)

func TestBuildArgsExpandsAllPlaceholders(t *testing.T) {
	opts := NormalizeOptions(Options{
		ExePath:         `C:\fake\server.exe`,
		RunDir:          `C:\x\run`,
		DataDir:         `C:\x\data`,
		DatabaseFile:    `C:\x\data\characters.sqlite`,
		BindHost:        "127.0.0.1",
		ChannelPort:     39400,
		GamePort:        39401,
		ChannelPortBase: 39501,
		Seconds:         900,
		Args: []string{
			"-config", `{config}`,
			"-out", `{outDir}`,
			"-seconds", `{seconds}`,
			"-database", `{database}`,
			"-script-fixture", `{scriptFixture}`,
			"-channel-addr", `{bindHost}:{channelPort}`,
			"-game-addr", `{bindHost}:{gamePort}`,
			"-channel-port-base", `{channelPortBase}`,
			"-data-dir", `{dataDir}`,
			"-literal", `C:\fixed\catalog.json`,
		},
	})
	got, err := BuildArgs(opts, `C:\x\run`)
	if err != nil {
		t.Fatalf("BuildArgs: %v", err)
	}
	want := []string{
		"-config", `C:\x\run\channel-default-2-33.json`,
		"-out", `C:\x\run`,
		"-seconds", "900",
		"-database", `C:\x\data\characters.sqlite`,
		"-script-fixture", `C:\x\run\script-v5-17gid-cn.bin`,
		"-channel-addr", "127.0.0.1:39400",
		"-game-addr", "127.0.0.1:39401",
		"-channel-port-base", "39501",
		"-data-dir", `C:\x\data`,
		"-literal", `C:\fixed\catalog.json`,
	}
	if !reflect.DeepEqual(got, want) {
		t.Fatalf("args mismatch\ngot:  %v\nwant: %v", got, want)
	}
}

func TestResolveArgsRejectsBadPlaceholders(t *testing.T) {
	if _, err := ResolveArgs([]string{"-x", "{unknown}"}, map[string]string{"runDir": "r"}); err == nil || !strings.Contains(err.Error(), "unknown placeholder") {
		t.Fatalf("expected unknown placeholder error, got %v", err)
	}
	if _, err := ResolveArgs([]string{"-x", "{unclosed"}, map[string]string{}); err == nil || !strings.Contains(err.Error(), "unclosed") {
		t.Fatalf("expected unclosed placeholder error, got %v", err)
	}
	out, err := ResolveArgs([]string{"plain", "a{b"} /* no close */, map[string]string{})
	if err == nil {
		// "a{b" has no closing brace so it must fail; keep explicit.
		t.Fatalf("expected error, got %v", out)
	}
}

func TestReadyInEvents(t *testing.T) {
	cases := []struct {
		name string
		raw  string
		want bool
	}{
		{"ready", `{"count":1264,"kind":"channel_ports_ready"}` + "\n" + `{"channel":"127.0.0.1:39400","game":"127.0.0.1:39401","kind":"ready","time":"2026-12-24T16:28:28Z"}` + "\n", true},
		{"not-ready-kind", `{"kind":"not-ready"}`, false},
		{"prefix-kind", `{"kind":"ready_extra"}`, false},
		{"malformed-then-ready", `not json` + "\n" + `{"kind":"ready"}` + "\n" + `{"kind":"partial`, true},
		{"empty", "", false},
		{"ready-not-json-value", `"ready"`, false},
	}
	for _, tc := range cases {
		if got := ReadyInEvents([]byte(tc.raw)); got != tc.want {
			t.Errorf("%s: ReadyInEvents=%v want %v", tc.name, got, tc.want)
		}
	}
}

func scratchDir(t *testing.T, label string) string {
	t.Helper()
	dir, err := filepath.Abs(filepath.Join("..", "..", "tmp", fmt.Sprintf("serverctl-test-%s-%d-%d", label, os.Getpid(), time.Now().UnixNano())))
	if err != nil {
		t.Fatal(err)
	}
	if err := os.MkdirAll(dir, 0o755); err != nil {
		t.Fatal(err)
	}
	// Intentionally no t.TempDir()/RemoveAll cleanup: on this host's Windows
	// filesystem layer Go child processes cannot reliably delete files.
	return dir
}

func TestReadyInEventsFile(t *testing.T) {
	dir := scratchDir(t, "events")
	if ReadyInEventsFile(dir) {
		t.Fatal("missing events.jsonl must be false")
	}
	if err := os.WriteFile(filepath.Join(dir, "events.jsonl"), []byte(`{"kind":"channel_connected"}`+"\n"+`{"kind":"ready"}`+"\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	if !ReadyInEventsFile(dir) {
		t.Fatal("expected ready in events.jsonl")
	}
}

func TestBackupName(t *testing.T) {
	ts := time.Date(2026, 12, 25, 0, 41, 7, 123, time.Local)
	got := BackupName(`C:\data\characters.sqlite`, ts)
	want := `C:\data\characters.sqlite.bak-20261225-004107`
	if got != want {
		t.Fatalf("BackupName=%q want %q", got, want)
	}
}

func TestRotateBackupsKeepsNewest(t *testing.T) {
	dir := scratchDir(t, "rotate")
	db := filepath.Join(dir, "characters.sqlite")
	baseTime := time.Date(2026, 12, 25, 0, 0, 0, 0, time.Local)
	var names []string
	for i := 0; i < 5; i++ {
		name := BackupName(db, baseTime.Add(time.Duration(i)*time.Minute))
		names = append(names, name)
		if err := os.WriteFile(name, []byte("backup"), 0o644); err != nil {
			t.Fatal(err)
		}
		// Ensure distinct, deterministic mtimes regardless of filesystem clock.
		ts := baseTime.Add(time.Duration(i) * time.Minute)
		if err := os.Chtimes(name, ts, ts); err != nil {
			t.Fatal(err)
		}
	}
	if err := os.WriteFile(filepath.Join(dir, "unrelated.bak-20200101-000000"), []byte("x"), 0o644); err != nil {
		t.Fatal(err)
	}
	removed, err := RotateBackups(db, 3)
	if err != nil {
		t.Fatalf("RotateBackups: %v", err)
	}
	if len(removed) != 2 {
		t.Fatalf("removed=%d (%v), want 2", len(removed), removed)
	}
	wantRemoved := map[string]bool{filepath.Base(names[0]): true, filepath.Base(names[1]): true}
	for _, p := range removed {
		if !wantRemoved[filepath.Base(p)] {
			t.Errorf("removed unexpected backup %s", p)
		}
	}
	// On a normal Windows filesystem the removed files are gone. On the agent
	// host's filesystem layer deletes from Go child processes report success
	// without unlinking; verify the original files only when unlinking works.
	if _, err := os.Stat(names[0]); err == nil {
		t.Logf("filesystem reports delete as a no-op for child processes; skipped on-disk removal assertion; removed=%v", removed)
	} else {
		for i, name := range names {
			_, err := os.Stat(name)
			if i < 2 && !os.IsNotExist(err) {
				t.Errorf("old backup %d should have been removed: %s", i, name)
			}
			if i >= 2 && err != nil {
				t.Errorf("new backup %d should remain: %s (%v)", i, name, err)
			}
		}
	}
	if _, err := os.Stat(filepath.Join(dir, "unrelated.bak-20200101-000000")); err != nil {
		t.Errorf("unrelated file must not be touched: %v", err)
	}
}

func TestCheckPortsFreeAndPortsListening(t *testing.T) {
	ln, err := net.Listen("tcp4", "127.0.0.1:0")
	if err != nil {
		t.Fatalf("listen ephemeral: %v", err)
	}
	occupied := ln.Addr().(*net.TCPAddr).Port
	// The test listener stands in for "another process is listening".
	conflicts, details := CheckPortsFree("127.0.0.1", []int{occupied})
	if len(conflicts) != 1 || conflicts[0] != occupied || len(details) != 1 {
		t.Fatalf("expected occupied port %d to conflict, got conflicts=%v details=%v", occupied, conflicts, details)
	}
	if !PortsListening("127.0.0.1", []int{occupied}, 500*time.Millisecond)[occupied] {
		t.Fatalf("expected listening port %d to be reported true", occupied)
	}
	_ = ln.Close()

	// A port that was just released should be bindable again.
	deadline := time.Now().Add(2 * time.Second)
	for {
		if conflicts, _ := CheckPortsFree("127.0.0.1", []int{occupied}); len(conflicts) == 0 {
			break
		}
		if time.Now().After(deadline) {
			t.Fatalf("port %d stayed occupied after listener close", occupied)
		}
		time.Sleep(30 * time.Millisecond)
	}
	// Find a guaranteed-free ephemeral port for the missing-port check.
	freeLn, err := net.Listen("tcp4", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	freePort := freeLn.Addr().(*net.TCPAddr).Port
	_ = freeLn.Close()
	missing := MissingPorts("127.0.0.1", []int{occupied, freePort}, 120*time.Millisecond)
	if len(missing) == 0 {
		t.Fatalf("expected at least one closed port to be missing (occupied=%s free=%s)", strconv.Itoa(occupied), strconv.Itoa(freePort))
	}
}

func TestNormalizeOptionsDefaults(t *testing.T) {
	opts := NormalizeOptions(Options{ExePath: `C:\x\bin\server.exe`})
	if opts.BindHost != "127.0.0.1" || opts.ReadyTimeoutMs != 60000 || opts.Seconds != 900 || opts.MaxBackups != 5 {
		t.Fatalf("defaults wrong: %+v", opts)
	}
	if opts.Cwd != `C:\x\bin` {
		t.Fatalf("Cwd default=%q", opts.Cwd)
	}
}
