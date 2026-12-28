// [115US-NEW:clientlogin] 二开新增（上游基线无此文件）
// Command clientlogin 是 DFOplayer 客户端登录器。
//
// 面向联机玩家的轻量级登录器：输入账号密码 → 调 gmtool 的 /api/launcher/* 接口验证 →
// 拉起本地 DFO.exe 启动游戏。不管理服务端，只负责客户端登录。
//
// 用法：
//
//	clientlogin.exe
//
// 配置文件：与 exe 同目录的 clientlogin.json（可手动编辑，也可通过界面设置面板修改）。
// 开发者本机联调：勾「设置 → 其他 → 本地调试（开发者使用）」，落盘字段是 local_debug，
// 勾选期间所有网络目标（含 DFO.exe 的频道目录主机）改成 127.0.0.1，端口沿用分发渠道的端口。
//
// 依赖：
//   - gmtool 已运行在远程/本机的某个端口（默认 8090），提供 /api/launcher 系列接口。
//   - DFO.exe 与 Script.pvf 已放在指定目录（默认与登录器同目录）。
package main

import (
	"context"
	"crypto/sha256"
	"encoding/base64"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"io"
	"log"
	"os"
	"os/exec"
	"path/filepath"
	"runtime"
	"strconv"
	"strings"
	"sync"
	"time"

	"dfolauncher/internal/appui"
	"dfolauncher/internal/clientlogin"
	"dfolauncher/internal/win32"
)

const version = "1.1.1"

// ---------- 诊断日志（2026-10-18 排障引入：界面通道稳定后可移除） ----------
var (
	diagMu sync.Mutex
	diagF  *os.File
)

func diagOpen(exeDir string) {
	f, err := os.OpenFile(filepath.Join(exeDir, "clientlogin.log"), os.O_CREATE|os.O_APPEND|os.O_WRONLY, 0o644)
	if err != nil {
		return
	}
	diagF = f
	// 界面库（go-webview2）只走标准库日志。不把它接过来的话，WebView2 失败那句 HRESULT
	// 只进 stderr —— 而 windowsgui 子系统没有 stderr，现场最值钱的一行就这么丢了。
	log.SetOutput(f)
}

func diag(format string, args ...any) {
	line := time.Now().Format("2006-01-02 15:04:05.000") + " " + fmt.Sprintf(format, args...)
	diagMu.Lock()
	defer diagMu.Unlock()
	if diagF != nil {
		_, _ = diagF.WriteString(line + "\r\n")
		_ = diagF.Sync()
	}
	fmt.Fprintln(os.Stderr, line)
}

func validGame(path string) bool {
	if !filepath.IsAbs(path) || !strings.EqualFold(filepath.Base(path), "DFO.exe") {
		return false
	}
	for _, name := range []string{path, filepath.Join(filepath.Dir(path), "Script.pvf")} {
		if info, e := os.Stat(name); e != nil || info.IsDir() {
			return false
		}
	}
	return true
}

func main() {
	exe, err := os.Executable()
	if err != nil {
		fmt.Fprintln(os.Stderr, "无法定位自身路径：", err)
		os.Exit(1)
	}
	exeDir := filepath.Dir(exe)

	diagOpen(exeDir)
	diag("===== clientlogin v%s 启动 exe=%s", version, exe)

	// windowsgui 子系统下 panic 只往不存在的 stderr 写，玩家那边的表现就是"双击后一闪就没"，
	// 连一行日志都不留（2026-11-03 那次闪退正是这条路径）。这里把整条启动链兜住：
	// 先把堆栈落进 clientlogin.log，再弹窗，让人看得见到底出了什么事。
	defer func() {
		if r := recover(); r != nil {
			stack := make([]byte, 1<<16)
			n := runtime.Stack(stack, false)
			diag("PANIC: %v\n%s", r, stack[:n])
			appui.ShowError("DFOplayer 登录器",
				fmt.Sprintf("登录器异常退出。\n\n原因：%v\n\n详细信息已写入登录器同目录的 clientlogin.log。", r))
			os.Exit(1)
		}
	}()

	svc, err := clientlogin.NewService(exeDir)
	if err != nil {
		appui.ShowError("登录器配置", err.Error())
		return
	}
	client := ""
	if len(os.Args) == 3 && os.Args[1] == "--local-play" {
		client = os.Args[2]
	}
	if err := svc.PrepareStartup(client); err != nil {
		appui.ShowError("登录器配置", err.Error())
		return
	}

	// Do not attempt a client update in the launcher directory before a game is selected.
	if cfg, _ := svc.Snapshot(); !validGame(cfg.ClientPath) {
		folder, e := win32.PickFolder(0, "请选择包含 DFO.exe 和 Script.pvf 的客户端目录")
		if e != nil {
			appui.ShowError("选择客户端", e.Error())
			return
		}
		if folder == "" {
			return
		}
		path := filepath.Join(folder, "DFO.exe")
		if !validGame(path) {
			appui.ShowError("客户端不完整", "未找到 DFO.exe 或 Script.pvf，请重新选择。")
			return
		}
		if e = svc.SetClientPath(path); e != nil {
			appui.ShowError("保存客户端目录", e.Error())
			return
		}
	}
	app := appui.New(appui.Options{
		Title:     "DFOplayer 登录器",
		Width:     1280,
		Height:    720,
		WinWidth:  1280,
		WinHeight: 720,
		Debug:     false,
		AppDir:    filepath.Join(exeDir, "runtime-cache", version),
		UIVariant: appui.UiVariantClientLogin,
		OnClosing: func() { svc.CancelWardrobe() },
	})

	registerHandlers(app, svc, exeDir)
	diag("handlers 注册完成，进入消息循环")

	if err := app.Run(); err != nil {
		diag("界面异常退出: %v", err)
		appui.ShowError("登录器启动失败", err.Error()+"\n请确认登录器目录可写，且 WebView2 运行时已安装。")
		os.Exit(1)
	}
	diag("正常退出")
}

