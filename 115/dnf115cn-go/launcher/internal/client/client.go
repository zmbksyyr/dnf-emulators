package client

import (
	"errors"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"sort"
	"strings"
	"syscall"
	"time"
)

const (
	forbiddenEnvMockLogin = "GLAUNCHER_MOCK_LOGIN_JSON"
	forbiddenEnvTraceIO   = "GLAUNCHER_TRACE_NET_IO"
	forbiddenEnvExtraArgs = "DSH_CLIENT_EXTRA_ARGS"
	forbiddenEnvLoginInfo = "DNF_LAUNCHER_LOGIN_INFO"
	forbiddenEnvLoginFile = "DNF_LAUNCHER_LOGIN_INFO_FILE"
	forbiddenEnvProxyLog  = "DNF_LAUNCHER_PROXY_LOG"
)

type Plan struct {
	Executable     string
	Args           []string
	Cwd            string
	Env            []string
	EnvKeys        []string
	TimeoutSeconds int
	KillOnTimeout  bool
	HideWindow     bool
}

type ExitResult struct {
	PID        int
	ExitCode   int
	StartedAt  time.Time
	ExitedAt   time.Time
	ElapsedMs  int64
	TimedOut   bool
	KilledByUs bool
	WaitError  string
}

// BuildPlan constructs the CreateProcess parameters without starting anything.
// Environment variables used by the old Frida/Python scaffolding are removed so
// the v0 launcher cannot accidentally inherit their mock/trace behavior.
func BuildPlan(exe string, args []string, cwd string, overrides map[string]string, timeoutSeconds int, killOnTimeout bool) (*Plan, error) {
	if strings.TrimSpace(exe) == "" {
		return nil, fmt.Errorf("client executable is empty")
	}
	if strings.TrimSpace(cwd) == "" {
		return nil, fmt.Errorf("client cwd is empty")
	}
	st, err := os.Stat(cwd)
	if err != nil {
		return nil, fmt.Errorf("client cwd %s: %w", cwd, err)
	}
	if !st.IsDir() {
		return nil, fmt.Errorf("client cwd is not a directory: %s", cwd)
	}
	if st, err := os.Stat(exe); err != nil {
		return nil, fmt.Errorf("client executable %s: %w", exe, err)
	} else if st.IsDir() {
		return nil, fmt.Errorf("client executable is a directory: %s", exe)
	}

	env := filterEnv(os.Environ(), map[string]bool{
		strings.ToUpper(forbiddenEnvMockLogin): true,
		strings.ToUpper(forbiddenEnvTraceIO):   true,
		strings.ToUpper(forbiddenEnvExtraArgs): true,
		strings.ToUpper(forbiddenEnvLoginInfo): true,
		strings.ToUpper(forbiddenEnvLoginFile): true,
		strings.ToUpper(forbiddenEnvProxyLog):  true,
	})
	keys := make([]string, 0, len(overrides))
	for k := range overrides {
		keys = append(keys, k)
	}
	sort.Strings(keys)
	for _, k := range keys {
		env = unsetEnv(env, k)
		env = append(env, k+"="+overrides[k])
	}
	return &Plan{
		Executable:     exe,
		Args:           append([]string(nil), args...),
		Cwd:            cwd,
		Env:            env,
		EnvKeys:        envKeys(env),
		TimeoutSeconds: timeoutSeconds,
		KillOnTimeout:  killOnTimeout,
	}, nil
}

func filterEnv(env []string, blockedUpper map[string]bool) []string {
	out := make([]string, 0, len(env))
	for _, item := range env {
		key := item
		if i := strings.IndexByte(item, '='); i >= 0 {
			key = item[:i]
		}
		if blockedUpper[strings.ToUpper(key)] || key == "" {
			continue
		}
		out = append(out, item)
	}
	return out
}

func unsetEnv(env []string, key string) []string {
	out := env[:0]
	for _, item := range env {
		k := item
		if i := strings.IndexByte(item, '='); i >= 0 {
			k = item[:i]
		}
		if strings.EqualFold(k, key) {
			continue
		}
		out = append(out, item)
	}
	return out
}

func envKeys(env []string) []string {
	keys := make([]string, 0, len(env))
	for _, item := range env {
		if i := strings.IndexByte(item, '='); i > 0 {
			keys = append(keys, item[:i])
		}
	}
	sort.Strings(keys)
	return keys
}

// Start invokes CreateProcess on Windows through os/exec with cwd and env set.
func Start(plan *Plan) (*exec.Cmd, error) {
	cmd := exec.Command(plan.Executable, plan.Args...)
	cmd.Dir = plan.Cwd
	cmd.Env = plan.Env
	cmd.SysProcAttr = &syscall.SysProcAttr{HideWindow: plan.HideWindow}
	if err := cmd.Start(); err != nil {
		return nil, fmt.Errorf("CreateProcess %s: %w", plan.Executable, err)
	}
	return cmd, nil
}

// Wait waits for the started process and optionally enforces the configured
// lifetime. Only the child started by this call is ever terminated.
func Wait(cmd *exec.Cmd, timeoutSeconds int, killOnTimeout bool) ExitResult {
	started := time.Now()
	res := ExitResult{PID: cmd.Process.Pid, StartedAt: started.UTC()}
	waitCh := make(chan error, 1)
	go func() { waitCh <- cmd.Wait() }()

	var timer *time.Timer
	var timeoutCh <-chan time.Time
	if timeoutSeconds > 0 {
		timer = time.NewTimer(time.Duration(timeoutSeconds) * time.Second)
		timeoutCh = timer.C
		defer timer.Stop()
	}

	var waitErr error
	select {
	case waitErr = <-waitCh:
	case <-timeoutCh:
		res.TimedOut = true
		if killOnTimeout {
			res.KilledByUs = true
			_ = cmd.Process.Kill()
		}
		waitErr = <-waitCh
	}
	res.ExitedAt = time.Now().UTC()
	res.ElapsedMs = time.Since(started).Milliseconds()
	if waitErr != nil {
		res.WaitError = waitErr.Error()
		var ee *exec.ExitError
		if errors.As(waitErr, &ee) {
			res.ExitCode = ee.ExitCode()
		} else {
			res.ExitCode = -1
		}
	}
	return res
}

func ResolveExecutablePath(clientDir, exe string) string {
	return filepath.Join(clientDir, filepath.Clean(exe))
}
