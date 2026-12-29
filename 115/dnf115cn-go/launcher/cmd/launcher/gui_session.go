package main

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"sync"
	"time"
	"unicode/utf8"

	"dnflocal-launcher/internal/channel"
	"dnflocal-launcher/internal/client"
	"dnflocal-launcher/internal/config"
	"dnflocal-launcher/internal/crashlog"
	"dnflocal-launcher/internal/diagpack"
	"dnflocal-launcher/internal/events"
	"dnflocal-launcher/internal/gui"
	"dnflocal-launcher/internal/logininfo"
	"dnflocal-launcher/internal/memforce"
	"dnflocal-launcher/internal/probe"
	"dnflocal-launcher/internal/serverctl"
	"dnflocal-launcher/internal/ui"
)

type savedAccount struct {
	Name     string `json:"name"`
	Remember bool   `json:"remember"`
}

type launchError struct {
	code string
	err  error
}

func (e *launchError) Error() string { return e.err.Error() }
func (e *launchError) Unwrap() error { return e.err }

type guiSession struct {
	cfg          *config.Config
	exePath      string
	logger       *events.Logger
	allowDialog  bool
	opts         serverctl.Options
	mgr          *serverctl.Manager
	ui           *gui.UI
	runID        string
	errorLogPath string

	serverCtx    context.Context
	serverCancel context.CancelFunc

	mu                  sync.Mutex
	closing             bool
	serverBusy          bool
	stopRequested       bool
	launching           bool
	clientCmd           *exec.Cmd
	clientPID           int
	clientStartedAt     time.Time
	clientDone          chan struct{}
	memCancel           context.CancelFunc
	lastServerErrorCode string
	logRing             []string
	knownAccounts       []string
	startedAt           time.Time
	cleaned             bool
}

const maxUILogLines = 5

func runGUISession(cfg *config.Config, exePath string, opts *cliOptions, stderr io.Writer) int {
	allowDialog := cfg.UI.ErrorDialog && !opts.noDialog
	runID := time.Now().UTC().Format("20060102T150405.000000000Z") + "-" + fmt.Sprint(os.Getpid())
	logger, err := events.Open(cfg.Logging.EventsPath, runID)
	if err != nil {
		ui.ShowError(allowDialog, appTitle, "无法写入事件日志：\n"+cfg.Logging.EventsPath+"\n\n"+err.Error())
		return 2
	}
	defer logger.Close()

	serverCtx, serverCancel := context.WithCancel(context.Background())
	s := &guiSession{
		cfg:          cfg,
		exePath:      exePath,
		logger:       logger,
		allowDialog:  allowDialog,
		opts:         serverctl.NormalizeOptions(serverctl.OptionsFromConfig(cfg)),
		serverCtx:    serverCtx,
		serverCancel: serverCancel,
		runID:        runID,
		errorLogPath: filepath.Join(filepath.Dir(exePath), "launcher-error.log"),
		startedAt:    time.Now(),
		logRing:      readRecentEventLines(cfg.Logging.EventsPath, maxUILogLines),
	}
	s.mgr = serverctl.New(s.opts, func(event string, fields map[string]any) { _ = s.emit(event, fields) }, s.onServerExit)

	configSHA, _ := fileSHA256(cfg.ConfigPath)
	s.emit("launcher_start", map[string]any{
		"launcher_version": launcherVersion,
		"launcher_exe":     exePath,
		"pid":              os.Getpid(),
		"config_path":      cfg.ConfigPath,
		"mode":             "gui",
		"no_dialog":        opts.noDialog,
	})
	s.emit("config_loaded", map[string]any{
		"config_path":                       cfg.ConfigPath,
		"config_sha256":                     configSHA,
		"schema_version":                    cfg.SchemaVersion,
		"client_dir":                        cfg.Client.Dir,
		"client_exe":                        cfg.Client.Exe,
		"timeout_seconds":                   cfg.Client.TimeoutSeconds,
		"kill_on_timeout":                   cfg.Client.KillOnTimeout,
		"server_host":                       cfg.Server.Host,
		"server_channel_port":               cfg.Server.ChannelPort,
		"server_game_port":                  cfg.Server.GamePort,
		"server_channel_port_base":          cfg.Server.ChannelPortBase,
		"server_check_tcp":                  cfg.Server.CheckTCP,
		"server_probe_timeout_ms":           cfg.Server.ProbeTimeoutMs,
		"server_auto_enabled":               cfg.Server.Enabled,
		"server_exe":                        cfg.Server.ExePath,
		"server_cwd":                        cfg.Server.Cwd,
		"server_run_dir":                    cfg.Server.RunDir,
		"server_data_dir":                   cfg.Server.DataDir,
		"server_database":                   cfg.Server.DatabaseFile,
		"server_seed_from":                  cfg.Server.SeedDatabaseFrom,
		"server_seconds":                    cfg.Server.Seconds,
		"server_ready_timeout_ms":           cfg.Server.ReadyTimeoutMs,
		"server_keep_on_exit":               cfg.Server.KeepServerOnExit,
		"server_max_backups":                cfg.Server.MaxBackups,
		"channel_mode":                      cfg.Channel.Mode,
		"channel_server_id":                 cfg.Channel.ServerID,
		"channel_id":                        cfg.Channel.ChannelID,
		"channel_name":                      cfg.Channel.Name,
		"channel_host":                      cfg.Channel.Host,
		"channel_port":                      cfg.Channel.Port,
		"primary_force_enabled":             cfg.PrimaryForce.Enabled,
		"primary_force_mode":                cfg.PrimaryForce.Mode,
		"primary_force_expected_exe_sha256": cfg.PrimaryForce.ExpectedExeSHA256Normalized(),
		"login_info_mode":                   cfg.LoginInfo.Mode,
		"render_mode":                       cfg.Render.Mode,
		"render_arg":                        config.RenderArgForMode(cfg.Render.Mode),
		"events_path":                       cfg.Logging.EventsPath,
		"account_name":                      cfg.Account.Name,
		"account_remember_name":             cfg.Account.RememberName,
		"ui_account_file":                   cfg.UI.AccountFile,
	})

	account, remember := loadSavedAccount(cfg.UI.AccountFile, cfg.Account.Name, cfg.Account.RememberName)
	s.rememberAccount(account)
	s.rememberAccount(cfg.Account.Name)
	ports := s.allServerPorts()
	listening := s.allPortsListening(120 * time.Millisecond)
	initial := gui.Initial{
		Account:    account,
		Remember:   remember,
		RenderMode: cfg.Render.Mode,
		ServerInfo: s.serverInfoText(),
		LogLines:   s.snapshotLogs(),
	}
	if listening {
		initial.ServerStatus = fmt.Sprintf("检测到服务端已运行（外部进程）\n端口 %d · %d · %d", ports[0], ports[1], ports[2])
		initial.ServerLevel = gui.LevelOK
		initial.FlowStatus = "服务端已就绪，可以输入账号并进入游戏"
		initial.FlowLevel = gui.LevelOK
		initial.StartEnabled = false
		initial.StopEnabled = false
		initial.EnterEnabled = true
	} else if cfg.Server.Enabled {
		initial.ServerStatus = "未启动"
		initial.ServerLevel = gui.LevelNeutral
		initial.FlowStatus = "点击「启动服务端」，或直接点击「进入游戏」自动启动"
		initial.FlowLevel = gui.LevelNeutral
		initial.StartEnabled = true
		initial.StopEnabled = false
		initial.EnterEnabled = true
	} else {
		initial.ServerStatus = "未启用一键启动（请先手动启动服务端）"
		initial.ServerLevel = gui.LevelWarn
		initial.FlowStatus = "服务端自动启动未配置，请手动起服后再点击「进入游戏」"
		initial.FlowLevel = gui.LevelWarn
		initial.StartEnabled = false
		initial.StopEnabled = false
		initial.EnterEnabled = true
	}

	handlers := gui.Handlers{
		OnStartServer:       s.onStartServer,
		OnStopServer:        s.onStopServer,
		OnEnterGame:         s.onEnterGame,
		OnExportDiagnostics: s.onExportDiagnostics,
		OnOpenLog:           s.onOpenLog,
		OnClose:             s.onClose,
	}
	code := gui.Run(initial, handlers)
	// Defensive cleanup in case the window was destroyed without OnClose.
	s.cleanupSync()
	return code
}

