package serverctl

import (
	"bufio"
	"context"
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net"
	"os"
	"os/exec"
	"path/filepath"
	"sort"
	"strconv"
	"strings"
	"sync"
	"syscall"
	"time"

	"dnflocal-launcher/internal/config"
)

const (
	createNoWindow = 0x08000000
	pollInterval   = 150 * time.Millisecond
)

// Options is the fully resolved server one-click configuration. Every path,
// argument and value comes from launcher.json (server section).
type Options struct {
	Enabled             bool
	ExePath             string
	ExpectedExeSize     int64
	ExpectedExeSHA256   string
	Cwd                 string
	Args                []string
	RunDir              string
	DataDir             string
	DatabaseFile        string
	SeedDatabaseFrom    string
	ChannelConfigSource string
	ScriptFixtureSource string
	BindHost            string
	ChannelPort         int
	GamePort            int
	DefaultChannelPort  int
	ChannelPortBase     int
	Seconds             int
	ReadyTimeoutMs      int
	KeepServerOnExit    bool
	MaxBackups          int
}

// OptionsFromConfig converts the config.Server block into serverctl options.
func OptionsFromConfig(cfg *config.Config) Options {
	s := cfg.Server
	return Options{
		Enabled:             s.Enabled,
		ExePath:             s.ExePath,
		ExpectedExeSize:     s.ExpectedExeSize,
		ExpectedExeSHA256:   s.ExpectedExeSHA256,
		Cwd:                 s.Cwd,
		Args:                append([]string(nil), s.Args...),
		RunDir:              s.RunDir,
		DataDir:             s.DataDir,
		DatabaseFile:        s.DatabaseFile,
		SeedDatabaseFrom:    s.SeedDatabaseFrom,
		ChannelConfigSource: s.ChannelConfigSource,
		ScriptFixtureSource: s.ScriptFixtureSource,
		BindHost:            s.Host,
		ChannelPort:         s.ChannelPort,
		GamePort:            s.GamePort,
		DefaultChannelPort:  cfg.Channel.Port,
		ChannelPortBase:     s.ChannelPortBase,
		Seconds:             s.Seconds,
		ReadyTimeoutMs:      s.ReadyTimeoutMs,
		KeepServerOnExit:    s.KeepServerOnExit,
		MaxBackups:          s.MaxBackups,
	}
}

// Normalize fills safe defaults for optional values.
func NormalizeOptions(opts Options) Options {
	if strings.TrimSpace(opts.BindHost) == "" {
		opts.BindHost = "127.0.0.1"
	}
	if opts.ReadyTimeoutMs == 0 {
		opts.ReadyTimeoutMs = 60000
	}
	if opts.Seconds == 0 {
		opts.Seconds = 900
	}
	if opts.MaxBackups == 0 {
		opts.MaxBackups = 5
	}
	if strings.TrimSpace(opts.Cwd) == "" && strings.TrimSpace(opts.ExePath) != "" {
		opts.Cwd = filepath.Dir(opts.ExePath)
	}
	return opts
}

type LogFunc func(event string, fields map[string]any)

type State string

const (
	StateStopped  State = "stopped"
	StateStarting State = "starting"
	StateReady    State = "ready"
	StateStopping State = "stopping"
)

type ExitInfo struct {
	PID      int
	ExitCode int
	Reason   string
	Err      string
	Elapsed  time.Duration
}

type Result struct {
	PID            int
	RunDir         string
	DatabaseFile   string
	Backups        []string
	StdoutLog      string
	StderrLog      string
	StartedUTC     time.Time
	ReadyMs        int64
	ReadyByEvents  bool
	ReadyByPorts   bool
	ExeSHA256      string
	ListenPorts    []int
	ChannelAddress string
	GameAddress    string
}

type Manager struct {
	opts      Options
	log       LogFunc
	onExit    func(ExitInfo)
	mu        sync.Mutex
	state     State
	cmd       *exec.Cmd
	pid       int
	runDir    string
	done      chan struct{}
	stopAsked bool
	startedAt time.Time
}

func New(opts Options, log LogFunc, onExit func(ExitInfo)) *Manager {
	opts = NormalizeOptions(opts)
	if log == nil {
		log = func(string, map[string]any) {}
	}
	return &Manager{opts: opts, log: log, onExit: onExit, state: StateStopped}
}

