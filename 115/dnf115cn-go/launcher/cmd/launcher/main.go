package main

import (
	"context"
	"crypto/sha256"
	"encoding/hex"
	"flag"
	"fmt"
	"io"
	"os"
	"path/filepath"
	"runtime/debug"
	"sort"
	"strconv"
	"strings"
	"time"

	"dnflocal-launcher/internal/channel"
	"dnflocal-launcher/internal/client"
	"dnflocal-launcher/internal/config"
	"dnflocal-launcher/internal/crashlog"
	"dnflocal-launcher/internal/events"
	"dnflocal-launcher/internal/logininfo"
	"dnflocal-launcher/internal/memforce"
	"dnflocal-launcher/internal/probe"
	"dnflocal-launcher/internal/ui"
)

const (
	launcherVersion = "v3"
	appTitle        = "DNF 本地登录器 v3"
)

type cliOptions struct {
	configPath     string
	console        bool
	dryRun         bool
	printPlan      bool
	noDialog       bool
	hideWindow     bool
	timeoutSeconds int
	killOnTimeout  bool
	renderMode     string
	showVersion    bool
}

func main() {
	os.Exit(mainExit())
}

// mainExit runs the launcher and turns any unhandled panic on the main
// goroutine into a crash-log record plus a one-line stderr message.
func mainExit() (code int) {
	defer func() {
		if r := recover(); r != nil {
			path := crashLogPathForExecutable()
			if err := crashlog.Capture(path, launcherVersion, "-", r, debug.Stack()); err != nil {
				_, _ = fmt.Fprintf(os.Stderr, "内部错误：%v（崩溃日志写入失败：%v）\n", r, err)
			} else {
				_, _ = fmt.Fprintf(os.Stderr, "内部错误，已写入 %s\n", path)
			}
			code = 1
		}
	}()
	return run(os.Args[1:], os.Stdout, os.Stderr)
}

func crashLogPathForExecutable() string {
	exePath, err := os.Executable()
	if err != nil {
		return "launcher-error.log"
	}
	if abs, absErr := filepath.Abs(exePath); absErr == nil {
		exePath = abs
	}
	return filepath.Join(filepath.Dir(exePath), "launcher-error.log")
}