func (s *guiSession) attachUI(u *gui.UI) {
	s.mu.Lock()
	s.ui = u
	s.mu.Unlock()
}

func (s *guiSession) serverInfoText() string {
	ports := s.allServerPorts()
	if s.opts.Enabled {
		return fmt.Sprintf("服务端：%s\n存档：%s\n端口：%d · %d · %d",
			filepath.Base(s.opts.ExePath), filepath.Base(s.opts.DatabaseFile), ports[0], ports[1], ports[2])
	}
	return fmt.Sprintf("服务端：未配置一键启动\n端口：%d · %d · %d", ports[0], ports[1], ports[2])
}

func (s *guiSession) allServerPorts() []int {
	host := s.cfg.Server.Host
	_ = host
	return []int{s.cfg.Server.ChannelPort, s.cfg.Server.GamePort, s.cfg.Channel.Port}
}

func (s *guiSession) allPortsListening(timeout time.Duration) bool {
	host := s.cfg.Server.Host
	for _, port := range s.allServerPorts() {
		if !serverctl.PortsListening(host, []int{port}, timeout)[port] {
			return false
		}
	}
	return true
}

func (s *guiSession) snapshotLogs() []string {
	s.mu.Lock()
	defer s.mu.Unlock()
	return append([]string(nil), s.logRing...)
}