func (m *Manager) Options() Options { return m.opts }

func (m *Manager) State() State {
	m.mu.Lock()
	defer m.mu.Unlock()
	return m.state
}

func (m *Manager) PID() int {
	m.mu.Lock()
	defer m.mu.Unlock()
	if m.state == StateReady || m.state == StateStarting || m.state == StateStopping {
		return m.pid
	}
	return 0
}

// Running reports whether this manager owns a server process that has not
// been reaped yet.
func (m *Manager) Running() bool {
	m.mu.Lock()
	defer m.mu.Unlock()
	return m.cmd != nil && (m.state == StateStarting || m.state == StateReady || m.state == StateStopping)
}

func (m *Manager) setState(st State) {
	m.mu.Lock()
	m.state = st
	m.mu.Unlock()
}

func (m *Manager) emit(event string, fields map[string]any) {
	m.log(event, fields)
}

// CheckPortsFree attempts to bind each loopback TCP port. A successful bind
// (immediately closed) means the port is free; any bind error means it is
// occupied or unavailable. No process is ever killed.
func CheckPortsFree(host string, ports []int) ([]int, []string) {
	var conflicts []int
	var details []string
	for _, port := range ports {
		addr := net.JoinHostPort(host, strconv.Itoa(port))
		ln, err := net.Listen("tcp4", addr)
		if err != nil {
			conflicts = append(conflicts, port)
			details = append(details, fmt.Sprintf("%s（%v）", addr, err))
			continue
		}
		_ = ln.Close()
	}
	return conflicts, details
}

// CheckPortsError is returned when one or more required ports are busy.
type CheckPortsError struct {
	Conflicts []int
	Details   []string
}

func (e *CheckPortsError) Error() string {
	return "端口被占用: " + strings.Join(e.Details, "; ")
}

// PortsListening reports which ports accept a TCP connection within timeout.
func PortsListening(host string, ports []int, timeout time.Duration) map[int]bool {
	out := make(map[int]bool, len(ports))
	for _, port := range ports {
		conn, err := net.DialTimeout("tcp4", net.JoinHostPort(host, strconv.Itoa(port)), timeout)
		if err == nil {
			out[port] = true
			_ = conn.Close()
		} else {
			out[port] = false
		}
	}
	return out
}

// MissingPorts returns the ports that are not accepting TCP connections.
func MissingPorts(host string, ports []int, timeout time.Duration) []int {
	status := PortsListening(host, ports, timeout)
	var missing []int
	for _, port := range ports {
		if !status[port] {
			missing = append(missing, port)
		}
	}
	return missing
}

// ReadyInEvents parses JSONL bytes (possibly partial) and reports whether a
// line has kind=="ready". Malformed or partial lines are ignored.
func ReadyInEvents(raw []byte) bool {
	scanner := bufio.NewScanner(strings.NewReader(string(raw)))
	// Events lines can be large (channel replies etc.), allow up to 4 MiB.
	scanner.Buffer(make([]byte, 0, 64*1024), 4*1024*1024)
	for scanner.Scan() {
		line := strings.TrimSpace(scanner.Text())
		if line == "" {
			continue
		}
		var rec struct {
			Kind string `json:"kind"`
		}
		if err := json.Unmarshal([]byte(line), &rec); err != nil {
			continue
		}
		if rec.Kind == "ready" {
			return true
		}
	}
	return false
}

// ReadyInEventsFile reads runDir/events.jsonl and checks for a ready event.
func ReadyInEventsFile(runDir string) bool {
	raw, err := os.ReadFile(filepath.Join(runDir, "events.jsonl"))
	if err != nil {
		return false
	}
	return ReadyInEvents(raw)
}

// ResolveArgs expands placeholders in the configured argument template.
// Supported placeholders: {runDir} {outDir} {database} {databaseFile}
// {config} {channelConfig} {scriptFixture} {seconds} {channelPortBase}
// {bindHost} {channelPort} {gamePort} {dataDir}.
func ResolveArgs(template []string, vars map[string]string) ([]string, error) {
	out := make([]string, 0, len(template))
	for i, arg := range template {
		var b strings.Builder
		for pos := 0; pos < len(arg); {
			open := strings.IndexByte(arg[pos:], '{')
			if open < 0 {
				b.WriteString(arg[pos:])
				break
			}
			open += pos
			b.WriteString(arg[pos:open])
			closeRel := strings.IndexByte(arg[open+1:], '}')
			if closeRel < 0 {
				return nil, fmt.Errorf("server.args[%d] has unclosed placeholder: %q", i, arg)
			}
			closePos := open + 1 + closeRel
			name := arg[open+1 : closePos]
			value, ok := vars[name]
			if !ok {
				return nil, fmt.Errorf("server.args[%d] has unknown placeholder {%s}", i, name)
			}
			b.WriteString(value)
			pos = closePos + 1
		}
		out = append(out, b.String())
	}
	return out, nil
}

