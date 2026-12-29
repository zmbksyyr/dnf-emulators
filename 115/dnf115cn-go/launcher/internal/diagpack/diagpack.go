// Package diagpack builds a desensitized diagnostics zip for launcher
// troubleshooting. It reads local files only and never opens a network socket.
package diagpack

import (
	"archive/zip"
	"context"
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"os"
	"os/exec"
	"path/filepath"
	"runtime"
	"strings"
	"time"
	"unicode/utf8"

	"dnflocal-launcher/internal/config"
)

const (
	maxEventsBytes = 1024 * 1024 // last 1 MiB of events log
	maxEventsLines = 200
	maxErrorBytes  = 64 * 1024 // current launcher-error.log tail
	maxUILines     = 200
)

var secretKeyParts = []string{
	"password", "passwd", "pwd", "token", "secret",
	"cookie", "authorization", "credential",
}

var accountKeys = map[string]bool{
	"account":       true,
	"accountname":   true,
	"account_name":  true,
	"login_account": true,
	"saved_account": true,
}

// Options controls a diagnostics export. Every path comes from the caller's
// resolved launcher config or executable location.
type Options struct {
	ExePath       string
	Version       string
	RunID         string
	Config        *config.Config
	UILogLines    []string
	Accounts      []string
	ServerState   string
	ClientRunning bool
	// Now is optional and exists for deterministic tests; nil means time.Now.
	Now func() time.Time
}

// Result describes the written zip.
type Result struct {
	Path    string
	Size    int64
	Entries []string
}

type manifest struct {
	Schema               int    `json:"schema"`
	GeneratedAt          string `json:"generated_at"`
	LauncherVersion      string `json:"launcher_version"`
	ExePath              string `json:"exe_path"`
	ExeSize              int64  `json:"exe_size"`
	ExeSHA256            string `json:"exe_sha256"`
	GoVersion            string `json:"go_version"`
	GOOS                 string `json:"goos"`
	GOARCH               string `json:"goarch"`
	PID                  int    `json:"pid"`
	RunID                string `json:"run_id"`
	ConfigPath           string `json:"config_path"`
	ConfigSHA256         string `json:"config_sha256"`
	ServerExePath        string `json:"server_exe_path"`
	ServerExeSize        int64  `json:"server_exe_size"`
	ServerExeSHA256      string `json:"server_exe_sha256"`
	ServerExpectedSize   int64  `json:"server_expected_size"`
	ServerExpectedSHA256 string `json:"server_expected_sha256"`
	ServerExeVerified    bool   `json:"server_exe_verified"`
	ServerState          string `json:"server_state"`
	ClientRunning        bool   `json:"client_running"`
	EventsIncluded       int    `json:"events_included"`
	EventsSkipped        int    `json:"events_skipped"`
}

type configSummary struct {
	SchemaVersion int `json:"schemaVersion"`
	Client        struct {
		Exe  string   `json:"exe"`
		Args []string `json:"args"`
	} `json:"client"`
	Server struct {
		Host              string `json:"host"`
		ChannelPort       int    `json:"channelPort"`
		GamePort          int    `json:"gamePort"`
		ChannelPortBase   int    `json:"channelPortBase"`
		Enabled           bool   `json:"enabled"`
		ExePath           string `json:"exePath"`
		ExpectedExeSize   int64  `json:"expectedExeSize"`
		ExpectedExeSHA256 string `json:"expectedExeSha256"`
		Seconds           int    `json:"seconds"`
		KeepServerOnExit  bool   `json:"keepServerOnExit"`
	} `json:"server"`
	Channel struct {
		ServerID   int    `json:"serverId"`
		ChannelID  int    `json:"channelId"`
		Name       string `json:"name"`
		OnlineType int    `json:"onlineType"`
		Host       string `json:"host"`
		Port       int    `json:"port"`
	} `json:"channel"`
	Render struct {
		Mode string `json:"mode"`
	} `json:"render"`
	Logging struct {
		EventsPath string `json:"eventsPath"`
	} `json:"logging"`
	Account struct {
		Name         string `json:"name"`
		RememberName bool   `json:"rememberName"`
	} `json:"account"`
	UI struct {
		AccountFile string `json:"accountFile"`
	} `json:"ui"`
}