func (s *guiSession) rememberAccount(name string) {
	name = strings.TrimSpace(name)
	if name == "" {
		return
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	for _, existing := range s.knownAccounts {
		if existing == name {
			return
		}
	}
	s.knownAccounts = append(s.knownAccounts, name)
}

func (s *guiSession) snapshotKnownAccounts() []string {
	s.mu.Lock()
	defer s.mu.Unlock()
	return append([]string(nil), s.knownAccounts...)
}

// emitAfterPanic records a panic event without risking a deadlock on s.mu
// (the panicking goroutine may have held it). The event file write is
// authoritative; the in-memory UI log is updated only if the lock is free.
func (s *guiSession) emitAfterPanic(event string, fields map[string]any) {
	if fields == nil {
		fields = map[string]any{}
	}
	if s.logger != nil {
		_ = s.logger.Emit(event, fields)
	}
	line := time.Now().Format("15:04:05") + " " + summarizeEvent(event, fields)
	if !s.mu.TryLock() {
		return
	}
	s.logRing = append(s.logRing, line)
	if len(s.logRing) > maxUILogLines {
		s.logRing = s.logRing[len(s.logRing)-maxUILogLines:]
	}
	lines := append([]string(nil), s.logRing...)
	uiRef := s.ui
	s.mu.Unlock()
	if uiRef != nil {
		uiRef.SetLogLines(lines)
	}
}

func (s *guiSession) reportPanic(u *gui.UI, where string, captureErr error) {
	fields := map[string]any{
		"where":     where,
		"error_log": s.errorLogPath,
	}
	if captureErr != nil {
		fields["error"] = captureErr.Error()
	}
	s.emitAfterPanic("launcher_panic_logged", fields)
	if u == nil {
		return
	}
	msg := "遇到内部错误，已写入 launcher-error.log，可点「导出诊断包」反馈"
	if captureErr != nil {
		msg = "遇到内部错误，写 launcher-error.log 失败：" + diagpack.ShortTextForStatus(singleLine(captureErr.Error()), 28)
	}
	u.Post(func() {
		u.SetFlowStatusNow(msg, gui.LevelError)
	})
}

func (s *guiSession) emit(event string, fields map[string]any) error {
	if fields == nil {
		fields = map[string]any{}
	}
	emitErr := s.logger.Emit(event, fields)
	if emitErr != nil {
		// Keep the in-memory UI log usable even if the JSONL write failed.
		fields = cloneMapWith(fields, "log_error", emitErr.Error())
	}
	if event == "server_error" {
		if code, ok := fields["code"].(string); ok && code != "" {
			s.mu.Lock()
			s.lastServerErrorCode = code
			s.mu.Unlock()
		}
	}
	line := time.Now().Format("15:04:05") + " " + summarizeEvent(event, fields)
	s.mu.Lock()
	s.logRing = append(s.logRing, line)
	if len(s.logRing) > maxUILogLines {
		s.logRing = s.logRing[len(s.logRing)-maxUILogLines:]
	}
	lines := append([]string(nil), s.logRing...)
	uiRef := s.ui
	s.mu.Unlock()
	if uiRef != nil {
		uiRef.SetLogLines(lines)
	}
	return emitErr
}

func cloneMapWith(src map[string]any, key string, value any) map[string]any {
	out := make(map[string]any, len(src)+1)
	for k, v := range src {
		out[k] = v
	}
	out[key] = value
	return out
}

func (s *guiSession) resetServerErrorCode() {
	s.mu.Lock()
	s.lastServerErrorCode = ""
	s.mu.Unlock()
}

func (s *guiSession) takeLastServerErrorCode() string {
	s.mu.Lock()
	defer s.mu.Unlock()
	code := s.lastServerErrorCode
	s.lastServerErrorCode = ""
	if code == "" {
		code = "E_SERVER_START"
	}
	return code
}

func (s *guiSession) isClosing() bool {
	s.mu.Lock()
	defer s.mu.Unlock()
	return s.closing
}

func (s *guiSession) isClientRunning() bool {
	s.mu.Lock()
	defer s.mu.Unlock()
	return s.clientCmd != nil
}

func (s *guiSession) idleButtons() (start, stop, enter bool) {
	st := s.mgr.State()
	if st == serverctl.StateReady {
		return false, true, !s.isClientRunning()
	}
	if st == serverctl.StateStarting || st == serverctl.StateStopping {
		return false, true, false
	}
	listening := s.allPortsListening(80 * time.Millisecond)
	start = s.cfg.Server.Enabled && !listening
	stop = false
	enter = !s.isClientRunning()
	return start, stop, enter
}

func (s *guiSession) onStartServer(u *gui.UI) {
	s.attachUI(u)
	s.mu.Lock()
	if s.closing || s.serverBusy || s.launching {
		s.mu.Unlock()
		return
	}
	if s.mgr.State() != serverctl.StateStopped {
		s.mu.Unlock()
		return
	}
	s.serverBusy = true
	s.stopRequested = false
	s.mu.Unlock()
	s.resetServerErrorCode()

	u.SetServerStatusNow("正在启动服务端…", gui.LevelWarn)
	u.SetFlowStatusNow("正在检查端口、备份存档并等待服务端就绪…", gui.LevelWarn)
	u.SetButtonsNow(false, true, false)
	go func() {
		defer crashlog.Recover(s.errorLogPath, launcherVersion, s.runID, "startServerAsync", func(captureErr error) {
			s.reportPanic(u, "startServerAsync", captureErr)
		})
		s.startServerAsync(u)
	}()
}

func (s *guiSession) startServerAsync(u *gui.UI) {
	res, err := s.mgr.Start(s.serverCtx)
	if err != nil {
		s.mu.Lock()
		s.serverBusy = false
		stopReq := s.stopRequested
		s.stopRequested = false
		closing := s.closing
		s.mu.Unlock()
		if closing {
			return
		}
		start, stop, enter := s.idleButtons()
		if stopReq {
			u.Post(func() {
				if s.isClosing() {
					return
				}
				u.SetServerStatusNow("已停止", gui.LevelNeutral)
				u.SetFlowStatusNow("服务端已停止", gui.LevelNeutral)
				u.SetButtonsNow(start, stop, enter)
			})
			return
		}
		code := s.takeLastServerErrorCode()
		s.emit("launcher_error", map[string]any{"code": code, "message": err.Error()})
		u.Post(func() {
			if s.isClosing() {
				return
			}
			u.SetServerStatusNow("启动失败："+truncateRunes(singleLine(err.Error()), 56), gui.LevelError)
			u.SetFlowStatusNow("服务端启动失败 ["+code+"]，请查看错误提示或日志", gui.LevelError)
			u.SetButtonsNow(s.cfg.Server.Enabled, false, !s.isClientRunning())
		})
		gui.AskErrorMessageBox(appTitle+" ["+code+"]", "服务端启动失败：\n"+err.Error(), s.allowDialog)
		return
	}
	s.mu.Lock()
	s.serverBusy = false
	closing := s.closing
	s.mu.Unlock()
	if closing {
		return
	}
	ports := s.allServerPorts()
	u.Post(func() {
		if s.isClosing() || s.mgr.State() != serverctl.StateReady {
			return
		}
		u.SetServerStatusNow(fmt.Sprintf("服务端已就绪（PID %d）\n端口 %d · %d · %d", res.PID, ports[0], ports[1], ports[2]), gui.LevelOK)
		u.SetFlowStatusNow("服务端已就绪，可以输入账号并进入游戏", gui.LevelOK)
		u.SetButtonsNow(false, true, !s.isClientRunning())
	})
}

func (s *guiSession) onStopServer(u *gui.UI) {
	s.attachUI(u)
	s.mu.Lock()
	if s.closing {
		s.mu.Unlock()
		return
	}
	if s.mgr.State() == serverctl.StateStopped {
		s.mu.Unlock()
		return
	}
	s.stopRequested = true
	s.mu.Unlock()

	u.SetServerStatusNow("正在停止服务端…", gui.LevelWarn)
	u.SetFlowStatusNow("正在停止本登录器启动的服务端…", gui.LevelWarn)
	u.SetButtonsNow(false, false, false)
	go func() {
		defer crashlog.Recover(s.errorLogPath, launcherVersion, s.runID, "stopServerAsync", func(captureErr error) {
			s.reportPanic(u, "stopServerAsync", captureErr)
		})
		stopErr := s.mgr.Stop()
		s.mu.Lock()
		s.stopRequested = false
		closing := s.closing
		s.mu.Unlock()
		if closing {
			return
		}
		start, _, enter := s.idleButtons()
		u.Post(func() {
			if s.isClosing() {
				return
			}
			if stopErr != nil {
				u.SetServerStatusNow("停止服务端超时："+truncateRunes(singleLine(stopErr.Error()), 56), gui.LevelError)
				u.SetFlowStatusNow("停止服务端未完成，请查看日志", gui.LevelError)
				u.SetButtonsNow(start, true, enter)
				return
			}
			u.SetServerStatusNow("已停止", gui.LevelNeutral)
			u.SetFlowStatusNow("服务端已停止，可重新启动或再次进入游戏", gui.LevelNeutral)
			u.SetButtonsNow(start, false, enter)
		})
	}()
}

func (s *guiSession) onServerExit(info serverctl.ExitInfo) {
	s.mu.Lock()
	s.serverBusy = false
	closing := s.closing
	clientRunning := s.clientCmd != nil
	s.mu.Unlock()
	if closing {
		return
	}
	s.mu.Lock()
	uiRef := s.ui
	s.mu.Unlock()
	if uiRef == nil {
		return
	}
	start, stop, enter := s.idleButtons()
	if clientRunning {
		start, stop, enter = false, false, false
	}
	uiRef.Post(func() {
		if s.isClosing() {
			return
		}
		switch info.Reason {
		case "stopped_by_user":
			uiRef.SetServerStatusNow("已停止", gui.LevelNeutral)
		case "seconds_elapsed":
			uiRef.SetServerStatusNow(fmt.Sprintf("服务端已按运行时限（%d 秒）自动停止", s.cfg.Server.Seconds), gui.LevelNeutral)
		default:
			level := gui.LevelWarn
			if info.ExitCode != 0 {
				level = gui.LevelError
			}
			uiRef.SetServerStatusNow(fmt.Sprintf("服务端已退出（exit=%d，%s）", info.ExitCode, info.Reason), level)
		}
		if clientRunning {
			uiRef.SetFlowStatusNow("服务端已停止，客户端可能断开；可关闭客户端后重新进入", gui.LevelWarn)
		} else {
			uiRef.SetFlowStatusNow("服务端已停止，可重新启动或再次进入游戏", gui.LevelNeutral)
		}
		uiRef.SetButtonsNow(start, stop, enter)
	})
}

func (s *guiSession) onEnterGame(u *gui.UI, rawAccount, password string, remember bool, renderMode string) {
	s.attachUI(u)
	account := strings.TrimSpace(rawAccount)
	s.rememberAccount(account)
	passwordProvided := password != ""
	password = "" // never keep or log the password
	mode, modeErr := config.ParseRenderMode(renderMode)
	if modeErr != nil {
		s.emit("launcher_error", map[string]any{"code": "E_RENDER_MODE", "message": "画面渲染模式无效：" + modeErr.Error()})
		u.SetFlowStatusNow("画面渲染模式无效，请在 DX11/DX9 中重新选择", gui.LevelError)
		return
	}
	s.cfg.Render.Mode = mode

	if err := saveSavedAccount(s.cfg.UI.AccountFile, account, remember); err != nil {
		s.emit("account_save_error", map[string]any{"error": err.Error()})
	} else {
		s.emit("account_saved", map[string]any{"account": account, "remember": remember})
	}
	s.emit("gui_enter_game", map[string]any{
		"account":           account,
		"remember":          remember,
		"password_provided": passwordProvided,
	})
	s.emit("render_mode_selected", map[string]any{
		"source":      "gui_radio",
		"render_mode": mode,
		"render_arg":  config.RenderArgForMode(mode),
	})

	s.mu.Lock()
	if s.closing {
		s.mu.Unlock()
		return
	}
	if s.clientCmd != nil {
		running := true
		s.mu.Unlock()
		if running {
			u.SetFlowStatusNow("客户端已在运行，请先关闭 DNF 窗口后再试", gui.LevelWarn)
		}
		return
	}
	if s.launching {
		s.mu.Unlock()
		u.SetFlowStatusNow("正在启动中，请稍候…", gui.LevelWarn)
		return
	}
	if s.mgr.State() == serverctl.StateStarting || s.mgr.State() == serverctl.StateStopping {
		s.mu.Unlock()
		u.SetFlowStatusNow("服务端正在启动或停止，请稍候…", gui.LevelWarn)
		return
	}
	s.launching = true
	s.mu.Unlock()

	u.SetFlowStatusNow("正在准备启动客户端…", gui.LevelWarn)
	u.SetButtonsNow(false, s.mgr.State() == serverctl.StateReady, false)
	go func() {
		defer crashlog.Recover(s.errorLogPath, launcherVersion, s.runID, "enterGameAsync", func(captureErr error) {
			s.reportPanic(u, "enterGameAsync", captureErr)
		})
		s.enterGameAsync(u, account, mode)
	}()
}

func (s *guiSession) enterGameAsync(u *gui.UI, account, renderMode string) {
	err := s.enterGameFlow(u, account, renderMode)
	s.mu.Lock()
	s.launching = false
	closing := s.closing
	s.mu.Unlock()
	if err == nil || closing {
		return
	}
	code := "E_CLIENT_LAUNCH"
	var le *launchError
	if errors.As(err, &le) && le.code != "" {
		code = le.code
	}
	s.emit("launcher_error", map[string]any{"code": code, "message": err.Error()})
	start, stop, enter := s.idleButtons()
	u.Post(func() {
		if s.isClosing() {
			return
		}
		u.SetFlowStatusNow("进入游戏失败 ["+code+"]："+truncateRunes(singleLine(err.Error()), 52), gui.LevelError)
		if code == "E_SERVER_REQUIRED" || code == "E_SERVER_PORTS" {
			u.SetServerStatusNow("服务端未就绪："+truncateRunes(singleLine(err.Error()), 52), gui.LevelError)
		}
		u.SetButtonsNow(start, stop, enter)
	})
	gui.AskErrorMessageBox(appTitle+" ["+code+"]", "进入游戏失败：\n"+err.Error(), s.allowDialog)
}

func (s *guiSession) enterGameFlow(u *gui.UI, account, renderMode string) error {
	if s.isClosing() {
		return nil
	}
	// 1) Ensure a server is ready: reuse an existing listener, otherwise
	// auto-start our own when server.enabled is true.
	if s.mgr.State() != serverctl.StateReady {
		if s.allPortsListening(120 * time.Millisecond) {
			s.emit("server_reuse_existing", map[string]any{
				"ports": s.allServerPorts(),
				"host":  s.cfg.Server.Host,
			})
		} else {
			if !s.cfg.Server.Enabled {
				return &launchError{code: "E_SERVER_REQUIRED", err: errors.New("服务端未运行，且当前配置未启用 server 一键启动；请先手动启动服务端")}
			}
			u.Post(func() {
				if s.isClosing() {
					return
				}
				ports := s.allServerPorts()
				u.SetServerStatusNow("正在启动服务端…", gui.LevelWarn)
				u.SetFlowStatusNow(fmt.Sprintf("正在启动服务端并等待端口 %d · %d · %d 就绪…", ports[0], ports[1], ports[2]), gui.LevelWarn)
			})
			s.resetServerErrorCode()
			res, err := s.mgr.Start(s.serverCtx)
			if err != nil {
				if s.isClosing() {
					return nil
				}
				code := s.takeLastServerErrorCode()
				return &launchError{code: code, err: fmt.Errorf("服务端启动失败: %w", err)}
			}
			if s.isClosing() {
				return nil
			}
			ports := s.allServerPorts()
			u.Post(func() {
				if s.isClosing() || s.mgr.State() != serverctl.StateReady {
					return
				}
				u.SetServerStatusNow(fmt.Sprintf("服务端已就绪（PID %d）\n端口 %d · %d · %d", res.PID, ports[0], ports[1], ports[2]), gui.LevelOK)
				u.SetFlowStatusNow("服务端已就绪，正在启动客户端…", gui.LevelOK)
				u.SetButtonsNow(false, true, false)
			})
		}
	}
	if s.isClosing() {
		return nil
	}
	u.Post(func() {
		if s.isClosing() {
			return
		}
		u.SetFlowStatusNow("正在校验登录信息与代理 DLL，准备启动客户端…", gui.LevelWarn)
	})
	return s.launchClient(u, account, renderMode)
}

func (s *guiSession) launchClient(u *gui.UI, account, renderMode string) error {
	cfg := s.cfg
	startedAt := time.Now()

	loginInfo, err := logininfo.PrepareWithAccount(cfg, account)
	if err != nil {
		return &launchError{code: "E_LOGININFO", err: fmt.Errorf("登录信息/路线校验失败: %w", err)}
	}
	envOverrides := make(map[string]string, len(cfg.Client.Env)+2)
	for k, v := range cfg.Client.Env {
		envOverrides[k] = v
	}
	proxyLogPath := ""
	if loginInfo.ProxyActive {
		envOverrides["DNF_LAUNCHER_LOGIN_INFO"] = loginInfo.CompactJSON
		proxyLogPath = filepath.Join(filepath.Dir(cfg.Logging.EventsPath), "proxy-calls.log")
		if _, exists := envOverrides["DNF_LAUNCHER_PROXY_LOG"]; !exists {
			envOverrides["DNF_LAUNCHER_PROXY_LOG"] = proxyLogPath
		}
	}
	overrideKeys := sortedMapKeys(envOverrides)
	s.emit("logininfo_ready", map[string]any{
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
		"login_account":        loginInfo.Account,
		"account_injected":     loginInfo.AccountInjected,
	})

	route, err := channel.Plan(cfg)
	if err != nil {
		return &launchError{code: "E_CHANNEL_ROUTE", err: fmt.Errorf("默认频道路线校验失败: %w", err)}
	}
	s.emit("channel_route", map[string]any{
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
	})

	launchArgs, err := cfg.EffectiveArgsForMode(renderMode)
	if err != nil {
		return &launchError{code: "E_RENDER_MODE", err: fmt.Errorf("画面渲染模式无效: %w", err)}
	}
	plan, err := client.BuildPlan(cfg.ClientExecutable(), launchArgs, cfg.Client.Dir, envOverrides, cfg.Client.TimeoutSeconds, cfg.Client.KillOnTimeout)
	if err != nil {
		return &launchError{code: "E_CLIENT_PLAN", err: fmt.Errorf("无法构造客户端启动计划: %w", err)}
	}
	// The GUI always launches the game window visibly.
	plan.HideWindow = false

	if cfg.Server.CheckTCP {
		targets := []probe.Target{
			{Name: "channel_directory", Host: cfg.Server.Host, Port: cfg.Server.ChannelPort},
			{Name: "game_login", Host: cfg.Server.Host, Port: cfg.Server.GamePort},
			{Name: "default_channel", Host: cfg.Channel.Host, Port: cfg.Channel.Port},
		}
		timeout := time.Duration(cfg.Server.ProbeTimeoutMs) * time.Millisecond
		results := probe.ProbeAll(targets, timeout)
		var failed []string
		for i, r := range results {
			t := targets[i]
			s.emit("probe_result", map[string]any{
				"name": r.Name, "host": t.Host, "port": t.Port, "address": r.Address,
				"ok": r.OK, "error": r.Error, "duration_ms": r.DurationMs,
			})
			if !r.OK {
				failed = append(failed, fmt.Sprintf("%s %s (%s)", r.Name, r.Address, r.Error))
			}
		}
		allOK := len(failed) == 0
		s.emit("probe_summary", map[string]any{"ok": allOK, "count": len(results), "failed": failed})
		if !allOK {
			return &launchError{code: "E_PROBE", err: fmt.Errorf("服务端端口探活失败: %s", strings.Join(failed, "; "))}
		}
	} else {
		s.emit("probe_summary", map[string]any{"ok": true, "count": 0, "failed": []string{}, "skipped": true})
	}

	s.emit("plan", map[string]any{
		"executable":        plan.Executable,
		"args":              plan.Args,
		"cwd":               plan.Cwd,
		"env_override_keys": overrideKeys,
		"env_key_count":     len(plan.Env),
		"timeout_seconds":   plan.TimeoutSeconds,
		"kill_on_timeout":   plan.KillOnTimeout,
		"hide_window":       plan.HideWindow,
		"render_mode":       renderMode,
		"render_arg":        config.RenderArgForMode(renderMode),
		"dry_run":           false,
		"api":               "CreateProcess (via Go os/exec)",
	})

	if s.isClosing() {
		return nil
	}
	cmd, err := client.Start(plan)
	if err != nil {
		return &launchError{code: "E_CREATE_PROCESS", err: fmt.Errorf("启动客户端失败: %w", err)}
	}
	pid := cmd.Process.Pid
	createdAt := time.Now().UTC()
	if err := s.emit("client_started", map[string]any{
		"pid":               pid,
		"executable":        plan.Executable,
		"args":              plan.Args,
		"cwd":               plan.Cwd,
		"env_key_count":     len(plan.Env),
		"env_override_keys": overrideKeys,
		"render_mode":       renderMode,
		"render_arg":        config.RenderArgForMode(renderMode),
		"created_utc":       createdAt.Format(time.RFC3339Nano),
		"account":           account,
	}); err != nil {
		_ = cmd.Process.Kill()
		_, _ = cmd.Process.Wait()
		return &launchError{code: "E_EVENT_LOG", err: fmt.Errorf("客户端已启动但写入 client_started 失败，已终止本次子进程: %w", err)}
	}

	done := make(chan struct{})
	s.mu.Lock()
	s.clientCmd = cmd
	s.clientPID = pid
	s.clientStartedAt = startedAt
	s.clientDone = done
	s.launching = false
	s.mu.Unlock()
	u.Post(func() {
		if s.isClosing() {
			return
		}
		u.SetFlowStatusNow(fmt.Sprintf("客户端已启动（PID %d），等待自动连接默认频道…", pid), gui.LevelWarn)
		u.SetButtonsNow(false, true, false)
	})

	startMU := time.Now()
	var primaryCancel context.CancelFunc
	var primaryDone chan struct{}
	if cfg.PrimaryForce.Enabled {
		pfValues, pfErr := cfg.PrimaryForce.Values()
		if pfErr != nil {
			s.emit("launcher_error", map[string]any{"code": "E_PRIMARY_FORCE_CONFIG", "message": "primaryForce 配置无效：" + pfErr.Error()})
		} else {
			verify, verifyErr := verifyClientExe(cfg.ClientExecutable(), cfg.PrimaryForce.ExpectedExeSize, cfg.PrimaryForce.ExpectedExeSHA256Normalized())
			if verifyErr != nil || !verify.OK {
				msg := fmt.Sprintf("primaryForce 客户端校验失败，未写内存：\n%s\n期望大小 %d / SHA-256 %s\n实际大小 %d / SHA-256 %s",
					cfg.ClientExecutable(), cfg.PrimaryForce.ExpectedExeSize, cfg.PrimaryForce.ExpectedExeSHA256Normalized(), verify.Size, verify.SHA256)
				if verifyErr != nil {
					msg += "\n错误：" + verifyErr.Error()
				}
				s.emit("launcher_error", map[string]any{
					"code": "E_PRIMARY_FORCE_EXE", "message": msg, "exe_path": cfg.ClientExecutable(),
					"expected_size": cfg.PrimaryForce.ExpectedExeSize, "actual_size": verify.Size,
					"expected_sha256": cfg.PrimaryForce.ExpectedExeSHA256Normalized(), "actual_sha256": verify.SHA256,
					"verify_error": errString(verifyErr),
				})
				_ = cmd.Process.Kill()
				res := client.Wait(cmd, 0, false)
				s.emit("client_exited", map[string]any{
					"pid": pid, "exit_code": res.ExitCode, "elapsed_ms": time.Since(startMU).Milliseconds(),
					"timed_out": false, "killed_by_us": true, "wait_error": res.WaitError, "reason": "primary_force_exe_mismatch",
				})
				s.finishClient(pid, done)
				return &launchError{code: "E_PRIMARY_FORCE_EXE", err: errors.New(msg)}
			}
			s.emit("primary_force_exe_verified", map[string]any{
				"exe_path": cfg.ClientExecutable(), "size": verify.Size, "sha256": verify.SHA256,
				"expected_size": cfg.PrimaryForce.ExpectedExeSize, "expected_sha256": cfg.PrimaryForce.ExpectedExeSHA256Normalized(),
			})
			mfOpts := memforce.Options{
				FlagRVA: pfValues.FlagRVA, FlagValue: pfValues.FlagValue,
				IpRVA: pfValues.IpRVA, IpValue: pfValues.IpValue,
				PortRVA: pfValues.PortRVA, PortValue: pfValues.PortValue,
				RetryIntervalMs: pfValues.RetryIntervalMs, TimeoutMs: pfValues.TimeoutMs, ReadBack: pfValues.ReadBack,
			}
			pfCtx, pfCancel := context.WithCancel(context.Background())
			primaryCancel = pfCancel
			primaryDone = make(chan struct{})
			s.mu.Lock()
			s.memCancel = pfCancel
			s.mu.Unlock()
			s.emit("primary_force_start", map[string]any{
				"pid": pid, "mode": cfg.PrimaryForce.Mode,
				"flag_rva": cfg.PrimaryForce.FlagRVA, "flag_value": cfg.PrimaryForce.FlagValue,
				"ip_rva": cfg.PrimaryForce.IpRVA, "ip_value": cfg.PrimaryForce.IpValue,
				"port_rva": cfg.PrimaryForce.PortRVA, "port_value": cfg.PrimaryForce.PortValue,
				"retry_interval_ms": pfValues.RetryIntervalMs, "timeout_ms": pfValues.TimeoutMs, "read_back": pfValues.ReadBack,
			})
			go func() {
				defer close(primaryDone)
				defer crashlog.Recover(s.errorLogPath, launcherVersion, s.runID, "memforceAsync", func(captureErr error) {
					s.reportPanic(u, "memforceAsync", captureErr)
				})
				_, _ = memforce.ForcePrimary(pfCtx, uint32(pid), mfOpts, func(event string, fields map[string]any) {
					s.emit(event, fields)
					switch event {
					case "memforce_done":
						ok, _ := fields["ok"].(bool)
						consumed, _ := fields["consumed"].(bool)
						u.Post(func() {
							if s.isClosing() {
								return
							}
							if ok && consumed {
								u.SetFlowStatusNow("已进入游戏（默认频道已自动选择）", gui.LevelOK)
							} else {
								u.SetFlowStatusNow("默认频道写入未被消费，请查看画面或日志", gui.LevelWarn)
							}
						})
					case "memforce_failed":
						u.Post(func() {
							if s.isClosing() {
								return
							}
							u.SetFlowStatusNow("默认频道写入失败，请查看日志", gui.LevelError)
						})
					case "memforce_aborted":
						if reason, _ := fields["reason"].(string); reason != "" && reason != "process_exited" {
							u.Post(func() {
								if s.isClosing() {
									return
								}
								u.SetFlowStatusNow("默认频道写入中止："+reason, gui.LevelWarn)
							})
						}
					}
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
		s.emit("client_timeout_kill", map[string]any{
			"pid": pid, "timeout_seconds": plan.TimeoutSeconds, "elapsed_ms": result.ElapsedMs,
		})
	}
	s.emit("client_exited", map[string]any{
		"pid": pid, "exit_code": result.ExitCode, "elapsed_ms": result.ElapsedMs,
		"timed_out": result.TimedOut, "killed_by_us": result.KilledByUs, "wait_error": result.WaitError,
	})
	s.finishClient(pid, done)

	startEnabled, stopEnabled, enterEnabled := s.idleButtons()
	level := gui.LevelNeutral
	if result.ExitCode != 0 {
		level = gui.LevelWarn
	}
	u.Post(func() {
		if s.isClosing() {
			return
		}
		u.SetFlowStatusNow(fmt.Sprintf("客户端已退出（exit=%d）", result.ExitCode), level)
		u.SetButtonsNow(startEnabled, stopEnabled, enterEnabled)
	})
	return nil
}

func (s *guiSession) finishClient(pid int, done chan struct{}) {
	s.mu.Lock()
	if s.clientPID == pid {
		s.clientCmd = nil
		s.clientPID = 0
		s.clientDone = nil
		s.memCancel = nil
	}
	s.mu.Unlock()
	close(done)
}

func (s *guiSession) onClose(u *gui.UI) {
	s.attachUI(u)
	go func() {
		defer crashlog.Recover(s.errorLogPath, launcherVersion, s.runID, "onClose", func(captureErr error) {
			s.reportPanic(u, "onClose", captureErr)
			u.CloseNow()
		})
		s.cleanupSync()
		u.CloseNow()
	}()
}

func (s *guiSession) onExportDiagnostics(u *gui.UI) {
	s.attachUI(u)
	defer crashlog.Recover(s.errorLogPath, launcherVersion, s.runID, "onExportDiagnostics", func(captureErr error) {
		s.reportPanic(u, "onExportDiagnostics", captureErr)
	})
	logs := s.snapshotLogs()
	accounts := s.snapshotKnownAccounts()
	serverState := fmt.Sprint(s.mgr.State())
	clientRunning := s.isClientRunning()
	res, err := diagpack.Export(diagpack.Options{
		ExePath:       s.exePath,
		Version:       launcherVersion,
		RunID:         s.runID,
		Config:        s.cfg,
		UILogLines:    logs,
		Accounts:      accounts,
		ServerState:   serverState,
		ClientRunning: clientRunning,
	})
	if err != nil {
		_ = s.emit("diagnostics_export_failed", map[string]any{"error": err.Error()})
		u.SetFlowStatusNow("导出诊断包失败："+diagpack.ShortTextForStatus(singleLine(err.Error()), 36), gui.LevelError)
		return
	}
	_ = s.emit("diagnostics_exported", map[string]any{
		"path":    res.Path,
		"size":    res.Size,
		"entries": res.Entries,
	})
	u.SetFlowStatusNow("诊断包已导出："+diagpack.ShortPathForStatus(res.Path), gui.LevelOK)
}

func (s *guiSession) onOpenLog(u *gui.UI) {
	s.attachUI(u)
	defer crashlog.Recover(s.errorLogPath, launcherVersion, s.runID, "onOpenLog", func(captureErr error) {
		s.reportPanic(u, "onOpenLog", captureErr)
	})
	path := strings.TrimSpace(s.cfg.Logging.EventsPath)
	if path == "" {
		err := errors.New("logging.eventsPath 为空")
		_ = s.emit("open_log_failed", map[string]any{"path": path, "error": err.Error()})
		u.SetFlowStatusNow("打开日志失败：未配置日志路径", gui.LevelError)
		return
	}
	if st, statErr := os.Stat(path); statErr == nil && !st.IsDir() {
		if err := startDetached("notepad.exe", path); err == nil {
			_ = s.emit("log_file_opened", map[string]any{"path": path, "opener": "notepad.exe"})
			u.SetFlowStatusNow("已用记事本打开日志文件", gui.LevelOK)
			return
		}
	}
	dir := filepath.Dir(path)
	if err := startDetached("explorer.exe", dir); err != nil {
		_ = s.emit("open_log_failed", map[string]any{"path": path, "error": err.Error()})
		u.SetFlowStatusNow("打开日志失败，请手动查看："+path, gui.LevelError)
		return
	}
	_ = s.emit("log_file_opened", map[string]any{"path": path, "opener": "explorer.exe", "directory": dir})
	u.SetFlowStatusNow("已打开日志所在目录："+diagpack.ShortPathForStatus(dir), gui.LevelOK)
}

// startDetached launches a helper process without blocking the UI thread and
// releases its handle; it does not spawn a waiter goroutine.
func startDetached(name string, args ...string) error {
	cmd := exec.Command(name, args...)
	if err := cmd.Start(); err != nil {
		return err
	}
	if cmd.Process != nil {
		_ = cmd.Process.Release()
	}
	return nil
}

// cleanupSync stops the client owned by this launcher and (unless
// server.keepServerOnExit) the server it started. It never kills processes it
// does not own.
func (s *guiSession) cleanupSync() {
	s.mu.Lock()
	if s.cleaned {
		s.mu.Unlock()
		return
	}
	s.cleaned = true
	s.closing = true
	cmd := s.clientCmd
	done := s.clientDone
	memCancel := s.memCancel
	s.mu.Unlock()

	s.serverCancel()
	if memCancel != nil {
		memCancel()
	}
	clientKilled := false
	if cmd != nil && cmd.Process != nil {
		if err := cmd.Process.Kill(); err == nil {
			clientKilled = true
		}
		if done != nil {
			select {
			case <-done:
			case <-time.After(5 * time.Second):
			}
		}
		s.emit("gui_close_client_killed", map[string]any{"pid": cmd.Process.Pid, "killed": clientKilled})
	}
	// Let any launching workflow observe closing/cancelled serverCtx and exit.
	deadline := time.Now().Add(3 * time.Second)
	for time.Now().Before(deadline) {
		s.mu.Lock()
		launching := s.launching
		s.mu.Unlock()
		if !launching {
			break
		}
		time.Sleep(40 * time.Millisecond)
	}

	serverStopped := false
	keepServer := s.cfg.Server.KeepServerOnExit
	if s.mgr.State() != serverctl.StateStopped {
		if keepServer {
			s.emit("gui_close_keep_server", map[string]any{"pid": s.mgr.PID(), "keep_server_on_exit": true})
		} else {
			if err := s.mgr.Stop(); err == nil {
				serverStopped = true
			} else {
				s.emit("gui_close_server_stop_error", map[string]any{"error": err.Error()})
			}
		}
	}
	s.emit("gui_close", map[string]any{
		"client_killed":  clientKilled,
		"server_stopped": serverStopped,
		"keep_server":    keepServer,
		"elapsed_ms":     time.Since(s.startedAt).Milliseconds(),
	})
	s.emit("launcher_end", map[string]any{
		"exit_code":  0,
		"elapsed_ms": time.Since(s.startedAt).Milliseconds(),
		"reason":     "gui_close",
		"mode":       "gui",
	})
}

func loadSavedAccount(path, fallbackName string, fallbackRemember bool) (string, bool) {
	raw, err := os.ReadFile(path)
	if err == nil {
		var a savedAccount
		if json.Unmarshal(raw, &a) == nil {
			if !a.Remember {
				return "", false
			}
			return a.Name, true
		}
	}
	if fallbackRemember && fallbackName != "" {
		return fallbackName, true
	}
	return fallbackName, false
}

func saveSavedAccount(path, name string, remember bool) error {
	if !remember {
		name = ""
	}
	a := savedAccount{Name: name, Remember: remember}
	raw, err := json.MarshalIndent(a, "", "  ")
	if err != nil {
		return err
	}
	raw = append(raw, '\n')
	if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
		return err
	}
	return os.WriteFile(path, raw, 0o644)
}

func readRecentEventLines(path string, n int) []string {
	f, err := os.Open(path)
	if err != nil {
		return nil
	}
	defer f.Close()
	st, err := f.Stat()
	if err != nil || st.Size() == 0 {
		return nil
	}
	const maxTail = 128 * 1024
	offset := int64(0)
	if st.Size() > maxTail {
		offset = st.Size() - maxTail
	}
	buf := make([]byte, st.Size()-offset)
	if _, err := f.ReadAt(buf, offset); err != nil && !errors.Is(err, io.EOF) {
		return nil
	}
	lines := strings.Split(string(buf), "\n")
	if offset > 0 && len(lines) > 0 {
		lines = lines[1:] // drop possibly partial first line
	}
	var out []string
	for i := len(lines) - 1; i >= 0 && len(out) < n; i-- {
		line := strings.TrimSpace(lines[i])
		if line == "" {
			continue
		}
		var rec map[string]any
		if json.Unmarshal([]byte(line), &rec) != nil {
			continue
		}
		event, _ := rec["event"].(string)
		ts, _ := rec["ts"].(string)
		if event == "" {
			continue
		}
		stamp := time.Now().Format("15:04:05")
		if t, err := time.Parse(time.RFC3339Nano, ts); err == nil {
			stamp = t.Local().Format("15:04:05")
		}
		out = append(out, stamp+" "+summarizeEvent(event, rec))
	}
	for i, j := 0, len(out)-1; i < j; i, j = i+1, j-1 {
		out[i], out[j] = out[j], out[i]
	}
	return out
}

func summarizeEvent(event string, fields map[string]any) string {
	parts := []string{event}
	add := func(k, v string) {
		if v == "" || len(parts) >= 4 {
			return
		}
		parts = append(parts, k+"="+v)
	}
	for _, k := range []string{"account", "pid", "code", "exit_code", "reason", "port"} {
		if v, ok := fields[k]; ok {
			sv := fmt.Sprint(v)
			if k == "account" {
				sv = truncateRunes(sv, 20)
			}
			add(k, sv)
		}
	}
	if v, ok := fields["backup"].(string); ok && v != "" {
		add("backup", truncateRunes(filepath.Base(v), 24))
	}
	if v, ok := fields["error"].(string); ok && v != "" {
		add("err", truncateRunes(singleLine(v), 26))
	}
	if v, ok := fields["reason"].(string); ok && v != "" && len(parts) < 3 {
		add("reason", v)
	}
	return truncateRunes(strings.Join(parts, " "), 62)
}

func singleLine(s string) string {
	s = strings.ReplaceAll(s, "\r", " ")
	s = strings.ReplaceAll(s, "\n", " ")
	s = strings.Join(strings.Fields(s), " ")
	return s
}

func truncateRunes(s string, max int) string {
	if max <= 0 || utf8.RuneCountInString(s) <= max {
		return s
	}
	r := []rune(s)
	if max <= 1 {
		return string(r[:max])
	}
	return string(r[:max-1]) + "…"
}