// registerHandlers 只注册一条 JS→Go 通道（与 launchergen 同款，2026-10-18 实测结论）：
//
// 走 window.__dfolRpc 的普通 RPC 里，携带多个参数字段的请求（login/register/setConfig）
// 会整条到不了宿主，而 method=jslog、params 只有一个字符串字段的通道从不丢。
// 因此界面所有调用都编码进 jslog：msg 形如 "ui|<method>|<rid>|<json载荷>"，
// 宿主按 method 分派，结果经 Emit("rpc.result") 回送（含异步回执，形状与 app.go 一致）。
//
// 线程约定：windowMinimize/windowClose 必须在 UI 线程执行，inline 处理
// （jslog 的 msgcb 本来就在 UI 线程）；其余方法可能走网络/磁盘，丢进 goroutine。
func registerHandlers(app *appui.App, svc *clientlogin.Service, exeDir string) {
	methods := map[string]func(json.RawMessage) (any, error){
		"wardrobe.cloud":  func(raw json.RawMessage) (any, error) { return svc.WardrobeCloud(context.Background(), raw) },
		"character.cloud": func(raw json.RawMessage) (any, error) { return svc.CharacterCloud(context.Background(), raw) },
		"wardrobe.local": func(raw json.RawMessage) (any, error) {
			return svc.WardrobeLocal(context.Background(), raw, func(message string) { app.Emit("wardrobe.progress", map[string]any{"message": message}) })
		},
		"wardrobe.cancel": func(json.RawMessage) (any, error) { svc.CancelWardrobe(); return map[string]bool{"ok": true}, nil },
		"init":            handleInit(app, svc),
		"info":            handleInfo(svc, exeDir),
		"login":           handleLogin(svc),
		"quickLocal": func(json.RawMessage) (any, error) {
			res, err := svc.QuickLocal()
			if err != nil {
				return nil, err
			}
			return map[string]any{"username": res.Username, "autoRegistered": res.AutoRegistered}, nil
		},
		"logout":    handleLogout(svc),
		"register":  handleRegister(svc),
		"startGame": handleStartGame(app, svc),
		"gameProcessStatus": func(json.RawMessage) (any, error) {
			return svc.GameProcessStatus(), nil
		},
		"setConfig":        handleSetConfig(svc),
		"ping":             handlePing(svc),
		"cdkCharacters":    handleCDKCharacters(svc),
		"cdkRedeem":        handleCDKRedeem(svc),
		"announcements":    handleAnnouncements(svc),
		"pvfCheck":         handlePVFCheck(svc),
		"pvfUpdate":        handlePVFUpdate(app, svc),
		"selfUpdateCheck":  handleSelfUpdateCheck(svc),
		"selfUpdate":       handleSelfUpdate(app, svc),
		"clientFilesCheck": handleClientFilesCheck(svc, exeDir),
		"clientFileUpdate": handleClientFileUpdate(app, svc, exeDir),
		"appSettings":      handleAppSettings(svc),
		"setAppSettings":   handleSetAppSettings(svc),
		"setServerAddress": func(raw json.RawMessage) (any, error) {
			var req struct {
				Address string `json:"address"`
			}
			if err := json.Unmarshal(raw, &req); err != nil {
				return nil, err
			}
			if err := svc.SetServerAddress(req.Address); err != nil {
				return nil, err
			}
			cfg, _ := svc.Snapshot()
			return map[string]any{"ok": true, "serverAddr": cfg.EffectiveServerAddr(), "channelAddr": cfg.ServerAddr, "serverAddrLocked": cfg.ServerAddrLocked, "localDebug": cfg.LocalDebug, "gamePort": cfg.GamePort}, nil
		},
		"windowMinimize":      handleWindow(app, svc, false),
		"windowClose":         handleWindow(app, svc, true),
		"windowMaximize":      handleWindowMaximize(app),
		"quit":                handleQuit(app),
		"windowDrag":          handleWindowDrag(app),
		"openUrl":             handleOpenURL(app),
		"bugReport":           handleBugReport(svc),
		"bugMyReports":        handleBugMyReports(svc),
		"uploadBugScreenshot": handleUploadBugScreenshot(svc),
	}
	// 这四个方法操作窗口，必须在 UI 线程（即 msgcb 调用栈）里执行；
	// 其中 windowDrag 会进入系统拖动模态循环，阻塞返回属正常行为。
	syncMethods := map[string]bool{"windowMinimize": true, "windowClose": true, "windowMaximize": true, "windowDrag": true, "quit": true}

	okReply := map[string]any{"ok": true}
	app.Handle("jslog", func(params json.RawMessage) (any, error) {
		var req struct {
			Msg string `json:"msg"`
		}
		if err := json.Unmarshal(params, &req); err != nil {
			return nil, err
		}
		parts := strings.SplitN(req.Msg, "|", 4)
		if len(parts) != 4 || parts[0] != "ui" {
			// 不带 ui| 前缀的按诊断日志记录
			diag("JS: %s", req.Msg)
			return okReply, nil
		}
		method, ridStr, payload := parts[1], parts[2], parts[3]
		rid, _ := strconv.ParseUint(ridStr, 10, 64)
		fn, ok := methods[method]
		if !ok {
			diag("RPC [%s] 未知方法 rid=%d", method, rid)
			emitResult(app, rid, nil, fmt.Errorf("未知方法 %s", method))
			return okReply, nil
		}
		diag("RPC [%s] 调用 rid=%d", method, rid)
		if syncMethods[method] {
			res, err := fn(json.RawMessage(payload))
			emitResult(app, rid, res, err)
		} else {
			go func() {
				res, err := fn(json.RawMessage(payload))
				emitResult(app, rid, res, err)
			}()
		}
		return okReply, nil
	})
}