// Export collects the six diagnostics entries and writes a timestamped zip
// into <exeDir>\diagnostics. It creates -2, -3, ... suffixes on collisions.
func Export(opts Options) (Result, error) {
	if opts.Config == nil {
		return Result{}, errors.New("diagpack: nil config")
	}
	now := time.Now()
	if opts.Now != nil {
		now = opts.Now()
	}
	now = now.In(time.Local)

	exePath := strings.TrimSpace(opts.ExePath)
	if exePath == "" {
		p, err := os.Executable()
		if err != nil {
			return Result{}, fmt.Errorf("diagpack: resolve executable: %w", err)
		}
		exePath = p
	}
	exePath, err := filepath.Abs(exePath)
	if err != nil {
		return Result{}, fmt.Errorf("diagpack: resolve executable path: %w", err)
	}
	exeDir := filepath.Dir(exePath)

	exeSize, exeSHA, err := sha256File(exePath)
	if err != nil {
		return Result{}, fmt.Errorf("diagpack: read exe: %w", err)
	}

	eventsData, included, skipped := buildEventsTail(opts.Config.Logging.EventsPath)
	configData, err := buildConfigSummary(opts.Config)
	if err != nil {
		return Result{}, fmt.Errorf("diagpack: config summary: %w", err)
	}
	uiData := buildUILog(opts, opts.Config)
	errorData := buildErrorLog(exeDir)
	systemData := buildSystem(opts, now, exeDir)

	serverSize, serverSHA := int64(0), ""
	if strings.TrimSpace(opts.Config.Server.ExePath) != "" {
		n, h, err := sha256File(opts.Config.Server.ExePath)
		if err == nil {
			serverSize, serverSHA = n, h
		}
	}
	expectedSHA := strings.ToLower(strings.TrimSpace(opts.Config.Server.ExpectedExeSHA256))
	verified := serverSize > 0 &&
		opts.Config.Server.ExpectedExeSize > 0 &&
		serverSize == opts.Config.Server.ExpectedExeSize &&
		expectedSHA != "" && serverSHA == expectedSHA

	configSHA := ""
	configPath := ""
	if strings.TrimSpace(opts.Config.ConfigPath) != "" {
		configPath, _ = filepath.Abs(opts.Config.ConfigPath)
		if _, h, err := sha256File(configPath); err == nil {
			configSHA = h
		}
	}

	m := manifest{
		Schema:               1,
		GeneratedAt:          now.Format(time.RFC3339),
		LauncherVersion:      opts.Version,
		ExePath:              exePath,
		ExeSize:              exeSize,
		ExeSHA256:            exeSHA,
		GoVersion:            runtime.Version(),
		GOOS:                 runtime.GOOS,
		GOARCH:               runtime.GOARCH,
		PID:                  os.Getpid(),
		RunID:                opts.RunID,
		ConfigPath:           configPath,
		ConfigSHA256:         configSHA,
		ServerExePath:        opts.Config.Server.ExePath,
		ServerExeSize:        serverSize,
		ServerExeSHA256:      serverSHA,
		ServerExpectedSize:   opts.Config.Server.ExpectedExeSize,
		ServerExpectedSHA256: expectedSHA,
		ServerExeVerified:    verified,
		ServerState:          opts.ServerState,
		ClientRunning:        opts.ClientRunning,
		EventsIncluded:       included,
		EventsSkipped:        skipped,
	}
	manifestData, err := json.MarshalIndent(m, "", "  ")
	if err != nil {
		return Result{}, fmt.Errorf("diagpack: marshal manifest: %w", err)
	}
	manifestData = append(manifestData, '\n')

	diagDir := filepath.Join(exeDir, "diagnostics")
	if err := os.MkdirAll(diagDir, 0o755); err != nil {
		return Result{}, fmt.Errorf("diagpack: create diagnostics dir: %w", err)
	}
	outPath, err := uniqueZipPath(diagDir, now)
	if err != nil {
		return Result{}, fmt.Errorf("diagpack: choose zip path: %w", err)
	}

	entries := []struct {
		name string
		data []byte
	}{
		{"manifest.json", manifestData},
		{"config-summary.json", configData},
		{"events-tail.jsonl", eventsData},
		{"ui-log.txt", uiData},
		{"error-log.txt", errorData},
		{"system.txt", systemData},
	}
	names := make([]string, 0, len(entries))
	for _, en := range entries {
		names = append(names, en.name)
	}

	if err := writeZip(outPath, entries); err != nil {
		_ = os.Remove(outPath)
		return Result{}, fmt.Errorf("diagpack: write zip: %w", err)
	}
	st, err := os.Stat(outPath)
	if err != nil {
		return Result{}, fmt.Errorf("diagpack: stat zip: %w", err)
	}
	return Result{Path: outPath, Size: st.Size(), Entries: names}, nil
}

