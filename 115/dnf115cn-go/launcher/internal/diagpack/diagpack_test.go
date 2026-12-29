package diagpack

import (
	"archive/zip"
	"bytes"
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"io"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"dnflocal-launcher/internal/config"
)

func testTempDir(t *testing.T) string {
	t.Helper()
	dir, err := os.MkdirTemp("", "diagpack-test-*")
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

func readZipAll(t *testing.T, path string) map[string][]byte {
	t.Helper()
	zr, err := zip.OpenReader(path)
	if err != nil {
		t.Fatalf("open zip: %v", err)
	}
	defer zr.Close()
	out := map[string][]byte{}
	for _, f := range zr.File {
		rc, err := f.Open()
		if err != nil {
			t.Fatalf("open zip entry %s: %v", f.Name, err)
		}
		data, err := io.ReadAll(rc)
		_ = rc.Close()
		if err != nil {
			t.Fatalf("read zip entry %s: %v", f.Name, err)
		}
		out[f.Name] = data
	}
	return out
}

func TestExportZipContainsSixDesensitizedEntries(t *testing.T) {
	dir := testTempDir(t)
	exePath := filepath.Join(dir, "dnf-launcher-v0.exe")
	if err := os.WriteFile(exePath, []byte("fake-launcher-exe"), 0o644); err != nil {
		t.Fatal(err)
	}
	serverPath := filepath.Join(dir, "server.exe")
	serverBytes := []byte("fake-server-exe")
	if err := os.WriteFile(serverPath, serverBytes, 0o644); err != nil {
		t.Fatal(err)
	}
	serverSum := sha256.Sum256(serverBytes)
	serverSHA := hex.EncodeToString(serverSum[:])

	cfgPath := filepath.Join(dir, "configs", "launcher.json")
	if err := os.MkdirAll(filepath.Dir(cfgPath), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(cfgPath, []byte(`{"schemaVersion":1}`), 0o644); err != nil {
		t.Fatal(err)
	}

	eventsPath := filepath.Join(dir, "launcher-events.jsonl")
	events := strings.Join([]string{
		`{"event":"logininfo_ready","account":"local-stage1","login_account":"local-stage1","account_injected":true,"password":"s3cr3t-pass","token":"tok-abc","nested":{"Secret":"secret-val","Cookie":"cookie-val","authorization":"Bearer cred-abc","safe":"keep-me"},"list":[{"pwd":"pwd-999","accountName":"local-stage1"}]}`,
		`not-json-at-all`,
	}, "\n") + "\n"
	if err := os.WriteFile(eventsPath, []byte(events), 0o644); err != nil {
		t.Fatal(err)
	}

	// Current crash log > 64 KiB (must keep only tail); .old is appended.
	cur := append([]byte("CUR-START-"), bytes.Repeat([]byte("c"), 70000)...)
	cur = append(cur, []byte("CUR-END\n")...)
	if err := os.WriteFile(filepath.Join(dir, "launcher-error.log"), cur, 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(dir, "launcher-error.log.old"), []byte("OLD-CRASH-MARKER\n"), 0o644); err != nil {
		t.Fatal(err)
	}

	cfg := &config.Config{
		SchemaVersion: 1,
		Client: config.ClientConfig{
			Exe:  "DNF.exe",
			Args: []string{"-StartFromLauncher", "-host-ip=127.0.0.1"},
		},
		Server: config.ServerConfig{
			Host:              "127.0.0.1",
			ChannelPort:       39400,
			GamePort:          39401,
			ChannelPortBase:   40629,
			Enabled:           true,
			ExePath:           serverPath,
			ExpectedExeSize:   int64(len(serverBytes)),
			ExpectedExeSHA256: serverSHA,
			Seconds:           900,
			KeepServerOnExit:  false,
		},
		Channel: config.ChannelConfig{
			ServerID:   1,
			ChannelID:  1,
			Name:       "测试频道",
			OnlineType: 3,
			Host:       "127.0.0.1",
			Port:       40629,
		},
		Render: config.RenderConfig{Mode: "d3d11"},
		Logging: config.LoggingConfig{
			EventsPath: eventsPath,
		},
		Account:    config.AccountConfig{Name: "local-stage1", RememberName: true},
		UI:         config.UIConfig{AccountFile: filepath.Join(dir, "configs", "account.json")},
		ConfigPath: cfgPath,
		ConfigDir:  filepath.Dir(cfgPath),
	}
	fixedNow := time.Date(2026, 12, 25, 20, 1, 2, 0, time.Local)
	res, err := Export(Options{
		ExePath:       exePath,
		Version:       "v3",
		RunID:         "run-xyz",
		Config:        cfg,
		UILogLines:    []string{"20:00:01 服务端已就绪", "20:00:02 account_saved account=local-stage1"},
		Accounts:      []string{"local-stage1"},
		ServerState:   "ready",
		ClientRunning: true,
		Now:           func() time.Time { return fixedNow },
	})
	if err != nil {
		t.Fatalf("Export: %v", err)
	}
	if filepath.Base(res.Path) != "诊断包-20261225-200102.zip" {
		t.Fatalf("unexpected zip name: %s", res.Path)
	}
	if filepath.Dir(res.Path) != filepath.Join(dir, "diagnostics") {
		t.Fatalf("unexpected zip dir: %s", res.Path)
	}
	wantEntries := []string{"manifest.json", "config-summary.json", "events-tail.jsonl", "ui-log.txt", "error-log.txt", "system.txt"}
	if len(res.Entries) != len(wantEntries) {
		t.Fatalf("entries=%v", res.Entries)
	}
	files := readZipAll(t, res.Path)
	for _, name := range wantEntries {
		if _, ok := files[name]; !ok {
			t.Fatalf("zip missing %s; got %v", name, keys(files))
		}
	}

	var m manifest
	if err := json.Unmarshal(files["manifest.json"], &m); err != nil {
		t.Fatalf("manifest json: %v", err)
	}
	if m.LauncherVersion != "v3" || m.RunID != "run-xyz" || m.ServerState != "ready" || !m.ClientRunning {
		t.Fatalf("unexpected manifest: %+v", m)
	}
	if m.ExePath != exePath || m.ExeSize != int64(len("fake-launcher-exe")) || m.ExeSHA256 == "" {
		t.Fatalf("bad exe fields: %+v", m)
	}
	if m.ServerExePath != serverPath || m.ServerExeSHA256 != serverSHA || !m.ServerExeVerified {
		t.Fatalf("bad server fields: %+v", m)
	}
	if m.EventsIncluded != 1 || m.EventsSkipped != 1 {
		t.Fatalf("events included=%d skipped=%d, want 1/1", m.EventsIncluded, m.EventsSkipped)
	}
	if m.ConfigSHA256 == "" || m.ConfigPath != cfgPath {
		t.Fatalf("bad config fields: %+v", m)
	}

	var summary map[string]any
	if err := json.Unmarshal(files["config-summary.json"], &summary); err != nil {
		t.Fatalf("config summary json: %v", err)
	}
	acct := summary["account"].(map[string]any)
	if acct["name"] != "l***1" {
		t.Fatalf("account.name should be masked, got %v", acct["name"])
	}
	// Whitelist only: no extra config sections such as loginInfo/primaryForce.
	if _, ok := summary["loginInfo"]; ok {
		t.Fatal("config-summary must stay whitelist-only")
	}

	var ev map[string]any
	if err := json.Unmarshal(bytes.TrimSpace(files["events-tail.jsonl"]), &ev); err != nil {
		t.Fatalf("events-tail json: %v", err)
	}
	if ev["account"] != "l***1" || ev["login_account"] != "l***1" {
		t.Fatalf("account fields not masked: %+v", ev)
	}
	if ev["password"] != "***" || ev["token"] != "***" {
		t.Fatalf("secret fields not masked: %+v", ev)
	}
	nested := ev["nested"].(map[string]any)
	if nested["Secret"] != "***" || nested["Cookie"] != "***" || nested["authorization"] != "***" || nested["safe"] != "keep-me" {
		t.Fatalf("nested redaction wrong: %+v", nested)
	}
	list0 := ev["list"].([]any)[0].(map[string]any)
	if list0["pwd"] != "***" || list0["accountName"] != "l***1" {
		t.Fatalf("array redaction wrong: %+v", list0)
	}
	if ev["account_injected"] != true {
		t.Fatalf("non-sensitive field changed: %+v", ev)
	}

	uiText := string(files["ui-log.txt"])
	if strings.Contains(uiText, "local-stage1") || !strings.Contains(uiText, "account=l***1") {
		t.Fatalf("ui-log account not replaced: %q", uiText)
	}
	errText := string(files["error-log.txt"])
	if strings.Contains(errText, "CUR-START-") || !strings.Contains(errText, "CUR-END") || !strings.Contains(errText, "last 65536 bytes") {
		t.Fatalf("error-log current tail mismatch: %q", errText[:min(len(errText), 200)])
	}
	if !strings.Contains(errText, "OLD-CRASH-MARKER") {
		t.Fatalf("error-log missing .old section: %q", errText)
	}
	sysText := string(files["system.txt"])
	if !strings.Contains(sysText, "launcher_version: v3") || !strings.Contains(sysText, "run_id: run-xyz") || !strings.Contains(sysText, "server_state: ready") || !strings.Contains(sysText, "client_running: 是") {
		t.Fatalf("system.txt unexpected: %q", sysText)
	}

	// No plaintext secret/account may appear anywhere inside the zip.
	forbidden := []string{"local-stage1", "s3cr3t-pass", "tok-abc", "secret-val", "cookie-val", "cred-abc", "pwd-999"}
	for name, data := range files {
		text := string(data)
		for _, f := range forbidden {
			if strings.Contains(text, f) {
				t.Errorf("zip entry %s leaks %q", name, f)
			}
		}
	}
}

func TestExportDuplicateNamesGetSuffix(t *testing.T) {
	dir := testTempDir(t)
	exePath := filepath.Join(dir, "launcher.exe")
	if err := os.WriteFile(exePath, []byte("exe"), 0o644); err != nil {
		t.Fatal(err)
	}
	cfg := &config.Config{
		SchemaVersion: 1,
		Logging:       config.LoggingConfig{EventsPath: filepath.Join(dir, "missing-events.jsonl")},
		Account:       config.AccountConfig{Name: "abcd"},
		ConfigPath:    filepath.Join(dir, "missing-config.json"),
	}
	fixed := time.Date(2026, 12, 25, 20, 1, 2, 0, time.Local)
	opts := Options{ExePath: exePath, Version: "v3", RunID: "r", Config: cfg, Now: func() time.Time { return fixed }}
	r1, err := Export(opts)
	if err != nil {
		t.Fatal(err)
	}
	r2, err := Export(opts)
	if err != nil {
		t.Fatal(err)
	}
	r3, err := Export(opts)
	if err != nil {
		t.Fatal(err)
	}
	if filepath.Base(r1.Path) != "诊断包-20261225-200102.zip" ||
		filepath.Base(r2.Path) != "诊断包-20261225-200102-2.zip" ||
		filepath.Base(r3.Path) != "诊断包-20261225-200102-3.zip" {
		t.Fatalf("suffix names wrong: %s / %s / %s", r1.Path, r2.Path, r3.Path)
	}
	files := readZipAll(t, r1.Path)
	if string(files["error-log.txt"]) != "(none)\n" {
		t.Fatalf("missing error logs should be (none), got %q", files["error-log.txt"])
	}
	if len(files["events-tail.jsonl"]) != 0 {
		t.Fatalf("missing events should produce empty tail, got %q", files["events-tail.jsonl"])
	}
}

func TestMaskAccount(t *testing.T) {
	cases := map[string]string{
		"":             "",
		"a":            "**",
		"ab":           "**",
		"abc":          "a***c",
		"local-stage1": "l***1",
		"测试账号":         "测***号",
	}
	for in, want := range cases {
		if got := MaskAccount(in); got != want {
			t.Errorf("MaskAccount(%q)=%q want %q", in, got, want)
		}
	}
}

func TestRedactSensitiveVariants(t *testing.T) {
	m := map[string]any{
		"Password":      12345,
		"accessToken":   "tok",
		"ClientSecret":  map[string]any{"x": "y"},
		"Authorization": "Bearer x",
		"credentials":   []any{"a"},
		"cookie":        "c",
		"safe":          map[string]any{"account": "ab", "value": 1},
	}
	redactMapInPlace(m)
	for _, k := range []string{"Password", "accessToken", "ClientSecret", "Authorization", "credentials", "cookie"} {
		if m[k] != "***" {
			t.Errorf("%s=%v want ***", k, m[k])
		}
	}
	if m["safe"].(map[string]any)["account"] != "**" || m["safe"].(map[string]any)["value"] != float64(1) && m["safe"].(map[string]any)["value"] != 1 {
		t.Errorf("nested safe map wrong: %+v", m["safe"])
	}
}

func TestEventsTailOneMiBCap(t *testing.T) {
	dir := testTempDir(t)
	path := filepath.Join(dir, "big.jsonl")
	// A single huge JSON line pushes the file over 1 MiB; reading the tail
	// starts mid-line, must drop that partial line, and still keep the final
	// valid record after it.
	huge := `{"event":"huge","pad":"` + strings.Repeat("z", 1100*1024) + "\"}\n"
	last := `{"event":"last","account":"abc"}` + "\n"
	if err := os.WriteFile(path, []byte(huge+last), 0o644); err != nil {
		t.Fatal(err)
	}
	data, inc, skip := buildEventsTail(path)
	if inc != 1 || skip != 0 {
		t.Fatalf("included=%d skipped=%d want 1/0", inc, skip)
	}
	if strings.Contains(string(data), "zzzz") || !strings.Contains(string(data), `"event":"last"`) || !strings.Contains(string(data), `"account":"a***c"`) {
		t.Fatalf("unexpected 1MiB-tail result: %q", data)
	}
}

func TestEventsTailLimitsAndSkipsInvalid(t *testing.T) {
	dir := testTempDir(t)
	path := filepath.Join(dir, "events.jsonl")
	var b strings.Builder
	for i := 0; i < 205; i++ {
		b.WriteString(`{"event":"e","n":`)
		b.WriteString(jsonInt(i))
		b.WriteString("}\n")
	}
	if err := os.WriteFile(path, []byte(b.String()), 0o644); err != nil {
		t.Fatal(err)
	}
	data, inc, skip := buildEventsTail(path)
	if inc != 200 || skip != 0 {
		t.Fatalf("included=%d skipped=%d want 200/0", inc, skip)
	}
	if strings.Contains(string(data), `"n":4}`) || !strings.Contains(string(data), `"n":5}`) || !strings.Contains(string(data), `"n":204}`) {
		t.Fatalf("tail did not keep the last 200 valid lines")
	}

	smallPath := filepath.Join(dir, "small.jsonl")
	small := "{\"event\":\"ok1\"}\nnot-json\n{\"event\":\"ok2\",\"password\":\"p\"}\n"
	if err := os.WriteFile(smallPath, []byte(small), 0o644); err != nil {
		t.Fatal(err)
	}
	smallData, smallInc, smallSkip := buildEventsTail(smallPath)
	if smallInc != 2 || smallSkip != 1 {
		t.Fatalf("small included=%d skipped=%d want 2/1", smallInc, smallSkip)
	}
	if strings.Contains(string(smallData), `"p"`) {
		t.Fatalf("small events tail leaked password: %s", smallData)
	}
}

func jsonInt(i int) string {
	// small local helper to avoid importing strconv just for tests
	if i == 0 {
		return "0"
	}
	var digits []byte
	for i > 0 {
		digits = append([]byte{byte('0' + i%10)}, digits...)
		i /= 10
	}
	return string(digits)
}

func keys(m map[string][]byte) []string {
	out := make([]string, 0, len(m))
	for k := range m {
		out = append(out, k)
	}
	return out
}

func min(a, b int) int {
	if a < b {
		return a
	}
	return b
}