// emitResult 把方法结果回执给界面（形状与 app.go 异步回执一致）。
func emitResult(app *appui.App, rid uint64, res any, err error) {
	reply := map[string]any{"id": rid}
	if err != nil {
		reply["error"] = err.Error()
	} else {
		reply["result"] = res
	}
	app.Emit("rpc.result", reply)
}

// ---------- 各方法的实现（签名统一为 func(json.RawMessage) (any, error)） ----------

// handleInit 返回初始状态。注意：Config 结构体的 JSON tag 是蛇形（落盘格式），
// 而 JS 侧统一用驼峰；这里显式转成驼峰 map，两种序列化约定互不泄漏。
func handleInit(app *appui.App, svc *clientlogin.Service) func(json.RawMessage) (any, error) {
	return func(json.RawMessage) (any, error) {
		cfg, _ := svc.Snapshot()
		autoClose, minimize, localDebug := svc.AppSettings()
		diag("登录器界面已就绪 local=%t", localDebug)
		return map[string]any{
			"config": map[string]any{
				// serverAddr 是**生效地址**（勾选本地调试时主机已是 127.0.0.1），
				// 界面拿它拼公告配图、做缓存标识，必须和真正连的地址一致；
				// channelAddr 是 DLL/JSON 渠道地址，只用于设置页提示文案。
				"serverAddr":       cfg.EffectiveServerAddr(),
				"channelAddr":      cfg.ServerAddr,
				"serverAddrLocked": cfg.ServerAddrLocked,
				"localDebug":       localDebug,
				"gamePort":         cfg.GamePort,
				"username":         cfg.Username,
				"rememberPassword": cfg.RememberPassword,
				"password":         cfg.Password,
				"clientPath":       cfg.ClientPath,
			},
			"appSettings": map[string]any{
				"autoCloseAfterLaunch": autoClose,
				"minimizeToTray":       minimize,
				"localDebug":           localDebug,
			},
			// bg 是内置雾神动态背景相对当前档位入口页的路径（clientlogin 档为 ../assets/live-bg.webm）。
			"bg":        app.LiveBG(),
			"version":   version,
			"playLocal": len(os.Args) == 3 && os.Args[1] == "--local-play" && os.Args[2] != "" && localDebug,
		}, nil
	}
}

// The portable server exposes the outer PVF through /pvf/check, without
// a build manifest. Cache only the display hash, never the launch check.
type displayPVFCache struct {
	mu   sync.Mutex
	path string
	file os.FileInfo
	sum  string
}

func (c *displayPVFCache) compare(path, expected string, hash func() string) any {
	if expected == "" {
		return nil
	}
	c.mu.Lock()
	defer c.mu.Unlock()
	st, err := os.Stat(path)
	if err != nil || !st.Mode().IsRegular() {
		return nil
	}
	if c.path != path || c.file == nil || !os.SameFile(st, c.file) || c.file.Size() != st.Size() || !c.file.ModTime().Equal(st.ModTime()) {
		sum := hash()
		if sum == "" {
			return nil
		}
		c.path, c.file, c.sum = path, st, sum
	}
	return strings.EqualFold(c.sum, expected)
}