func run(args []string, stdout, stderr io.Writer) int {
	opts, err := parseFlags(args, stderr)
	if err != nil {
		return 2
	}
	if opts.showVersion {
		_, _ = fmt.Fprintf(stdout, "dnf-launcher %s\n", launcherVersion)
		return 0
	}
	exePath, err := os.Executable()
	if err != nil {
		ui.ShowError(!opts.noDialog, appTitle, "无法定位登录器自身路径: "+err.Error())
		return 2
	}
	exePath, _ = filepath.Abs(exePath)
	cfgPath, err := config.DiscoverConfigPath(opts.configPath, exePath)
	if err != nil {
		ui.ShowError(!opts.noDialog, appTitle, "未找到配置文件 launcher.json。\n\n"+err.Error())
		return 2
	}
	cfg, err := config.Load(cfgPath)
	if err != nil {
		ui.ShowError(!opts.noDialog, appTitle, "配置加载/校验失败：\n"+cfgPath+"\n\n"+err.Error())
		return 2
	}
	if strings.TrimSpace(opts.renderMode) != "" {
		mode, modeErr := config.ParseRenderMode(opts.renderMode)
		if modeErr != nil {
			ui.ShowError(!opts.noDialog, appTitle, "命令行 --render-mode 无效：\n"+modeErr.Error())
			return 2
		}
		cfg.Render.Mode = mode
	}

	// Default mode (no CLI-only flags): show the Win32 main window. Any old
	// automation/troubleshooting flag, or an explicit --console, keeps the
	// original headless CLI pipeline.
	explicitCLI := opts.console || opts.dryRun || opts.printPlan || opts.noDialog || opts.hideWindow || opts.timeoutSeconds >= 0 || opts.killOnTimeout
	if !explicitCLI {
		return runGUISession(cfg, exePath, opts, stderr)
	}

	allowDialog := cfg.UI.ErrorDialog && !opts.noDialog
	if opts.timeoutSeconds >= 0 {
		cfg.Client.TimeoutSeconds = opts.timeoutSeconds
		if cfg.Client.TimeoutSeconds == 0 {
			cfg.Client.KillOnTimeout = false
		}
	}
	if opts.killOnTimeout {
		cfg.Client.KillOnTimeout = true
	}
	if cfg.Client.TimeoutSeconds == 0 && cfg.Client.KillOnTimeout {
		ui.ShowError(allowDialog, appTitle, "配置错误：killOnTimeout 需要 timeoutSeconds > 0")
		return 2
	}

	runID := time.Now().UTC().Format("20060102T150405.000000000Z") + "-" + strconv.Itoa(os.Getpid())
	logger, err := events.Open(cfg.Logging.EventsPath, runID)
	if err != nil {
		ui.ShowError(allowDialog, appTitle, "无法写入事件日志：\n"+cfg.Logging.EventsPath+"\n\n"+err.Error())
		return 2
	}
	defer logger.Close()

	startedAt := time.Now()
	configSHA, _ := fileSHA256(cfg.ConfigPath)
	if err := logger.Emit("launcher_start", map[string]any{
		"launcher_version": launcherVersion,
		"launcher_exe":     exePath,
		"pid":              os.Getpid(),
		"config_path":      cfg.ConfigPath,
		"dry_run":          opts.dryRun,
		"print_plan":       opts.printPlan,
		"no_dialog":        opts.noDialog,
	}); err != nil {
		ui.ShowError(allowDialog, appTitle, "写入启动事件失败："+err.Error())
		return 2
	}

	fail := func(code, message string) int {
		_ = logger.Emit("launcher_error", map[string]any{
			"code":    code,
			"message": message,
		})
		_ = logger.Emit("launcher_end", map[string]any{
			"exit_code":  2,
			"error_code": code,
			"elapsed_ms": time.Since(startedAt).Milliseconds(),
			"dry_run":    opts.dryRun,
		})
		ui.ShowError(allowDialog, appTitle, message)
		return 2
	}

	effectiveArgs, err := cfg.EffectiveArgsForMode(cfg.Render.Mode)
	if err != nil {
		return fail("E_RENDER_MODE", "画面渲染模式无效：\n"+err.Error())
	}
	overrideKeys := sortedMapKeys(cfg.Client.Env)
	envOverrides := make(map[string]string, len(cfg.Client.Env)+2)
	for k, v := range cfg.Client.Env {
		envOverrides[k] = v
	}
	_ = logger.Emit("config_loaded", map[string]any{
		"config_path":                       cfg.ConfigPath,
		"config_sha256":                     configSHA,
		"schema_version":                    cfg.SchemaVersion,
		"client_dir":                        cfg.Client.Dir,
		"client_exe":                        cfg.Client.Exe,
		"client_executable":                 cfg.ClientExecutable(),
		"client_args_base":                  cfg.Client.Args,
		"client_extra_args":                 cfg.Client.ExtraArgs,
		"client_args_effective":             effectiveArgs,
		"client_env_override_keys":          overrideKeys,
		"client_env_override_count":         len(cfg.Client.Env),
		"timeout_seconds":                   cfg.Client.TimeoutSeconds,
		"kill_on_timeout":                   cfg.Client.KillOnTimeout,
		"server_host":                       cfg.Server.Host,
		"server_channel_port":               cfg.Server.ChannelPort,
		"server_game_port":                  cfg.Server.GamePort,
		"server_channel_port_base":          cfg.Server.ChannelPortBase,
		"server_check_tcp":                  cfg.Server.CheckTCP,
		"server_probe_timeout_ms":           cfg.Server.ProbeTimeoutMs,
		"channel_mode":                      cfg.Channel.Mode,
		"channel_server_id":                 cfg.Channel.ServerID,
		"channel_id":                        cfg.Channel.ChannelID,
		"channel_name":                      cfg.Channel.Name,
		"channel_online_type":               cfg.Channel.OnlineType,
		"channel_host":                      cfg.Channel.Host,
		"channel_port":                      cfg.Channel.Port,
		"channel_directory_config":          cfg.Channel.DirectoryConfig,
		"primary_force_enabled":             cfg.PrimaryForce.Enabled,
		"primary_force_mode":                cfg.PrimaryForce.Mode,
		"primary_force_expected_exe_size":   cfg.PrimaryForce.ExpectedExeSize,
		"primary_force_expected_exe_sha256": cfg.PrimaryForce.ExpectedExeSHA256Normalized(),
		"primary_force_flag_rva":            cfg.PrimaryForce.FlagRVA,
		"primary_force_flag_value":          cfg.PrimaryForce.FlagValue,
		"primary_force_ip_rva":              cfg.PrimaryForce.IpRVA,
		"primary_force_ip_value":            cfg.PrimaryForce.IpValue,
		"primary_force_port_rva":            cfg.PrimaryForce.PortRVA,
		"primary_force_port_value":          cfg.PrimaryForce.PortValue,
		"primary_force_retry_interval_ms":   cfg.PrimaryForce.RetryIntervalMs,
		"primary_force_timeout_ms":          cfg.PrimaryForce.TimeoutMs,
		"primary_force_read_back":           cfg.PrimaryForce.ReadBack,
		"login_info_mode":                   cfg.LoginInfo.Mode,
		"login_info_json_file":              cfg.LoginInfo.JSONFile,
		"login_info_max_bytes":              cfg.LoginInfo.MaxBytes,
		"render_mode":                       cfg.Render.Mode,
		"render_arg":                        config.RenderArgForMode(cfg.Render.Mode),
		"events_path":                       cfg.Logging.EventsPath,
		"ui_error_dialog":                   cfg.UI.ErrorDialog,
		"account_name":                      cfg.Account.Name,
		"account_remember_name":             cfg.Account.RememberName,
	})

	loginInfo, err := logininfo.Prepare(cfg)
	if err != nil {
		return fail("E_LOGININFO", "登录信息/路线校验失败：\n"+err.Error())
	}
	proxyLogPath := ""
	if loginInfo.ProxyActive {
		// Route B: deliver the validated compact JSON to our proxy DLL as an
		// inline environment value (never via a child file, never into F:).
		envOverrides["DNF_LAUNCHER_LOGIN_INFO"] = loginInfo.CompactJSON
		proxyLogPath = filepath.Join(filepath.Dir(cfg.Logging.EventsPath), "proxy-calls.log")
		if _, exists := envOverrides["DNF_LAUNCHER_PROXY_LOG"]; !exists {
			envOverrides["DNF_LAUNCHER_PROXY_LOG"] = proxyLogPath
		}
		overrideKeys = sortedMapKeys(envOverrides)
	}
	if err := logger.Emit("logininfo_ready", map[string]any{
		"mode":                 loginInfo.Mode,
		"json_path":            loginInfo.JSONPath,
		"json_bytes":           loginInfo.CompactBytes,
		"buffer_bytes":         loginInfo.BufferBytes,
		"max_bytes":            loginInfo.MaxBytes,
		"json_sha256":          loginInfo.JSONSHA256,
		"json_keys":            loginInfo.JSONObjectKeys,
		"dll_path":             loginInfo.DLLPath,
		"dll_bytes":            loginInfo.DLLSize,
		"dll_sha256":           loginInfo.DLLSHA256,
		"proxy_active":         loginInfo.ProxyActive,
		"env_payload_injected": loginInfo.ProxyActive,
		"proxy_call_log":       proxyLogPath,
	}); err != nil {
		return fail("E_EVENT_LOG", "写入 logininfo_ready 事件失败："+err.Error())
	}

	route, err := channel.Plan(cfg)
	if err != nil {
		return fail("E_CHANNEL_ROUTE", "默认频道路线校验失败：\n"+err.Error())
	}
	if err := logger.Emit("channel_route", map[string]any{
		"mode":                route.Mode,
		"server_id":           route.ServerID,
		"channel_id":          route.ChannelID,
		"channel_name":        route.Name,
		"online_type":         route.OnlineType,
		"host":                route.Host,
		"port":                route.Port,
		"directory_config":    route.DirectoryConfig,
		"expected_local_port": route.ExpectedLocalPort,
		"notes":               route.Notes,
	}); err != nil {
		return fail("E_EVENT_LOG", "写入 channel_route 事件失败："+err.Error())
	}

	plan, err := client.BuildPlan(cfg.ClientExecutable(), effectiveArgs, cfg.Client.Dir, envOverrides, cfg.Client.TimeoutSeconds, cfg.Client.KillOnTimeout)
	if err != nil {
		return fail("E_CLIENT_PLAN", "无法构造客户端启动计划：\n"+err.Error())
	}
	plan.HideWindow = opts.hideWindow

	if cfg.Server.CheckTCP {
		targets := []probe.Target{
			{Name: "channel_directory", Host: cfg.Server.Host, Port: cfg.Server.ChannelPort},
			{Name: "game_login", Host: cfg.Server.Host, Port: cfg.Server.GamePort},
			{Name: "default_channel", Host: cfg.Channel.Host, Port: cfg.Channel.Port},
		}
		timeout := time.Duration(cfg.Server.ProbeTimeoutMs) * time.Millisecond
		results := probe.ProbeAll(targets, timeout)
		failed := make([]string, 0)
		for i, r := range results {
			t := targets[i]
			_ = logger.Emit("probe_result", map[string]any{
				"name":        r.Name,
				"host":        t.Host,
				"port":        t.Port,
				"address":     r.Address,
				"ok":          r.OK,
				"error":       r.Error,
				"duration_ms": r.DurationMs,
			})
			if !r.OK {
				failed = append(failed, fmt.Sprintf("%s %s (%s)", r.Name, r.Address, r.Error))
			}
		}
		allOK := len(failed) == 0
		_ = logger.Emit("probe_summary", map[string]any{
			"ok":     allOK,
			"count":  len(results),
			"failed": failed,
		})
		if !allOK {
			return fail("E_PROBE", "服务端端口探活失败：\n"+strings.Join(failed, "\n")+"\n\n请先启动本地服务端，确保 39400/39401/40629（或配置值）在听后再运行登录器。")
		}
	} else {
		_ = logger.Emit("probe_summary", map[string]any{
			"ok":      true,
			"count":   0,
			"failed":  []string{},
			"skipped": true,
		})
	}

	_ = logger.Emit("plan", map[string]any{
		"executable":        plan.Executable,
		"args":              plan.Args,
		"cwd":               plan.Cwd,
		"env_override_keys": overrideKeys,
		"env_key_count":     len(plan.Env),
		"timeout_seconds":   plan.TimeoutSeconds,
		"kill_on_timeout":   plan.KillOnTimeout,
		"hide_window":       plan.HideWindow,
		"render_mode":       cfg.Render.Mode,
		"render_arg":        config.RenderArgForMode(cfg.Render.Mode),
		"dry_run":           opts.dryRun,
		"api":               "CreateProcess (via Go os/exec)",
	})

	if opts.dryRun || opts.printPlan {
		printPlan(stdout, cfg, plan, route, logger.Path())
	}
	if opts.dryRun {
		_ = logger.Emit("dry_run_completed", map[string]any{
			"ok":         true,
			"elapsed_ms": time.Since(startedAt).Milliseconds(),
		})
		_ = logger.Emit("launcher_end", map[string]any{
			"exit_code":  0,
			"elapsed_ms": time.Since(startedAt).Milliseconds(),
			"dry_run":    true,
		})
		if opts.printPlan {
			_, _ = fmt.Fprintln(stdout, "dry-run：未启动客户端。")
		}
		return 0
	}

	cmd, err := client.Start(plan)
	if err != nil {
		return fail("E_CREATE_PROCESS", "启动客户端失败：\n"+err.Error())
	}
	pid := cmd.Process.Pid
	createdAt := time.Now().UTC()
	if err := logger.Emit("client_started", map[string]any{
		"pid":               pid,
		"executable":        plan.Executable,
		"args":              plan.Args,
		"cwd":               plan.Cwd,
		"env_key_count":     len(plan.Env),
		"env_override_keys": overrideKeys,
		"render_mode":       cfg.Render.Mode,
		"render_arg":        config.RenderArgForMode(cfg.Render.Mode),
		"created_utc":       createdAt.Format(time.RFC3339Nano),
	}); err != nil {
		// The child is already running; never leave it unmanaged.
		_ = cmd.Process.Kill()
		return fail("E_EVENT_LOG", "客户端已启动但写入 client_started 失败，已终止本次子进程："+err.Error())
	}
	if opts.printPlan {
		_, _ = fmt.Fprintf(stdout, "已启动客户端 PID=%d\n", pid)
	}

	var primaryCancel context.CancelFunc
	var primaryDone chan struct{}
	if cfg.PrimaryForce.Enabled {
		pfValues, pfErr := cfg.PrimaryForce.Values()
		if pfErr != nil {
			// Config.Load validated this already; keep the failure explicit.
			_ = logger.Emit("launcher_error", map[string]any{
				"code":    "E_PRIMARY_FORCE_CONFIG",
				"message": "primaryForce 配置无效：" + pfErr.Error(),
			})
		} else {
			verify, verifyErr := verifyClientExe(cfg.ClientExecutable(), cfg.PrimaryForce.ExpectedExeSize, cfg.PrimaryForce.ExpectedExeSHA256Normalized())
			if verifyErr != nil || !verify.OK {
				actualSize := verify.Size
				actualSHA := verify.SHA256
				msg := fmt.Sprintf("primaryForce 客户端校验失败，未写内存：\n%s\n期望大小 %d / SHA-256 %s\n实际大小 %d / SHA-256 %s",
					cfg.ClientExecutable(), cfg.PrimaryForce.ExpectedExeSize, cfg.PrimaryForce.ExpectedExeSHA256Normalized(), actualSize, actualSHA)
				if verifyErr != nil {
					msg += "\n错误：" + verifyErr.Error()
				}
				_ = logger.Emit("launcher_error", map[string]any{
					"code":            "E_PRIMARY_FORCE_EXE",
					"message":         msg,
					"exe_path":        cfg.ClientExecutable(),
					"expected_size":   cfg.PrimaryForce.ExpectedExeSize,
					"actual_size":     actualSize,
					"expected_sha256": cfg.PrimaryForce.ExpectedExeSHA256Normalized(),
					"actual_sha256":   actualSHA,
					"verify_error":    errString(verifyErr),
				})
				// The child was already started; terminate our own child so a
				// mismatched client never runs unforced/unverified.
				_ = cmd.Process.Kill()
				waitErr := cmd.Wait()
				exitCode := -1
				if cmd.ProcessState != nil {
					exitCode = cmd.ProcessState.ExitCode()
				}
				_ = logger.Emit("client_exited", map[string]any{
					"pid":          pid,
					"exit_code":    exitCode,
					"elapsed_ms":   time.Since(createdAt).Milliseconds(),
					"timed_out":    false,
					"killed_by_us": true,
					"wait_error":   errString(waitErr),
					"reason":       "primary_force_exe_mismatch",
				})
				_ = logger.Emit("launcher_end", map[string]any{
					"exit_code":  2,
					"error_code": "E_PRIMARY_FORCE_EXE",
					"elapsed_ms": time.Since(startedAt).Milliseconds(),
					"dry_run":    false,
				})
				ui.ShowError(allowDialog, appTitle, msg)
				return 2
			}
			_ = logger.Emit("primary_force_exe_verified", map[string]any{
				"exe_path":        cfg.ClientExecutable(),
				"size":            verify.Size,
				"sha256":          verify.SHA256,
				"expected_size":   cfg.PrimaryForce.ExpectedExeSize,
				"expected_sha256": cfg.PrimaryForce.ExpectedExeSHA256Normalized(),
			})
			mfOpts := memforce.Options{
				FlagRVA:         pfValues.FlagRVA,
				FlagValue:       pfValues.FlagValue,
				IpRVA:           pfValues.IpRVA,
				IpValue:         pfValues.IpValue,
				PortRVA:         pfValues.PortRVA,
				PortValue:       pfValues.PortValue,
				RetryIntervalMs: pfValues.RetryIntervalMs,
				TimeoutMs:       pfValues.TimeoutMs,
				ReadBack:        pfValues.ReadBack,
			}
			pfCtx, pfCancel := context.WithCancel(context.Background())
			primaryCancel = pfCancel
			primaryDone = make(chan struct{})
			_ = logger.Emit("primary_force_start", map[string]any{
				"pid":               pid,
				"mode":              cfg.PrimaryForce.Mode,
				"flag_rva":          cfg.PrimaryForce.FlagRVA,
				"flag_value":        cfg.PrimaryForce.FlagValue,
				"ip_rva":            cfg.PrimaryForce.IpRVA,
				"ip_value":          cfg.PrimaryForce.IpValue,
				"port_rva":          cfg.PrimaryForce.PortRVA,
				"port_value":        cfg.PrimaryForce.PortValue,
				"retry_interval_ms": pfValues.RetryIntervalMs,
				"timeout_ms":        pfValues.TimeoutMs,
				"read_back":         pfValues.ReadBack,
			})
			go func() {
				defer close(primaryDone)
				defer crashlog.Recover(filepath.Join(filepath.Dir(exePath), "launcher-error.log"), launcherVersion, runID, "cli_primary_force", func(captureErr error) {
					fields := map[string]any{
						"where":     "cli_primary_force",
						"error_log": filepath.Join(filepath.Dir(exePath), "launcher-error.log"),
					}
					if captureErr != nil {
						fields["capture_error"] = captureErr.Error()
					}
					_ = logger.Emit("launcher_panic_logged", fields)
					if captureErr != nil {
						_, _ = fmt.Fprintf(stderr, "内部错误：写崩溃日志失败：%v\n", captureErr)
					}
				})
				_, _ = memforce.ForcePrimary(pfCtx, uint32(pid), mfOpts, func(event string, fields map[string]any) {
					_ = logger.Emit(event, fields)
				})
			}()
		}
	}

	result := client.Wait(cmd, plan.TimeoutSeconds, plan.KillOnTimeout)
	if primaryCancel != nil {
		primaryCancel()
		select {
		case <-primaryDone:
		case <-time.After(2 * time.Second):
		}
	}
	if result.TimedOut && result.KilledByUs {
		_ = logger.Emit("client_timeout_kill", map[string]any{
			"pid":             pid,
			"timeout_seconds": plan.TimeoutSeconds,
			"elapsed_ms":      result.ElapsedMs,
		})
	}
	_ = logger.Emit("client_exited", map[string]any{
		"pid":          pid,
		"exit_code":    result.ExitCode,
		"elapsed_ms":   result.ElapsedMs,
		"timed_out":    result.TimedOut,
		"killed_by_us": result.KilledByUs,
		"wait_error":   result.WaitError,
	})
	launcherExit := result.ExitCode
	if result.TimedOut && result.KilledByUs {
		launcherExit = 124
	} else if result.ExitCode != 0 {
		launcherExit = result.ExitCode
	} else {
		launcherExit = 0
	}
	_ = logger.Emit("launcher_end", map[string]any{
		"exit_code":        launcherExit,
		"client_exit_code": result.ExitCode,
		"elapsed_ms":       time.Since(startedAt).Milliseconds(),
		"dry_run":          false,
		"timed_out":        result.TimedOut,
		"killed_by_us":     result.KilledByUs,
	})
	return launcherExit
}