// BuildArgs expands the configured template for one run.
func BuildArgs(opts Options, runDir string) ([]string, error) {
	vars := map[string]string{
		"runDir":          runDir,
		"outDir":          runDir,
		"database":        opts.DatabaseFile,
		"databaseFile":    opts.DatabaseFile,
		"dataDir":         opts.DataDir,
		"config":          filepath.Join(runDir, "channel-default-2-33.json"),
		"channelConfig":   filepath.Join(runDir, "channel-default-2-33.json"),
		"scriptFixture":   filepath.Join(runDir, "script-v5-17gid-cn.bin"),
		"seconds":         strconv.Itoa(opts.Seconds),
		"channelPortBase": strconv.Itoa(opts.ChannelPortBase),
		"bindHost":        opts.BindHost,
		"channelPort":     strconv.Itoa(opts.ChannelPort),
		"gamePort":        strconv.Itoa(opts.GamePort),
	}
	return ResolveArgs(opts.Args, vars)
}

// BackupName returns the timestamped backup path for databaseFile.
func BackupName(databaseFile string, now time.Time) string {
	return fmt.Sprintf("%s.bak-%s", databaseFile, now.Format("20060102-150405"))
}

// RotateBackups keeps the newest maxBackups files matching
// <databaseFile>.bak-* and removes older ones. It returns removed paths.
func RotateBackups(databaseFile string, maxBackups int) ([]string, error) {
	if maxBackups <= 0 {
		maxBackups = 5
	}
	dir := filepath.Dir(databaseFile)
	base := filepath.Base(databaseFile) + ".bak-"
	entries, err := os.ReadDir(dir)
	if err != nil {
		return nil, err
	}
	type item struct {
		path string
		mod  time.Time
		name string
	}
	var backups []item
	for _, e := range entries {
		if e.IsDir() || !strings.HasPrefix(e.Name(), base) {
			continue
		}
		info, err := e.Info()
		if err != nil {
			continue
		}
		backups = append(backups, item{path: filepath.Join(dir, e.Name()), mod: info.ModTime(), name: e.Name()})
	}
	if len(backups) <= maxBackups {
		return nil, nil
	}
	sort.Slice(backups, func(i, j int) bool {
		if backups[i].mod.Equal(backups[j].mod) {
			return backups[i].name > backups[j].name
		}
		return backups[i].mod.After(backups[j].mod)
	})
	var removed []string
	for _, b := range backups[maxBackups:] {
		if err := os.Remove(b.path); err == nil {
			removed = append(removed, b.path)
		}
	}
	return removed, nil
}

func fileSHA256(path string) (string, error) {
	f, err := os.Open(path)
	if err != nil {
		return "", err
	}
	defer f.Close()
	h := sha256.New()
	if _, err := io.Copy(h, f); err != nil {
		return "", err
	}
	return hex.EncodeToString(h.Sum(nil)), nil
}

func copyFile(src, dst string) (int64, error) {
	in, err := os.Open(src)
	if err != nil {
		return 0, err
	}
	defer in.Close()
	if err := os.MkdirAll(filepath.Dir(dst), 0o755); err != nil {
		return 0, err
	}
	// Overwrite in place (O_TRUNC). This avoids a temp-file rename, which is
	// both simpler and more reliable on this host's Windows filesystem layer.
	out, err := os.OpenFile(dst, os.O_CREATE|os.O_WRONLY|os.O_TRUNC, 0o644)
	if err != nil {
		return 0, err
	}
	n, copyErr := io.Copy(out, in)
	closeErr := out.Close()
	if copyErr != nil {
		return n, copyErr
	}
	if closeErr != nil {
		return n, closeErr
	}
	return n, nil
}