func uniqueZipPath(dir string, now time.Time) (string, error) {
	base := "诊断包-" + now.Format("20060102-150405")
	p := filepath.Join(dir, base+".zip")
	if _, err := os.Stat(p); os.IsNotExist(err) {
		return p, nil
	} else if err != nil {
		return "", err
	}
	for i := 2; i < 10000; i++ {
		p = filepath.Join(dir, fmt.Sprintf("%s-%d.zip", base, i))
		if _, err := os.Stat(p); os.IsNotExist(err) {
			return p, nil
		} else if err != nil {
			return "", err
		}
	}
	return "", errors.New("too many diagnostics files with the same timestamp")
}

func writeZip(path string, entries []struct {
	name string
	data []byte
}) error {
	f, err := os.Create(path)
	if err != nil {
		return err
	}
	zw := zip.NewWriter(f)
	for _, en := range entries {
		w, err := zw.Create(en.name)
		if err != nil {
			_ = zw.Close()
			_ = f.Close()
			return err
		}
		if _, err := w.Write(en.data); err != nil {
			_ = zw.Close()
			_ = f.Close()
			return err
		}
	}
	if err := zw.Close(); err != nil {
		_ = f.Close()
		return err
	}
	return f.Close()
}

func sha256File(path string) (int64, string, error) {
	f, err := os.Open(path)
	if err != nil {
		return 0, "", err
	}
	defer f.Close()
	h := sha256.New()
	n, err := io.Copy(h, f)
	if err != nil {
		return 0, "", err
	}
	return n, hex.EncodeToString(h.Sum(nil)), nil
}

// MaskAccount keeps the first and last character and masks the middle.
// Values of two characters or fewer become "**"; the empty string stays empty.
func MaskAccount(s string) string {
	r := []rune(s)
	if len(r) == 0 {
		return ""
	}
	if len(r) <= 2 {
		return "**"
	}
	return string(r[0]) + "***" + string(r[len(r)-1])
}

func buildConfigSummary(cfg *config.Config) ([]byte, error) {
	var out configSummary
	out.SchemaVersion = cfg.SchemaVersion
	out.Client.Exe = cfg.Client.Exe
	out.Client.Args = append([]string(nil), cfg.Client.Args...)
	if out.Client.Args == nil {
		out.Client.Args = []string{}
	}
	out.Server.Host = cfg.Server.Host
	out.Server.ChannelPort = cfg.Server.ChannelPort
	out.Server.GamePort = cfg.Server.GamePort
	out.Server.ChannelPortBase = cfg.Server.ChannelPortBase
	out.Server.Enabled = cfg.Server.Enabled
	out.Server.ExePath = cfg.Server.ExePath
	out.Server.ExpectedExeSize = cfg.Server.ExpectedExeSize
	out.Server.ExpectedExeSHA256 = cfg.Server.ExpectedExeSHA256
	out.Server.Seconds = cfg.Server.Seconds
	out.Server.KeepServerOnExit = cfg.Server.KeepServerOnExit
	out.Channel.ServerID = cfg.Channel.ServerID
	out.Channel.ChannelID = cfg.Channel.ChannelID
	out.Channel.Name = cfg.Channel.Name
	out.Channel.OnlineType = cfg.Channel.OnlineType
	out.Channel.Host = cfg.Channel.Host
	out.Channel.Port = cfg.Channel.Port
	out.Render.Mode = cfg.Render.Mode
	out.Logging.EventsPath = cfg.Logging.EventsPath
	out.Account.Name = MaskAccount(cfg.Account.Name)
	out.Account.RememberName = cfg.Account.RememberName
	out.UI.AccountFile = cfg.UI.AccountFile
	data, err := json.MarshalIndent(out, "", "  ")
	if err != nil {
		return nil, err
	}
	return append(data, '\n'), nil
}