// handleInfo 拉服务器状态/公告/PVF 校验。
func handleInfo(svc *clientlogin.Service, exeDir string) func(json.RawMessage) (any, error) {
	var localPVF displayPVFCache
	return func(json.RawMessage) (any, error) {
		info, err := svc.FetchInfo(context.Background())
		if err != nil {
			diag("RPC [info] 失败: %v", err)
			return nil, err
		}

		var pvfMatch any // nil means the server or local file supplied no usable hash.
		cfg, _ := svc.Snapshot()
		path := filepath.Join(filepath.Dir(cfg.ClientPath), "Script.pvf")
		if info.PVFSHA256 != "" {
			if sum, err := sha256File(path); err == nil {
				pvfMatch = strings.EqualFold(sum, info.PVFSHA256)
			}
		} else if cfg.Portable && cfg.LocalDebug {
			if rel, err := svc.FetchPVFCheck(context.Background()); err == nil {
				pvfMatch = localPVF.compare(path, rel.MD5, svc.LocalPVFMD5)
			}
		}
		diag("RPC [info] 成功 status=%s pvfMatch=%v", info.Status, pvfMatch)

		return map[string]any{
			"status":         info.Status,
			"serverTime":     info.ServerTime,
			"onlineCount":    info.OnlineCount,
			"pvfMatch":       pvfMatch,
			"announcement":   info.Announcement,
			"announcementAt": info.AnnouncementAt,
			"serverName":     info.ServerName,
		}, nil
	}
}

// handleLogin 登录并按需记住密码。
func handleLogin(svc *clientlogin.Service) func(json.RawMessage) (any, error) {
	return func(params json.RawMessage) (any, error) {
		var req struct {
			Username string `json:"username"`
			Password string `json:"password"`
			Remember bool   `json:"remember"`
		}
		if err := json.Unmarshal(params, &req); err != nil {
			return nil, err
		}
		res, err := svc.Login(context.Background(), req.Username, req.Password, req.Remember)
		if err != nil {
			diag("RPC [login] 失败 username=%q: %v", req.Username, err)
			return nil, err
		}
		diag("RPC [login] 成功 username=%q autoRegistered=%v", res.Username, res.AutoRegistered)
		return map[string]any{
			"username":       res.Username,
			"accountId":      res.AccountID,
			"autoRegistered": res.AutoRegistered,
		}, nil
	}
}

// handleLogout 清登录态。
func handleLogout(svc *clientlogin.Service) func(json.RawMessage) (any, error) {
	return func(json.RawMessage) (any, error) {
		svc.Logout()
		return map[string]any{"ok": true}, nil
	}
}

// handleRegister 显式注册。
func handleRegister(svc *clientlogin.Service) func(json.RawMessage) (any, error) {
	return func(params json.RawMessage) (any, error) {
		var req struct {
			Username string `json:"username"`
			Password string `json:"password"`
		}
		if err := json.Unmarshal(params, &req); err != nil {
			return nil, err
		}
		diag("RPC [register] username=%q", req.Username)
		res, err := svc.Register(context.Background(), req.Username, req.Password)
		if err != nil {
			diag("RPC [register] 失败: %v", err)
			return nil, err
		}
		diag("RPC [register] 成功 username=%q accountId=%d", res.Username, res.AccountID)
		return map[string]any{
			"username":  res.Username,
			"accountId": res.AccountID,
		}, nil
	}
}

// handleStartGame 带 payload 拉起 DFO.exe（不记录登录票据）。
// 启动前按 5051 后台的三条强制校验策略依次拦截（2026-10-20 新增，均可独立关闭）：
//  1. 登录器版本：force_update 开启且版本与服务器不一致 → 拦截，必须先自更新；
//  2. PVF 版本：force_check 开启且本地 Script.pvf 与服务器不一致 → 拦截，必须先更新；
//  3. 客户端文件：force 开启且受控文件 MD5 与服务器基准不一致 → 拦截，提示修复。
//
// 服务器不可达时全部 fail-open（无法判定是否篡改/过时），仅记日志不拦截。
// 「其他」里开启「启动后自动关闭」时，拉起成功后 3 秒自动关闭登录器。
func handleStartGame(app *appui.App, svc *clientlogin.Service) func(json.RawMessage) (any, error) {
	return func(json.RawMessage) (any, error) {
		// 1) 登录器版本强制校验：版本落后且 5051 开了强制 → 拦截
		if rel, err := svc.FetchSelfUpdate(context.Background()); err != nil {
			diag("RPC [startGame] 登录器版本校验跳过（服务器不可达）: %v", err)
		} else if rel.Force && rel.Version != "" && rel.Version != version {
			diag("RPC [startGame] 拦截启动：登录器版本过旧 local=%s server=%s", version, rel.Version)
			return nil, fmt.Errorf("登录器版本过旧（当前 v%s，服务器 v%s），请先在「版本」页更新登录器后再启动游戏", version, rel.Version)
		}

		// 2) PVF 强制校验：本地与服务器不一致且 5051 开了强制 → 拦截
		if rel, err := svc.FetchPVFCheck(context.Background()); err != nil {
			diag("RPC [startGame] PVF 校验跳过（服务器不可达）: %v", err)
		} else if rel.Force && rel.MD5 != "" {
			local := svc.LocalPVFMD5()
			if local == "" || !strings.EqualFold(local, rel.MD5) {
				diag("RPC [startGame] 拦截启动：PVF 与服务器不一致 local=%s server=%s", local, rel.MD5)
				return nil, fmt.Errorf("游戏 PVF 不是最新版本，请先更新 PVF 后再启动游戏")
			}
		}

		// 3) 客户端文件完整性校验：受控文件 MD5 与服务器基准比对
		cfg, _ := svc.Snapshot()
		clientDir := svc.ExeDir()
		if p := strings.TrimSpace(cfg.ClientPath); p != "" {
			clientDir = filepath.Dir(p)
		}
		results, filesForce, cerr := svc.CheckClientFiles(context.Background(), clientDir)
		if cerr != nil {
			// 服务器不可达时不拦截（无法判定是否篡改），仅记日志
			diag("RPC [startGame] 客户端文件校验跳过（服务器不可达）: %v", cerr)
		} else {
			var tampered []string
			for _, r := range results {
				if !r.Match {
					tampered = append(tampered, r.Path)
				}
			}
			if len(tampered) > 0 && filesForce {
				diag("RPC [startGame] 拦截启动：%d 个客户端文件与服务器基准不一致", len(tampered))
				return nil, fmt.Errorf("客户端文件校验未通过（%d 个文件异常：%s），请先修复后再启动游戏", len(tampered), strings.Join(tampered, "、"))
			}
			if len(tampered) > 0 {
				diag("RPC [startGame] %d 个客户端文件不一致，但 5051 未开强制校验，放行", len(tampered))
			}
		}

		_, pid, err := svc.StartGame()
		if err != nil {
			diag("RPC [startGame] 失败: %v", err)
			return nil, err
		}
		diag("RPC [startGame] 成功 pid=%d", pid)
		if autoClose, _, _ := svc.AppSettings(); autoClose {
			go func() {
				time.Sleep(3 * time.Second)
				app.CloseWindow()
			}()
		}
		return map[string]any{"ok": true}, nil
	}
}