// resetRunDir removes any previous run directory and recreates it empty. Some
// Windows filesystem/EDR layers report deletes from child processes as
// successful without actually removing the file; in that case the stale
// directory is renamed aside so the new run still starts with a clean
// events.jsonl (the server fails hard if events.jsonl already exists).
func resetRunDir(runDir string) error {
	if st, err := os.Stat(runDir); err == nil && st.IsDir() {
		_ = os.RemoveAll(runDir)
		if _, statErr := os.Stat(runDir); statErr == nil {
			stale := fmt.Sprintf("%s.stale-%s", runDir, time.Now().Format("20060102-150405.000000000"))
			if err := os.Rename(runDir, stale); err != nil {
				return fmt.Errorf("旧 runDir 无法删除也无法移走: %w", err)
			}
		} else if !errors.Is(statErr, os.ErrNotExist) {
			return statErr
		}
	} else if err != nil && !errors.Is(err, os.ErrNotExist) {
		return err
	}
	return os.MkdirAll(runDir, 0o755)
}

type prepared struct {
	runDir       string
	args         []string
	backups      []string
	stdoutPath   string
	stderrPath   string
	exeSHA256    string
	seeded       bool
	channelPorts []int
}

func (m *Manager) checkPortList() []int {
	ports := []int{m.opts.ChannelPort, m.opts.GamePort}
	if m.opts.DefaultChannelPort > 0 && m.opts.DefaultChannelPort != m.opts.GamePort && m.opts.DefaultChannelPort != m.opts.ChannelPort {
		ports = append(ports, m.opts.DefaultChannelPort)
	}
	return ports
}