// buildEventsTail returns the last maxEventsLines parsed JSON objects from the
// tail (up to maxEventsBytes) of the events file, with sensitive fields
// redacted. Unparseable non-empty lines are skipped and counted.
func buildEventsTail(path string) ([]byte, int, int) {
	lines, err := readTailNonEmptyLines(path, maxEventsBytes, maxEventsLines)
	if err != nil || len(lines) == 0 {
		return nil, 0, 0
	}
	included, skipped := 0, 0
	var out strings.Builder
	for _, line := range lines {
		var obj map[string]any
		if err := json.Unmarshal([]byte(line), &obj); err != nil {
			skipped++
			continue
		}
		redactMapInPlace(obj)
		data, err := json.Marshal(obj)
		if err != nil {
			skipped++
			continue
		}
		out.Write(data)
		out.WriteByte('\n')
		included++
	}
	return []byte(out.String()), included, skipped
}

func readTailNonEmptyLines(path string, maxBytes int64, maxLines int) ([]string, error) {
	f, err := os.Open(path)
	if err != nil {
		if os.IsNotExist(err) {
			return nil, nil
		}
		return nil, err
	}
	defer f.Close()
	st, err := f.Stat()
	if err != nil {
		return nil, err
	}
	if st.IsDir() || st.Size() == 0 {
		return nil, nil
	}
	offset := int64(0)
	if maxBytes > 0 && st.Size() > maxBytes {
		offset = st.Size() - maxBytes
	}
	buf := make([]byte, st.Size()-offset)
	if _, err := f.ReadAt(buf, offset); err != nil && err != io.EOF {
		return nil, err
	}
	rawLines := strings.Split(string(buf), "\n")
	if offset > 0 && len(rawLines) > 0 {
		// First line may be a partial record when reading from the tail.
		rawLines = rawLines[1:]
	}
	picked := make([]string, 0, maxLines)
	for i := len(rawLines) - 1; i >= 0 && len(picked) < maxLines; i-- {
		line := strings.TrimSpace(rawLines[i])
		if line == "" {
			continue
		}
		picked = append(picked, line)
	}
	for i, j := 0, len(picked)-1; i < j; i, j = i+1, j-1 {
		picked[i], picked[j] = picked[j], picked[i]
	}
	return picked, nil
}

func isSecretKey(lower string) bool {
	for _, part := range secretKeyParts {
		if strings.Contains(lower, part) {
			return true
		}
	}
	return false
}

func redactMapInPlace(m map[string]any) {
	for k, v := range m {
		lk := strings.ToLower(k)
		if isSecretKey(lk) {
			m[k] = "***"
			continue
		}
		if accountKeys[lk] {
			if s, ok := v.(string); ok {
				m[k] = MaskAccount(s)
			} else {
				m[k] = redactValue(v)
			}
			continue
		}
		m[k] = redactValue(v)
	}
}

func redactValue(v any) any {
	switch x := v.(type) {
	case map[string]any:
		redactMapInPlace(x)
		return x
	case []any:
		for i := range x {
			x[i] = redactValue(x[i])
		}
		return x
	default:
		return v
	}
}

func buildUILog(opts Options, cfg *config.Config) []byte {
	lines := opts.UILogLines
	if len(lines) > maxUILines {
		lines = lines[len(lines)-maxUILines:]
	}
	text := strings.Join(lines, "\n")
	if len(lines) > 0 {
		text += "\n"
	}
	accounts := append([]string(nil), opts.Accounts...)
	if cfg != nil {
		accounts = append(accounts, cfg.Account.Name)
	}
	text = redactKnownAccountsInText(text, accounts)
	return []byte(text)
}

func redactKnownAccountsInText(text string, accounts []string) string {
	seen := map[string]bool{}
	uniq := make([]string, 0, len(accounts))
	for _, a := range accounts {
		a = strings.TrimSpace(a)
		if a == "" || seen[a] {
			continue
		}
		seen[a] = true
		uniq = append(uniq, a)
	}
	// Longest first so a shorter account cannot partially replace a longer one.
	for i := 0; i < len(uniq); i++ {
		for j := i + 1; j < len(uniq); j++ {
			if len(uniq[j]) > len(uniq[i]) {
				uniq[i], uniq[j] = uniq[j], uniq[i]
			}
		}
	}
	for _, a := range uniq {
		text = strings.ReplaceAll(text, a, MaskAccount(a))
	}
	return text
}