// handleSetConfig 保存服务器地址 / 游戏端口 / 客户端路径。
func handleSetConfig(svc *clientlogin.Service) func(json.RawMessage) (any, error) {
	return func(params json.RawMessage) (any, error) {
		var req struct {
			ServerAddr string `json:"serverAddr"`
			GamePort   string `json:"gamePort"`
			ClientPath string `json:"clientPath"`
		}
		if err := json.Unmarshal(params, &req); err != nil {
			return nil, err
		}
		if req.ServerAddr != "" {
			if err := svc.SetServerAddr(req.ServerAddr); err != nil {
				return nil, err
			}
		}
		if req.GamePort != "" {
			if err := svc.SetGamePort(req.GamePort); err != nil {
				return nil, err
			}
		}
		if req.ClientPath != "" {
			if err := svc.SetClientPath(req.ClientPath); err != nil {
				return nil, err
			}
		}
		return map[string]any{"ok": true}, nil
	}
}

// handlePing 测量到服务器的 TCP 连接 RTT（顶栏"延迟" chip）。
func handlePing(svc *clientlogin.Service) func(json.RawMessage) (any, error) {
	return func(json.RawMessage) (any, error) {
		ms, err := svc.Ping(context.Background())
		if err != nil {
			return nil, err
		}
		return map[string]any{"rttMs": ms}, nil
	}
}

// handleCDKCharacters 拉当前登录账号的角色列表（CDK 兑换面板）。
func handleCDKCharacters(svc *clientlogin.Service) func(json.RawMessage) (any, error) {
	return func(json.RawMessage) (any, error) {
		chars, err := svc.CDKCharacters(context.Background())
		if err != nil {
			diag("RPC [cdkCharacters] 失败: %v", err)
			return nil, err
		}
		return map[string]any{"characters": chars}, nil
	}
}

// handleCDKRedeem 兑换 CDK 到指定角色。
func handleCDKRedeem(svc *clientlogin.Service) func(json.RawMessage) (any, error) {
	return func(params json.RawMessage) (any, error) {
		var req struct {
			Code        string `json:"code"`
			CharacterID int64  `json:"characterId"`
		}
		if err := json.Unmarshal(params, &req); err != nil {
			return nil, err
		}
		res, err := svc.CDKRedeem(context.Background(), req.Code, req.CharacterID)
		if err != nil {
			diag("RPC [cdkRedeem] 失败: %v", err)
			return nil, err
		}
		diag("RPC [cdkRedeem] 成功 character=%q rewards=%v", res.Character, res.Rewards)
		return map[string]any{"character": res.Character, "message": res.Message, "rewards": res.Rewards}, nil
	}
}

// handleAnnouncements 拉公告列表（新版公告页 + 首页迷你列表）。
func handleAnnouncements(svc *clientlogin.Service) func(json.RawMessage) (any, error) {
	return func(json.RawMessage) (any, error) {
		list, err := svc.FetchAnnouncements(context.Background())
		if err != nil {
			diag("RPC [announcements] 失败: %v", err)
			return nil, err
		}
		if list == nil {
			list = []clientlogin.Announcement{}
		}
		return map[string]any{"announcements": list}, nil
	}
}