func (m *Manager) prepare() (*prepared, error) {
	opts := m.opts
	if strings.TrimSpace(opts.ExePath) == "" {
		return nil, errors.New("server.exePath 未配置")
	}
	if strings.TrimSpace(opts.RunDir) == "" || strings.TrimSpace(opts.DatabaseFile) == "" || strings.TrimSpace(opts.DataDir) == "" {
		return nil, errors.New("server.runDir/dataDir/databaseFile 未配置")
	}
	if opts.Seconds < 1 || opts.Seconds > 900 {
		return nil, fmt.Errorf("server.seconds 必须在 1..900，实际 %d", opts.Seconds)
	}
	if opts.ChannelPort < 1 || opts.GamePort < 1 {
		return nil, errors.New("server.channelPort/gamePort 未配置")
	}
	channelPorts := m.checkPortList()
	if conflicts, details := CheckPortsFree(opts.BindHost, channelPorts); len(conflicts) > 0 {
		return nil, &CheckPortsError{Conflicts: conflicts, Details: details}
	}

	exeStat, err := os.Stat(opts.ExePath)
	if err != nil {
		return nil, fmt.Errorf("服务端 exe 不存在: %w", err)
	}
	if exeStat.IsDir() {
		return nil, fmt.Errorf("服务端 exe 是目录: %s", opts.ExePath)
	}
	if opts.ExpectedExeSize > 0 && exeStat.Size() != opts.ExpectedExeSize {
		return nil, fmt.Errorf("服务端 exe 大小不一致: 期望 %d，实际 %d", opts.ExpectedExeSize, exeStat.Size())
	}
	var exeSHA string
	if strings.TrimSpace(opts.ExpectedExeSHA256) != "" {
		exeSHA, err = fileSHA256(opts.ExePath)
		if err != nil {
			return nil, fmt.Errorf("计算服务端 exe SHA-256 失败: %w", err)
		}
		if !strings.EqualFold(exeSHA, strings.TrimSpace(opts.ExpectedExeSHA256)) {
			return nil, fmt.Errorf("服务端 exe SHA-256 不一致: 期望 %s，实际 %s", strings.TrimSpace(opts.ExpectedExeSHA256), exeSHA)
		}
	}
	cwd := opts.Cwd
	if cwd == "" {
		cwd = filepath.Dir(opts.ExePath)
	}
	if st, err := os.Stat(cwd); err != nil || !st.IsDir() {
		if err == nil {
			err = errors.New("not a directory")
		}
		return nil, fmt.Errorf("服务端 cwd 不可用 %s: %w", cwd, err)
	}
	if strings.TrimSpace(opts.ChannelConfigSource) == "" || strings.TrimSpace(opts.ScriptFixtureSource) == "" {
		return nil, errors.New("server.channelConfigSource/scriptFixtureSource 未配置")
	}
	if len(opts.Args) == 0 || len(opts.Args)%2 != 0 {
		return nil, fmt.Errorf("server.args 必须是成对的参数/值，实际 %d 项", len(opts.Args))
	}

	if err := os.MkdirAll(opts.DataDir, 0o755); err != nil {
		return nil, fmt.Errorf("创建 dataDir 失败: %w", err)
	}
	if err := os.MkdirAll(filepath.Dir(opts.DatabaseFile), 0o755); err != nil {
		return nil, fmt.Errorf("创建 databaseFile 目录失败: %w", err)
	}

	// Start each run from a clean run directory. The server creates
	// events.jsonl with O_EXCL and panics if an old file is still present, so
	// stale outputs must be gone rather than truncated. If the filesystem
	// makes deletes from child processes a silent no-op, move the old
	// directory aside instead of reusing it.
	if err := resetRunDir(opts.RunDir); err != nil {
		return nil, fmt.Errorf("清理旧 runDir 失败: %w", err)
	}

	// Fixtures copied to runDir for this run.
	channelConfig := filepath.Join(opts.RunDir, "channel-default-2-33.json")
	scriptFixture := filepath.Join(opts.RunDir, "script-v5-17gid-cn.bin")
	if _, err := copyFile(opts.ChannelConfigSource, channelConfig); err != nil {
		return nil, fmt.Errorf("复制 channelConfigSource 失败: %w", err)
	}
	if _, err := copyFile(opts.ScriptFixtureSource, scriptFixture); err != nil {
		return nil, fmt.Errorf("复制 scriptFixtureSource 失败: %w", err)
	}

	// Seed persistent database on first use.
	seeded := false
	if _, err := os.Stat(opts.DatabaseFile); errors.Is(err, os.ErrNotExist) {
		if strings.TrimSpace(opts.SeedDatabaseFrom) == "" {
			return nil, fmt.Errorf("databaseFile 不存在且未配置 seedDatabaseFrom: %s", opts.DatabaseFile)
		}
		n, err := copyFile(opts.SeedDatabaseFrom, opts.DatabaseFile)
		if err != nil {
			return nil, fmt.Errorf("从 seedDatabaseFrom 初始化存档失败: %w", err)
		}
		seeded = true
		m.emit("database_seeded", map[string]any{
			"from": opts.SeedDatabaseFrom, "to": opts.DatabaseFile, "bytes": n,
		})
	} else if err != nil {
		return nil, fmt.Errorf("检查 databaseFile 失败: %w", err)
	}

	// Backup current database before every start; keep the newest N backups.
	var backups []string
	if st, err := os.Stat(opts.DatabaseFile); err == nil && !st.IsDir() {
		backup := BackupName(opts.DatabaseFile, time.Now())
		if _, err := os.Stat(backup); err == nil {
			// Same-second restart: add a numeric suffix instead of overwriting.
			for i := 1; i < 100; i++ {
				candidate := fmt.Sprintf("%s-%d", backup, i)
				if _, e := os.Stat(candidate); errors.Is(e, os.ErrNotExist) {
					backup = candidate
					break
				}
			}
		}
		n, err := copyFile(opts.DatabaseFile, backup)
		if err != nil {
			return nil, fmt.Errorf("备份存档失败: %w", err)
		}
		backups = append(backups, backup)
		m.emit("database_backup", map[string]any{
			"source": opts.DatabaseFile, "backup": backup, "bytes": n,
		})
		removed, rerr := RotateBackups(opts.DatabaseFile, opts.MaxBackups)
		if rerr != nil {
			m.emit("database_backup_rotate_warning", map[string]any{"error": rerr.Error()})
		} else if len(removed) > 0 {
			m.emit("database_backup_rotated", map[string]any{"removed": removed, "max_backups": opts.MaxBackups})
		}
	}

	args, err := BuildArgs(opts, opts.RunDir)
	if err != nil {
		return nil, err
	}
	argsFile := filepath.Join(opts.RunDir, "server_launch_args.txt")
	if err := os.WriteFile(argsFile, []byte(strings.Join(args, "\r\n")+"\r\n"), 0o644); err != nil {
		return nil, fmt.Errorf("写 server_launch_args.txt 失败: %w", err)
	}
	return &prepared{
		runDir:       opts.RunDir,
		args:         args,
		backups:      backups,
		stdoutPath:   filepath.Join(opts.RunDir, "server.stdout.log"),
		stderrPath:   filepath.Join(opts.RunDir, "server.stderr.log"),
		exeSHA256:    exeSHA,
		seeded:       seeded,
		channelPorts: channelPorts,
	}, nil
}