func readTail(path string, max int64) ([]byte, bool, bool) {
	f, err := os.Open(path)
	if err != nil {
		return nil, false, false
	}
	defer f.Close()
	st, err := f.Stat()
	if err != nil || st.IsDir() {
		return nil, false, false
	}
	offset := int64(0)
	truncated := false
	if max > 0 && st.Size() > max {
		offset = st.Size() - max
		truncated = true
	}
	data := make([]byte, st.Size()-offset)
	if len(data) == 0 {
		return []byte{}, true, false
	}
	if _, err := f.ReadAt(data, offset); err != nil && err != io.EOF {
		return nil, false, false
	}
	return data, true, truncated
}

func buildErrorLog(exeDir string) []byte {
	curPath := filepath.Join(exeDir, "launcher-error.log")
	oldPath := curPath + ".old"
	cur, curOK, curTrunc := readTail(curPath, maxErrorBytes)
	old, oldOK, _ := readTail(oldPath, 0)
	if !curOK && !oldOK {
		return []byte("(none)\n")
	}
	var b strings.Builder
	if curOK {
		if curTrunc {
			b.WriteString("=== launcher-error.log (last 65536 bytes) ===\n")
		} else {
			b.WriteString("=== launcher-error.log ===\n")
		}
		b.Write(cur)
		if len(cur) > 0 && cur[len(cur)-1] != '\n' {
			b.WriteByte('\n')
		}
	}
	if oldOK {
		b.WriteString("=== launcher-error.log.old ===\n")
		b.Write(old)
		if len(old) > 0 && old[len(old)-1] != '\n' {
			b.WriteByte('\n')
		}
	}
	return []byte(b.String())
}

func buildSystem(opts Options, now time.Time, exeDir string) []byte {
	client := "否"
	if opts.ClientRunning {
		client = "是"
	}
	serverState := opts.ServerState
	if serverState == "" {
		serverState = "unknown"
	}
	var b strings.Builder
	fmt.Fprintf(&b, "generated_local: %s\n", now.Format("2006-01-02 15:04:05 -07:00"))
	fmt.Fprintf(&b, "generated_utc: %s\n", now.UTC().Format(time.RFC3339))
	fmt.Fprintf(&b, "windows: %s\n", windowsVersion())
	fmt.Fprintf(&b, "go: %s %s/%s\n", runtime.Version(), runtime.GOOS, runtime.GOARCH)
	fmt.Fprintf(&b, "launcher_version: %s\n", opts.Version)
	fmt.Fprintf(&b, "run_id: %s\n", opts.RunID)
	fmt.Fprintf(&b, "exe_dir: %s\n", exeDir)
	fmt.Fprintf(&b, "server_state: %s\n", serverState)
	fmt.Fprintf(&b, "client_running: %s\n", client)
	return []byte(b.String())
}

func windowsVersion() string {
	if runtime.GOOS != "windows" {
		return "unknown"
	}
	ctx, cancel := context.WithTimeout(context.Background(), 2*time.Second)
	defer cancel()
	out, err := exec.CommandContext(ctx, "cmd", "/c", "ver").Output()
	if err != nil {
		return "unknown"
	}
	v := strings.TrimSpace(strings.ReplaceAll(string(out), "\r", ""))
	v = strings.Join(strings.Fields(v), " ")
	if v == "" {
		return "unknown"
	}
	return v
}

// truncateMiddleRunes keeps both ends of s and inserts "..." so long paths fit
// the GUI status label while preserving the drive/parent and the .zip name.
func truncateMiddleRunes(s string, max int) string {
	if max <= 0 || utf8.RuneCountInString(s) <= max {
		return s
	}
	r := []rune(s)
	if max <= 3 {
		return string(r[:max])
	}
	keep := max - 3
	head := keep / 2
	tail := keep - head
	return string(r[:head]) + "..." + string(r[len(r)-tail:])
}

func truncateRunes(s string, max int) string {
	if max <= 0 {
		return s
	}
	r := []rune(s)
	if len(r) <= max {
		return s
	}
	if max <= 1 {
		return string(r[:max])
	}
	return string(r[:max-1]) + "…"
}

// ShortPathForStatus is used by the GUI to show the zip path in the status
// label without losing the destination/name ends. Events keep the full path.
func ShortPathForStatus(path string) string {
	return truncateMiddleRunes(path, 48)
}

// ShortTextForStatus bounds a one-line error/status message for the GUI.
func ShortTextForStatus(s string, max int) string {
	return truncateRunes(s, max)
}