func parseFlags(args []string, stderr io.Writer) (*cliOptions, error) {
	opts := &cliOptions{timeoutSeconds: -1}
	fs := flag.NewFlagSet("dnf-launcher-v0", flag.ContinueOnError)
	fs.SetOutput(stderr)
	fs.StringVar(&opts.configPath, "config", "", "path to launcher.json (default: auto-discover near exe)")
	fs.BoolVar(&opts.console, "console", false, "force headless CLI pipeline (no main window)")
	fs.BoolVar(&opts.dryRun, "dry-run", false, "validate config, login-info, channel route, TCP probes and print plan without starting the client")
	fs.BoolVar(&opts.printPlan, "print-plan", false, "print resolved launch plan before starting")
	fs.BoolVar(&opts.noDialog, "no-dialog", false, "suppress Windows error dialog (always print errors to stderr)")
	fs.BoolVar(&opts.hideWindow, "hide-window", false, "start the client hidden (for automated background tests; default is visible for double-click use)")
	fs.IntVar(&opts.timeoutSeconds, "timeout-seconds", -1, "override client.timeoutSeconds (0 disables timeout)")
	fs.BoolVar(&opts.killOnTimeout, "kill-on-timeout", false, "override client.killOnTimeout to true")
	fs.StringVar(&opts.renderMode, "render-mode", "", "override render.mode for this launch (d3d11 or d3d9; passes --d3d11=1 / --d3d9=1 to the client)")
	fs.BoolVar(&opts.showVersion, "version", false, "print launcher version and exit")
	fs.Usage = func() {
		_, _ = fmt.Fprintf(stderr, "dnf-launcher-v0: local DNF client launcher\n\n")
		fs.PrintDefaults()
	}
	if err := fs.Parse(args); err != nil {
		return nil, err
	}
	if fs.NArg() != 0 {
		_, _ = fmt.Fprintf(stderr, "unexpected positional args: %s\n", strings.Join(fs.Args(), " "))
		return nil, fmt.Errorf("positional args are not supported")
	}
	return opts, nil
}