func exitCodeFromErr(err error) int {
	if err == nil {
		return 0
	}
	var ee *exec.ExitError
	if errors.As(err, &ee) {
		return ee.ExitCode()
	}
	return -1
}

func stderrTail(path string) string {
	f, err := os.Open(path)
	if err != nil {
		return ""
	}
	defer f.Close()
	raw, err := io.ReadAll(io.LimitReader(f, 8*1024))
	if err != nil {
		return ""
	}
	lines := strings.Split(strings.TrimRight(string(raw), "\r\n"), "\n")
	if len(lines) > 12 {
		lines = lines[len(lines)-12:]
	}
	return strings.TrimSpace(strings.Join(lines, "\n"))
}

// Start performs the one-click server start sequence and blocks until the
// server is ready, exits early, times out, or ctx is cancelled. It only ever
// terminates the process it started itself.
func (m *Manager) Start(ctx context.Context) (Result, error) {
	opts := m.opts
	m.mu.Lock()
	if m.state != StateStopped || m.cmd != nil {
		m.mu.Unlock()
		return Result{}, errors.New("服务端已在运行或正在启动")
	}
	m.state = StateStarting
	m.stopAsked = false
	m.startedAt = time.Now()
	m.mu.Unlock()

	started := time.Now()
	m.emit("server_starting", map[string]any{
		"exe":           opts.ExePath,
		"run_dir":       opts.RunDir,
		"data_dir":      opts.DataDir,
		"database":      opts.DatabaseFile,
		"seed_from":     opts.SeedDatabaseFrom,
		"seconds":       opts.Seconds,
		"ready_timeout": opts.ReadyTimeoutMs,
		"keep_on_exit":  opts.KeepServerOnExit,
		"channel_ports": m.checkPortList(),
	})

	failStart := func(code string, err error, extra map[string]any) (Result, error) {
		fields := map[string]any{"code": code, "error": err.Error()}
		for k, v := range extra {
			fields[k] = v
		}
		m.emit("server_error", fields)
		m.mu.Lock()
		m.state = StateStopped
		m.cmd = nil
		m.pid = 0
		m.mu.Unlock()
		return Result{}, err
	}

	prep, err := m.prepare()
	if err != nil {
		code := "E_SERVER_PREPARE"
		var pe *CheckPortsError
		if errors.As(err, &pe) {
			code = "E_SERVER_PORTS"
		}
		m.mu.Lock()
		m.state = StateStopped
		m.mu.Unlock()
		return failStart(code, err, nil)
	}

	stdoutFile, err := os.OpenFile(prep.stdoutPath, os.O_CREATE|os.O_WRONLY|os.O_TRUNC, 0o644)
	if err != nil {
		return failStart("E_SERVER_LOG", fmt.Errorf("创建 server.stdout.log 失败: %w", err), nil)
	}
	stderrFile, err := os.OpenFile(prep.stderrPath, os.O_CREATE|os.O_WRONLY|os.O_TRUNC, 0o644)
	if err != nil {
		_ = stdoutFile.Close()
		return failStart("E_SERVER_LOG", fmt.Errorf("创建 server.stderr.log 失败: %w", err), nil)
	}
	closeLogs := func() {
		_ = stdoutFile.Close()
		_ = stderrFile.Close()
	}

	cmd := exec.Command(opts.ExePath, prep.args...)
	cmd.Dir = opts.Cwd
	if cmd.Dir == "" {
		cmd.Dir = filepath.Dir(opts.ExePath)
	}
	cmd.Stdout = stdoutFile
	cmd.Stderr = stderrFile
	cmd.SysProcAttr = &syscall.SysProcAttr{HideWindow: true, CreationFlags: createNoWindow}
	if err := cmd.Start(); err != nil {
		closeLogs()
		return failStart("E_SERVER_CREATE_PROCESS", fmt.Errorf("启动服务端失败: %w", err), nil)
	}
	pid := cmd.Process.Pid
	m.mu.Lock()
	m.cmd = cmd
	m.pid = pid
	m.runDir = opts.RunDir
	m.done = make(chan struct{})
	done := m.done
	m.mu.Unlock()

	_ = os.WriteFile(filepath.Join(opts.RunDir, "server.pid"), []byte(strconv.Itoa(pid)+"\r\n"), 0o644)

	exitCh := make(chan error, 1)
	go func() { exitCh <- cmd.Wait() }()

	m.emit("server_started", map[string]any{
		"pid":        pid,
		"exe":        opts.ExePath,
		"exe_sha256": prep.exeSHA256,
		"cwd":        cmd.Dir,
		"run_dir":    prep.runDir,
		"database":   opts.DatabaseFile,
		"args":       prep.args,
		"backups":    prep.backups,
		"seeded":     prep.seeded,
	})

	finishOwnProcess := func(reason string) int {
		m.mu.Lock()
		if cmd.Process != nil {
			_ = cmd.Process.Kill()
		}
		m.mu.Unlock()
		select {
		case werr := <-exitCh:
			closeLogs()
			exitCode := exitCodeFromErr(werr)
			m.mu.Lock()
			m.state = StateStopped
			m.cmd = nil
			m.pid = 0
			m.mu.Unlock()
			return exitCode
		case <-time.After(5 * time.Second):
			closeLogs()
			m.mu.Lock()
			m.state = StateStopped
			m.cmd = nil
			m.pid = 0
			m.mu.Unlock()
			return -1
		}
	}

	readyDeadline := time.NewTimer(time.Duration(opts.ReadyTimeoutMs) * time.Millisecond)
	defer readyDeadline.Stop()
	ticker := time.NewTicker(pollInterval)
	defer ticker.Stop()
	host := opts.BindHost
	for {
		// Check for early exit / cancellation before each poll tick.
		select {
		case werr := <-exitCh:
			closeLogs()
			exitCode := exitCodeFromErr(werr)
			elapsed := time.Since(started).Milliseconds()
			reason := "exited_before_ready"
			m.mu.Lock()
			if m.stopAsked {
				reason = "stopped_by_user"
			}
			m.state = StateStopped
			m.cmd = nil
			m.pid = 0
			stopAsked := m.stopAsked
			close(done)
			m.mu.Unlock()
			m.emit("server_stopped", map[string]any{
				"pid": pid, "exit_code": exitCode, "elapsed_ms": elapsed, "reason": reason, "run_dir": prep.runDir,
			})
			if stopAsked {
				return Result{}, errors.New("服务端在就绪前被用户停止")
			}
			return failStart("E_SERVER_EXITED_EARLY", fmt.Errorf("服务端在就绪前退出（exit=%d）", exitCode), map[string]any{"exit_code": exitCode})
		case <-ctx.Done():
			exitCode := finishOwnProcess("context_cancelled")
			m.mu.Lock()
			close(done)
			m.mu.Unlock()
			m.emit("server_stopped", map[string]any{
				"pid": pid, "exit_code": exitCode, "elapsed_ms": time.Since(started).Milliseconds(), "reason": "context_cancelled", "run_dir": prep.runDir,
			})
			m.emit("server_error", map[string]any{"code": "E_SERVER_CANCELLED", "error": ctx.Err().Error()})
			return Result{}, ctx.Err()
		case <-readyDeadline.C:
			exitCode := finishOwnProcess("ready_timeout")
			m.mu.Lock()
			close(done)
			m.mu.Unlock()
			tail := stderrTail(prep.stderrPath)
			m.emit("server_stopped", map[string]any{
				"pid": pid, "exit_code": exitCode, "elapsed_ms": time.Since(started).Milliseconds(), "reason": "ready_timeout", "run_dir": prep.runDir,
			})
			return failStart("E_SERVER_READY_TIMEOUT", fmt.Errorf("服务端在 %d ms 内未就绪（stderr: %s）", opts.ReadyTimeoutMs, tail), map[string]any{"stderr_tail": tail})
		case <-ticker.C:
			eventReady := ReadyInEventsFile(prep.runDir)
			missing := MissingPorts(host, prep.channelPorts, 90*time.Millisecond)
			portsReady := len(missing) == 0
			if portsReady {
				// Ports listening is the authoritative ready signal; the ready
				// event normally precedes it by a few milliseconds.
				elapsed := time.Since(started).Milliseconds()
				now := time.Now().UTC()
				runInfo := map[string]any{
					"pid":               pid,
					"channel":           fmt.Sprintf("%s:%d", host, opts.ChannelPort),
					"game":              fmt.Sprintf("%s:%d", host, opts.GamePort),
					"channel_port_base": opts.ChannelPortBase,
					"ready":             true,
					"exe":               opts.ExePath,
					"started_utc":       started.UTC().Format(time.RFC3339Nano),
					"seconds":           opts.Seconds,
					"out":               prep.runDir,
					"database":          opts.DatabaseFile,
				}
				if raw, jerr := json.MarshalIndent(runInfo, "", "  "); jerr == nil {
					_ = os.WriteFile(filepath.Join(prep.runDir, "run.json"), raw, 0o644)
				}
				m.mu.Lock()
				m.state = StateReady
				m.mu.Unlock()
				m.emit("server_ready", map[string]any{
					"pid":             pid,
					"elapsed_ms":      elapsed,
					"run_dir":         prep.runDir,
					"database":        opts.DatabaseFile,
					"ports":           prep.channelPorts,
					"ready_by_events": eventReady,
					"ready_by_ports":  portsReady,
					"exe":             opts.ExePath,
					"exe_sha256":      prep.exeSHA256,
				})
				go m.watch(cmd, pid, exitCh, closeLogs, started, done, prep.runDir)
				return Result{
					PID:            pid,
					RunDir:         prep.runDir,
					DatabaseFile:   opts.DatabaseFile,
					Backups:        prep.backups,
					StdoutLog:      prep.stdoutPath,
					StderrLog:      prep.stderrPath,
					StartedUTC:     now,
					ReadyMs:        elapsed,
					ReadyByEvents:  eventReady,
					ReadyByPorts:   portsReady,
					ExeSHA256:      prep.exeSHA256,
					ListenPorts:    prep.channelPorts,
					ChannelAddress: fmt.Sprintf("%s:%d", host, opts.ChannelPort),
					GameAddress:    fmt.Sprintf("%s:%d", host, opts.GamePort),
				}, nil
			}
			_ = missing
		}
	}
}