// handlePVFCheck 拉 PVF 线上版本并与本地 Script.pvf 比对，返回是否已是最新。
func handlePVFCheck(svc *clientlogin.Service) func(json.RawMessage) (any, error) {
	return func(json.RawMessage) (any, error) {
		rel, err := svc.FetchPVFCheck(context.Background())
		if err != nil {
			diag("RPC [pvfCheck] 失败: %v", err)
			return nil, err
		}
		local := svc.LocalPVFMD5()
		match := rel.MD5 != "" && local != "" && strings.EqualFold(local, rel.MD5)
		diag("RPC [pvfCheck] version=%s match=%v force=%v", rel.Version, match, rel.Force)
		return map[string]any{
			"version":  rel.Version,
			"md5":      rel.MD5,
			"size":     rel.Size,
			"source":   rel.Source,
			"localMd5": local,
			"match":    match,
			"force":    rel.Force,
		}, nil
	}
}

// handlePVFUpdate 按 5051 后台配置的下载来源拉取 PVF 并替换本地 Script.pvf。
// 进度经 pvf.progress 事件回推（{pct, downloaded, total}）。玩家侧无任何选项。
func handlePVFUpdate(app *appui.App, svc *clientlogin.Service) func(json.RawMessage) (any, error) {
	return func(json.RawMessage) (any, error) {
		ctx := context.Background()
		rel, err := svc.FetchPVFCheck(ctx)
		if err != nil {
			diag("RPC [pvfUpdate] 取版本失败: %v", err)
			return nil, err
		}
		if strings.TrimSpace(rel.URL) == "" {
			return nil, fmt.Errorf("服务端未配置 PVF 下载地址")
		}
		progress := func(pct float64, downloaded, total int64) {
			app.Emit("pvf.progress", map[string]any{"pct": pct, "downloaded": downloaded, "total": total})
		}
		if err := svc.UpdatePVF(ctx, rel.URL, rel.MD5, progress); err != nil {
			diag("RPC [pvfUpdate] 失败: %v", err)
			return nil, err
		}
		diag("RPC [pvfUpdate] 成功 version=%s", rel.Version)
		return map[string]any{"ok": true, "version": rel.Version}, nil
	}
}

// handleSelfUpdateCheck 拉登录器线上版本并与当前版本比对。
func handleSelfUpdateCheck(svc *clientlogin.Service) func(json.RawMessage) (any, error) {
	return func(json.RawMessage) (any, error) {
		rel, err := svc.FetchSelfUpdate(context.Background())
		if err != nil {
			diag("RPC [selfUpdateCheck] 失败: %v", err)
			return nil, err
		}
		hasUpdate := rel.Version != "" && rel.Version != version
		return map[string]any{
			"version":   rel.Version,
			"md5":       rel.MD5,
			"size":      rel.Size,
			"notes":     rel.Notes,
			"current":   version,
			"hasUpdate": hasUpdate,
			"force":     rel.Force,
		}, nil
	}
}

// handleSelfUpdate 下载新版登录器并拉起自更新批处理（等本进程退出后替换并重启）。
// 进度经 selfupdate.progress 事件回推。下载成功后界面应关闭窗口让批处理接管。
func handleSelfUpdate(app *appui.App, svc *clientlogin.Service) func(json.RawMessage) (any, error) {
	return func(json.RawMessage) (any, error) {
		ctx := context.Background()
		rel, err := svc.FetchSelfUpdate(ctx)
		if err != nil {
			return nil, err
		}
		if strings.TrimSpace(rel.Version) == "" {
			return nil, fmt.Errorf("服务端未发布登录器新版本")
		}
		progress := func(pct float64, downloaded, total int64) {
			app.Emit("selfupdate.progress", map[string]any{"pct": pct, "downloaded": downloaded, "total": total})
		}
		// 下载渠道：custom 渠道用服务端下发的完整 URL，server 渠道回退到内置相对路径
		url := strings.TrimSpace(rel.URL)
		if url == "" {
			url = "/api/launcher/self-update/download"
		}
		if err := svc.SelfUpdateDownload(ctx, url, rel.MD5, progress); err != nil {
			diag("RPC [selfUpdate] 失败: %v", err)
			return nil, err
		}
		diag("RPC [selfUpdate] 已下载 v%s，等待进程退出后安装", rel.Version)
		return map[string]any{"ok": true, "version": rel.Version}, nil
	}
}

// handleClientFilesCheck 比对本地客户端文件与服务器基准 MD5，返回每条校验结果。
// 客户端目录取 cfg.ClientPath 所在目录（DFO.exe 同级）。
func handleClientFilesCheck(svc *clientlogin.Service, exeDir string) func(json.RawMessage) (any, error) {
	return func(json.RawMessage) (any, error) {
		cfg, _ := svc.Snapshot()
		clientDir := exeDir
		if p := strings.TrimSpace(cfg.ClientPath); p != "" {
			clientDir = filepath.Dir(p)
		}
		results, force, err := svc.CheckClientFiles(context.Background(), clientDir)
		if err != nil {
			diag("RPC [clientFilesCheck] 失败: %v", err)
			return nil, err
		}
		var mismatch int
		for _, r := range results {
			if !r.Match {
				mismatch++
			}
		}
		diag("RPC [clientFilesCheck] 完成 total=%d mismatch=%d force=%v", len(results), mismatch, force)
		return map[string]any{
			"files":    results,
			"mismatch": mismatch,
			"force":    force,
		}, nil
	}
}