func printPlan(w io.Writer, cfg *config.Config, plan *client.Plan, route *channel.Route, eventsPath string) {
	_, _ = fmt.Fprintf(w, "launcher %s plan\n", launcherVersion)
	_, _ = fmt.Fprintf(w, "config: %s\n", cfg.ConfigPath)
	_, _ = fmt.Fprintf(w, "client: %s\n", plan.Executable)
	_, _ = fmt.Fprintf(w, "cwd: %s\n", plan.Cwd)
	quoted := make([]string, 0, len(plan.Args))
	for _, a := range plan.Args {
		quoted = append(quoted, displayArg(a))
	}
	_, _ = fmt.Fprintf(w, "args: %s\n", strings.Join(quoted, " "))
	_, _ = fmt.Fprintf(w, "channel: mode=%s server_id=%d channel_id=%d online_type=%d target=%s:%d name=%q\n",
		route.Mode, route.ServerID, route.ChannelID, route.OnlineType, route.Host, route.Port, route.Name)
	if cfg.PrimaryForce.Enabled {
		if pv, err := cfg.PrimaryForce.Values(); err == nil {
			_, _ = fmt.Fprintf(w, "primaryForce: enabled=true mode=%s exeSize=%d exeSha256=%s flag=%s:%d ip=%s:%s port=%s:%d retryMs=%d timeoutMs=%d readBack=%v\n",
				cfg.PrimaryForce.Mode, cfg.PrimaryForce.ExpectedExeSize, cfg.PrimaryForce.ExpectedExeSHA256Normalized(),
				cfg.PrimaryForce.FlagRVA, pv.FlagValue, cfg.PrimaryForce.IpRVA, cfg.PrimaryForce.IpValue,
				cfg.PrimaryForce.PortRVA, pv.PortValue, pv.RetryIntervalMs, pv.TimeoutMs, pv.ReadBack)
		}
	} else {
		_, _ = fmt.Fprintln(w, "primaryForce: enabled=false")
	}
	_, _ = fmt.Fprintf(w, "loginInfo: mode=%s json=%s maxBytes=%d\n", cfg.LoginInfo.Mode, cfg.LoginInfo.JSONFile, cfg.LoginInfo.MaxBytes)
	_, _ = fmt.Fprintf(w, "render: mode=%s arg=%s\n", cfg.Render.Mode, config.RenderArgForMode(cfg.Render.Mode))
	_, _ = fmt.Fprintf(w, "timeout: seconds=%d killOnTimeout=%v\n", plan.TimeoutSeconds, plan.KillOnTimeout)
	_, _ = fmt.Fprintf(w, "events: %s\n", eventsPath)
}

type clientExeVerification struct {
	Size   int64
	SHA256 string
	OK     bool
}

func verifyClientExe(path string, expectedSize int64, expectedSHA256 string) (clientExeVerification, error) {
	var out clientExeVerification
	st, err := os.Stat(path)
	if err != nil {
		return out, err
	}
	out.Size = st.Size()
	sha, err := fileSHA256(path)
	if err != nil {
		return out, err
	}
	out.SHA256 = strings.ToLower(sha)
	out.OK = out.Size == expectedSize && strings.EqualFold(out.SHA256, expectedSHA256)
	return out, nil
}

func errString(err error) string {
	if err == nil {
		return ""
	}
	return err.Error()
}

func displayArg(arg string) string {
	if strings.ContainsAny(arg, " \t\"") {
		return strconv.Quote(arg)
	}
	return arg
}

func sortedMapKeys(m map[string]string) []string {
	keys := make([]string, 0, len(m))
	for k := range m {
		keys = append(keys, k)
	}
	sort.Strings(keys)
	return keys
}

func fileSHA256(path string) (string, error) {
	raw, err := os.ReadFile(path)
	if err != nil {
		return "", err
	}
	sum := sha256.Sum256(raw)
	return hex.EncodeToString(sum[:]), nil
}