func (m *Manager) watch(cmd *exec.Cmd, pid int, exitCh <-chan error, closeLogs func(), started time.Time, done chan struct{}, runDir string) {
	werr := <-exitCh
	closeLogs()
	exitCode := exitCodeFromErr(werr)
	elapsed := time.Since(started).Milliseconds()
	m.mu.Lock()
	reason := "exited"
	if m.stopAsked {
		reason = "stopped_by_user"
	} else if m.opts.Seconds > 0 && elapsed >= int64(m.opts.Seconds)*1000-1500 {
		reason = "seconds_elapsed"
	}
	m.state = StateStopped
	m.cmd = nil
	m.pid = 0
	m.mu.Unlock()
	close(done)
	m.emit("server_stopped", map[string]any{
		"pid":        pid,
		"exit_code":  exitCode,
		"elapsed_ms": elapsed,
		"reason":     reason,
		"run_dir":    runDir,
		"error":      errorString(werr),
	})
	if m.onExit != nil {
		m.onExit(ExitInfo{PID: pid, ExitCode: exitCode, Reason: reason, Err: errorString(werr), Elapsed: time.Since(started)})
	}
}

func errorString(err error) string {
	if err == nil {
		return ""
	}
	return err.Error()
}

// Stop terminates the server process owned by this manager (never anyone
// else's process) and waits until it has exited.
func (m *Manager) Stop() error {
	m.mu.Lock()
	if m.cmd == nil || m.state == StateStopped {
		m.mu.Unlock()
		return nil
	}
	m.stopAsked = true
	m.state = StateStopping
	cmd := m.cmd
	done := m.done
	m.mu.Unlock()

	if cmd.Process != nil {
		_ = cmd.Process.Kill()
	}
	if done != nil {
		select {
		case <-done:
			return nil
		case <-time.After(5 * time.Second):
			return errors.New("等待服务端退出超时")
		}
	}
	// Start() is still in its ready loop; wait briefly for it to reset state.
	deadline := time.Now().Add(5 * time.Second)
	for time.Now().Before(deadline) {
		m.mu.Lock()
		stopped := m.cmd == nil || m.state == StateStopped
		m.mu.Unlock()
		if stopped {
			return nil
		}
		time.Sleep(50 * time.Millisecond)
	}
	return errors.New("等待服务端启动流程取消失败")
}