// handleClientFileUpdate 下载指定受控文件的基准版本并覆盖本地。
// 进度经 clientfile.progress 事件回推（{path, pct, downloaded, total}）。
func handleClientFileUpdate(app *appui.App, svc *clientlogin.Service, exeDir string) func(json.RawMessage) (any, error) {
	return func(params json.RawMessage) (any, error) {
		var req struct {
			Path string `json:"path"`
		}
		if err := json.Unmarshal(params, &req); err != nil {
			return nil, err
		}
		rel := strings.TrimSpace(req.Path)
		if rel == "" {
			return nil, fmt.Errorf("缺少文件路径")
		}
		// 先拿到基准 MD5
		baseline, _, err := svc.FetchClientFilesCheck(context.Background())
		if err != nil {
			return nil, err
		}
		var expectMD5 string
		for _, f := range baseline {
			if strings.EqualFold(f.Path, rel) {
				expectMD5 = f.MD5
				break
			}
		}
		if expectMD5 == "" {
			return nil, fmt.Errorf("服务器未托管该文件的基准版本：%s", rel)
		}
		cfg, _ := svc.Snapshot()
		clientDir := exeDir
		if p := strings.TrimSpace(cfg.ClientPath); p != "" {
			clientDir = filepath.Dir(p)
		}
		progress := func(pct float64, downloaded, total int64) {
			app.Emit("clientfile.progress", map[string]any{
				"path": rel, "pct": pct, "downloaded": downloaded, "total": total,
			})
		}
		if err := svc.UpdateClientFile(context.Background(), clientDir, rel, expectMD5, progress); err != nil {
			diag("RPC [clientFileUpdate] 失败 path=%s: %v", rel, err)
			return nil, err
		}
		diag("RPC [clientFileUpdate] 成功 path=%s", rel)
		return map[string]any{"ok": true, "path": rel}, nil
	}
}

// handleAppSettings 返回「设置 → 其他」三个开关。
func handleAppSettings(svc *clientlogin.Service) func(json.RawMessage) (any, error) {
	return func(json.RawMessage) (any, error) {
		autoClose, minimize, localDebug := svc.AppSettings()
		return map[string]any{"autoCloseAfterLaunch": autoClose, "minimizeToTray": minimize, "localDebug": localDebug}, nil
	}
}

// handleSetAppSettings 保存「设置 → 其他」三个开关。
// 回执带上生效地址与渠道地址：勾选/取消本地调试后界面要用它立刻刷新顶栏与配图基址，
// 不需要玩家重启登录器才能看到切换结果。
func handleSetAppSettings(svc *clientlogin.Service) func(json.RawMessage) (any, error) {
	return func(params json.RawMessage) (any, error) {
		var req struct {
			AutoCloseAfterLaunch bool `json:"autoCloseAfterLaunch"`
			MinimizeToTray       bool `json:"minimizeToTray"`
			LocalDebug           bool `json:"localDebug"`
		}
		if err := json.Unmarshal(params, &req); err != nil {
			return nil, err
		}
		before := svc.EffectiveAddr()
		if err := svc.SetAppSettings(req.AutoCloseAfterLaunch, req.MinimizeToTray, req.LocalDebug); err != nil {
			return nil, err
		}
		after := svc.EffectiveAddr()
		diag("RPC [setAppSettings] autoClose=%v minimizeToTray=%v localDebug=%v addr=%s→%s",
			req.AutoCloseAfterLaunch, req.MinimizeToTray, req.LocalDebug, before, after)
		cfg, _ := svc.Snapshot()
		return map[string]any{
			"ok":         true,
			"serverAddr": after,
			"changed":    before != after,
			"config": map[string]any{
				"serverAddr":       after,
				"channelAddr":      cfg.ServerAddr,
				"serverAddrLocked": cfg.ServerAddrLocked,
				"localDebug":       req.LocalDebug,
				"gamePort":         cfg.GamePort,
			},
		}, nil
	}
}

// handleWindow 窗口最小化/关闭。
// 点关闭时若「其他」里开了「关闭时最小化到系统托盘」，则改为最小化（本宿主暂无托盘图标，
// 最小化到任务栏，用户可随时从任务栏还原后再关闭）；否则正常退出。
func handleWindow(app *appui.App, svc *clientlogin.Service, close bool) func(json.RawMessage) (any, error) {
	return func(json.RawMessage) (any, error) {
		f := app.Frame()
		if f == nil {
			return map[string]any{"ok": true}, nil
		}
		if close {
			if _, minimize, _ := svc.AppSettings(); minimize {
				f.Minimize()
			} else {
				f.Close()
			}
		} else {
			f.Minimize()
		}
		return map[string]any{"ok": true}, nil
	}
}

// handleWindowMaximize 窗口最大化/还原切换（低分辨率玩家组件显示不全时一键撑满工作区）。
// 返回切换后是否最大化，供界面切换按钮图标。
func handleWindowMaximize(app *appui.App) func(json.RawMessage) (any, error) {
	return func(json.RawMessage) (any, error) {
		if f := app.Frame(); f != nil {
			return map[string]any{"maximized": f.ToggleMaximize()}, nil
		}
		return map[string]any{"maximized": false}, nil
	}
}

// handleQuit 无条件退出（用于自更新重启：必须真正退出进程，让自更新批处理接管，
// 不受「关闭时最小化」设置影响）。
func handleQuit(app *appui.App) func(json.RawMessage) (any, error) {
	return func(json.RawMessage) (any, error) {
		if f := app.Frame(); f != nil {
			f.Close()
		}
		return map[string]any{"ok": true}, nil
	}
}

// handleWindowDrag 标题栏拖动：进入系统拖动模态循环（ReleaseCapture + WM_NCLBUTTONDOWN）。
// WebView2 不支持 CSS 的 -webkit-app-region，拖动必须由 JS mousedown 触发到这里。
func handleWindowDrag(app *appui.App) func(json.RawMessage) (any, error) {
	return func(json.RawMessage) (any, error) {
		if f := app.Frame(); f != nil {
			f.Drag()
		}
		return map[string]any{"ok": true}, nil
	}
}

// handleOpenURL 用系统默认浏览器打开公告里的链接。
// 公告富文本允许放链接，但绝不能让链接在登录器窗口里导航（会把 UI 顶掉），所以由 JS 拦截后走这里。
// 只放行 http/https，避免公告被塞入 file:// 之类的本地地址而拉起本机程序。
func handleOpenURL(*appui.App) func(json.RawMessage) (any, error) {
	return func(raw json.RawMessage) (any, error) {
		var req struct {
			URL string `json:"url"`
		}
		if err := json.Unmarshal(raw, &req); err != nil {
			return nil, fmt.Errorf("参数解析失败：%w", err)
		}
		u := strings.TrimSpace(req.URL)
		lower := strings.ToLower(u)
		if !strings.HasPrefix(lower, "http://") && !strings.HasPrefix(lower, "https://") {
			return nil, fmt.Errorf("仅支持 http/https 链接")
		}
		if runtime.GOOS != "windows" {
			return nil, fmt.Errorf("当前系统不支持外部打开链接")
		}
		go func() {
			if err := exec.Command("rundll32", "url.dll,FileProtocolHandler", u).Start(); err != nil {
				diag("openUrl 失败: %v", err)
			}
		}()
		return map[string]any{"ok": true}, nil
	}
}

// handleBugReport 提交 Bug 反馈（账号化：需登录态，必带出问题的角色）。
func handleBugReport(svc *clientlogin.Service) func(json.RawMessage) (any, error) {
	return func(raw json.RawMessage) (any, error) {
		var req struct {
			Character  string `json:"character"`
			Title      string `json:"title"`
			Category   string `json:"category"`
			Severity   string `json:"severity"`
			Body       string `json:"body"`
			Screenshot string `json:"screenshot"`
		}
		if err := json.Unmarshal(raw, &req); err != nil {
			return nil, err
		}
		res, err := svc.SubmitBugReport(context.Background(), req.Character, req.Title, req.Category, req.Severity, req.Body, req.Screenshot)
		if err != nil {
			diag("RPC [bugReport] 失败: %v", err)
			return nil, err
		}
		diag("RPC [bugReport] 成功 id=%d", res.ID)
		return map[string]any{"id": res.ID, "message": res.Message}, nil
	}
}

// handleBugMyReports 拉当前账号自己的反馈处理结果（「我的反馈」列表数据源）。
func handleBugMyReports(svc *clientlogin.Service) func(json.RawMessage) (any, error) {
	return func(json.RawMessage) (any, error) {
		items, err := svc.MyBugReports(context.Background())
		if err != nil {
			diag("RPC [bugMyReports] 失败: %v", err)
			return nil, err
		}
		if items == nil {
			items = []clientlogin.BugReportItem{}
		}
		return map[string]any{"items": items}, nil
	}
}

// handleUploadBugScreenshot 上传截图（base64）。
func handleUploadBugScreenshot(svc *clientlogin.Service) func(json.RawMessage) (any, error) {
	return func(raw json.RawMessage) (any, error) {
		var req struct {
			Filename string `json:"filename"`
			Data     string `json:"data"`
		}
		if err := json.Unmarshal(raw, &req); err != nil {
			return nil, err
		}
		dataStr := req.Data
		if idx := strings.Index(dataStr, ","); idx >= 0 {
			dataStr = dataStr[idx+1:]
		}
		data, err := base64.StdEncoding.DecodeString(dataStr)
		if err != nil {
			return nil, fmt.Errorf("图片数据解码失败：%w", err)
		}
		if len(data) == 0 {
			return nil, fmt.Errorf("图片数据为空")
		}
		if len(data) > 1<<20 {
			return nil, fmt.Errorf("图片超过 1MB")
		}
		res, err := svc.UploadBugScreenshot(context.Background(), req.Filename, data)
		if err != nil {
			diag("RPC [uploadBugScreenshot] 失败: %v", err)
			return nil, err
		}
		diag("RPC [uploadBugScreenshot] 成功 file=%s", res.File)
		return map[string]any{"url": res.URL, "file": res.File, "size": res.Size}, nil
	}
}

// sha256File 计算文件 SHA256（用于 PVF 校验）。
func sha256File(path string) (string, error) {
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
