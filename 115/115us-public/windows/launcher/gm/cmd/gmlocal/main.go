// [115US-NEW:gmlocal] 二开新增（上游基线无此文件）
// Command gmlocal —— 本地独立 GM 工具（115US）。
//
// 功能：
//   - 读取本地客户端 Script.pvf + ImagePacks2，本地解析物品名/图标/详情（可缓存）
//   - 用户填写服务器 IP 与 5051 端口的 admin 授权密码后登录
//   - 账号查询/角色编辑/点券发放/密码修改/改名/邮件发放/仓库发放
//
// RPC：与 clientlogin 相同的单通道方案（jslog → rpc.result），绕开 WebView2
// 多字段 RPC 偶发丢消息的问题。
package main

import (
	"context"
	"embed"
	"encoding/json"
	"fmt"
	"net/url"
	"os"
	"path/filepath"
	"runtime"
	"strconv"
	"strings"
	"sync"
	"time"

	"golang.org/x/sys/windows"
)

const version = "2.0.4"

//go:embed ui
var uiFS embed.FS

var (
	app       *host
	resources = newLocalResources()
	remote    = newRemoteClient()
	appDir    string
	cfg       *appConfig
	handleMu  sync.Mutex
	folderMu  sync.Mutex
	logMu     sync.Mutex
	logFile   *os.File
)

func main() {
	exe, err := os.Executable()
	if err != nil {
		showErrorBox("GM 工具", "无法定位程序目录: "+err.Error())
		return
	}
	appDir = filepath.Dir(exe)
	setupDiag(appDir)
	diag("gmlocal %s 启动 pid=%d", version, os.Getpid())

	if lock, ok := acquireSingleInstance("Local\\DFO115US-GMLocal-Mutex"); !ok {
		diag("已有实例在运行，退出")
		showErrorBox("GM 工具", "GM 工具已在运行中。")
		return
	} else {
		defer func() {
			if lock != nil && lock.handle != 0 {
				_ = windows.CloseHandle(windows.Handle(lock.handle))
			}
		}()
	}

	cfg = loadConfig(appDir)
	resources.SetProgress(func(stage string, done, total int, label string) {
		app.Emit("progress", map[string]any{
			"stage": stage, "done": done, "total": total, "label": label,
		})
	})

	entry, err := extractUI(appDir)
	if err != nil {
		showErrorBox("GM 工具", "释放界面资源失败: "+err.Error())
		return
	}

	app = newHost(hostOptions{
		Title:    "DFO 115US GM 工具",
		Width:    1280,
		Height:   760,
		DataDir:  filepath.Join(os.Getenv("LOCALAPPDATA"), "DFO115US-GMLocal", "webview2"),
		EntryURL: entry,
		OnClosing: func() {
			diag("窗口关闭")
			fullResources.Stop()
		},
	})

	// 配置里已有客户端目录 → 启动即准备资源
	if cfg.ClientDir != "" {
		if err := validateClientDir(cfg.ClientDir); err == nil {
			resources.SetDir(cfg.ClientDir)
		} else {
			diag("配置的客户端目录无效: %v", err)
		}
	}

	defer func() { fullResources.Stop(); fullResources.Close() }()
	if err := app.Run(dispatch); err != nil {
		diag("宿主退出: %v", err)
	}
}

// ---------------------------------------------------------------------------
// 诊断日志（exe 同目录 gmlocal.log）
// ---------------------------------------------------------------------------

func setupDiag(dir string) {
	f, err := os.OpenFile(filepath.Join(dir, "gmlocal.log"), os.O_CREATE|os.O_APPEND|os.O_WRONLY, 0o644)
	if err != nil {
		return
	}
	logFile = f
}

func diag(format string, args ...any) {
	logMu.Lock()
	defer logMu.Unlock()
	if logFile == nil {
		return
	}
	msg := fmt.Sprintf(format, args...)
	fmt.Fprintf(logFile, "[%s] %s\n", time.Now().Format("2006-01-02 15:04:05.000"), msg)
	_ = logFile.Sync()
}

// ---------------------------------------------------------------------------
// RPC 分发（单通道 jslog）
// ---------------------------------------------------------------------------

// dispatch 处理一条 jslog 消息：`ui|<method>|<rid>|<json>`，返回同步回包 JSON。
func dispatch(msg string) string {
	parts := strings.SplitN(msg, "|", 4)
	if len(parts) != 4 {
		return rpcError("消息格式错误")
	}
	_, method, rid, payload := parts[0], parts[1], parts[2], parts[3]

	// 窗口操作同步执行；模态目录窗口交给独立 STA 线程。
	switch method {
	case "windowMinimize":
		if app.Frame() != nil {
			app.Frame().Minimize()
		}
		return `{"ok":true}`
	case "windowToggleMaximize":
		if app.Frame() != nil {
			app.Frame().ToggleMaximize()
			maximized, _, _ := procIsZoomed.Call(uintptr(app.Frame().HWND()))
			return mustJSON(map[string]any{"ok": true, "maximized": maximized != 0})
		}
		return `{"ok":true}`
	case "windowResize":
		var p struct {
			Edge string `json:"edge"`
		}
		if json.Unmarshal([]byte(payload), &p) != nil {
			return rpcError("窗口方向无效")
		}
		edges := map[string]uintptr{"left": htLeft, "right": htRight, "top": htTop, "bottom": htBottom, "topleft": htTopLeft, "topright": htTopRight, "bottomleft": htBottomLeft, "bottomright": htBottomRight}
		if edge, ok := edges[p.Edge]; ok && app.Frame() != nil {
			procReleaseCapture.Call()
			procSendMessageW.Call(uintptr(app.Frame().HWND()), wmNCLButtonDown, edge, 0)
		}
		return `{"ok":true}`
	case "windowClose":
		if app.Frame() != nil {
			app.Frame().Close()
		}
		return `{"ok":true}`
	case "windowDrag":
		if app.Frame() != nil {
			app.Frame().Drag()
		}
		return `{"ok":true}`
	case "pickFolder":
		if app.Frame() == nil {
			return `{"ok":false,"error":"窗口尚未就绪"}`
		}
		if !folderMu.TryLock() {
			return rpcError("目录选择窗口已打开，请先完成选择或取消")
		}
		hwnd := app.Frame().HWND()
		go func() {
			defer folderMu.Unlock()
			defer func() {
				if r := recover(); r != nil {
					diag("目录选择异常: %v", r)
					app.Emit("rpc.result", map[string]any{"id": rid, "error": "目录选择发生内部错误，可直接粘贴客户端路径"})
				}
			}()
			dir, cancel, err := pickFolder(hwnd, "选择 DFO 客户端目录")
			if err != nil {
				diag("目录选择失败: %v", err)
				app.Emit("rpc.result", map[string]any{"id": rid, "error": err.Error()})
				return
			}
			app.Emit("rpc.result", map[string]any{"id": rid, "result": map[string]any{"ok": true, "dir": dir, "cancelled": cancel}})
		}()
		return `{"ok":true}`
	}

	// 其余方法异步执行，结果经 rpc.result 回执
	params := map[string]any{}
	if payload != "" {
		if err := json.Unmarshal([]byte(payload), &params); err != nil {
			return rpcError("参数解析失败")
		}
	}
	ctx := context.Background()
	finish := func() {}
	if method == "gm.call" && str(params, "method") == "appearance.preview" {
		ctx, finish = previews.begin(str(params, "preview_id"))
	}
	if method == "gm.call" && str(params, "method") == "items" {
		ctx, finish = catalogReads.beginWithTimeout(str(params, "catalog_id"), 30*time.Second)
	}
	go func() {
		defer finish()
		defer func() {
			if r := recover(); r != nil {
				diag("RPC %s panic: %v", method, r)
				app.Emit("rpc.result", map[string]any{"id": rid, "error": "内部错误"})
			}
		}()
		started := time.Now()
		if method == "gm.call" {
			diag("GM请求 %s 入队", str(params, "method"))
		}
		result, err := handleContext(ctx, method, params)
		if method == "gm.call" {
			diag("GM请求 %s 完成 耗时=%s 成功=%t", str(params, "method"), time.Since(started).Round(time.Millisecond), err == nil)
		}
		if err != nil {
			diag("RPC %s 失败: %v", method, err)
			app.Emit("rpc.result", map[string]any{"id": rid, "error": err.Error()})
			return
		}
		app.Emit("rpc.result", map[string]any{"id": rid, "result": result})
	}()
	return `{"ok":true}`
}

func rpcError(text string) string {
	b, _ := json.Marshal(map[string]any{"ok": false, "error": text})
	return string(b)
}

func jsonEscape(s string) string {
	b, _ := json.Marshal(s)
	return string(b[1 : len(b)-1])
}

func errText(err error, fallback string) string {
	if err != nil && err.Error() != "" {
		return err.Error()
	}
	return fallback
}

func mustJSON(v any) string {
	b, err := json.Marshal(v)
	if err != nil {
		return `{"ok":false,"error":"序列化失败"}`
	}
	return string(b)
}

func str(m map[string]any, key string) string {
	if v, ok := m[key]; ok {
		switch t := v.(type) {
		case string:
			return strings.TrimSpace(t)
		case float64:
			return strconv.FormatFloat(t, 'f', -1, 64)
		}
	}
	return ""
}

func num(m map[string]any, key string) float64 {
	if v, ok := m[key]; ok {
		if f, ok := v.(float64); ok {
			return f
		}
	}
	return 0
}

// ---------------------------------------------------------------------------
// 各方法实现
// ---------------------------------------------------------------------------

func handle(method string, p map[string]any) (any, error) {
	return handleContext(context.Background(), method, p)
}

func handleContext(ctx context.Context, method string, p map[string]any) (any, error) {
	if method == "cancelPreview" {
		return map[string]any{"ok": true, "cancelled": previews.stop(str(p, "id"))}, nil
	}
	if method == "cancelCatalog" {
		return map[string]any{"ok": true, "cancelled": catalogReads.stop(str(p, "id"))}, nil
	}
	handleMu.Lock()
	defer handleMu.Unlock()
	if err := ctx.Err(); err != nil {
		if method == "gm.call" && str(p, "method") == "items" {
			return nil, catalogReadError(err)
		}
		return nil, previewError(err)
	}
	if operationMethod(method) {
		return remote.mutate(method, p)
	}
	switch method {
	case "gm.call":
		diag("GM请求 %s 开始执行", str(p, "method"))
		return fullGMContext(ctx, p)
	case "quickResources":
		resources.EnsureAsync()
		return map[string]any{"ok": true}, nil
	case "init":
		out := map[string]any{
			"version":   version,
			"logged_in": remote.loggedInOK(),
			"base":      remote.serverBase(),
			"config":    cfg,
			"resource":  resources.Status(),
			"os":        runtime.GOOS,
		}
		return out, nil

	case "setClientDir":
		dir := str(p, "dir")
		if err := validateClientDir(dir); err != nil {
			return nil, err
		}
		if err := resources.SetDir(dir); err != nil {
			return nil, err
		}
		cfg.ClientDir = dir
		if err := cfg.save(appDir); err != nil {
			return nil, err
		}
		fullResources.Close()
		return map[string]any{"ok": true, "resource": resources.Status()}, nil

	case "resourceStatus":
		return resources.Status(), nil

	case "rebuildCache":
		fullResources.Close()
		if err := os.RemoveAll(filepath.Join(appDir, "state", fullNamespace(), "resource-cache")); err != nil {
			return nil, fmt.Errorf("清理展示缓存失败：%w", err)
		}
		if err := resources.Invalidate(); err != nil {
			return nil, err
		}
		return map[string]any{"ok": true}, nil

	case "filters":
		return resources.Filters(), nil

	case "search":
		rarityAny, hasRarity := p["rarity"]
		filter := searchFilter{
			Q:        str(p, "q"),
			Type:     str(p, "type"),
			Slot:     str(p, "slot"),
			LevelMin: int(num(p, "level_min")),
			LevelMax: int(num(p, "level_max")),
			Limit:    int(num(p, "limit")),
			Offset:   int(num(p, "offset")),
		}
		if hasRarity {
			if rarityAny == nil {
				filter.Rarity = nil
			} else {
				v := int(rarityAny.(float64))
				filter.Rarity = &v
			}
		}
		return resources.Search(filter), nil

	case "itemDetail":
		id := uint64(num(p, "id"))
		return resources.Detail(uint32(id))

	case "icons":
		var ids []uint32
		if raw, ok := p["ids"].([]any); ok {
			for _, v := range raw {
				if f, ok := v.(float64); ok {
					ids = append(ids, uint32(f))
				}
			}
		}
		return resources.Icons(ids), nil

	case "login":
		fullResources.Close()
		addr := str(p, "addr")
		port := str(p, "port")
		username := str(p, "username")
		password, _ := p["password"].(string)
		if addr == "" {
			return nil, fmt.Errorf("请填写服务器 IP")
		}
		if port == "" {
			port = "5051"
		}
		scope, err := remote.login(addr, port, username, password)
		if err != nil {
			return nil, err
		}
		cfg.ServerAddr, cfg.Port, cfg.Username = addr, port, username
		cfg.RememberPassword = boolOf(p["remember"])
		if cfg.RememberPassword {
			cfg.Password = password
		} else {
			cfg.Password = ""
		}
		if err := cfg.save(appDir); err != nil {
			remote.logout()
			return nil, fmt.Errorf("保存配置失败: %w", err)
		}
		diag("登录成功 user=%s scope=%s", username, scope)
		return map[string]any{"ok": true, "username": username, "scope": scope, "base": remote.serverBase(), "config": cfg}, nil

	case "ping":
		base, err := url.Parse(remote.serverBase())
		if err != nil || base.Hostname() == "" {
			return nil, errNotLoggedIn
		}
		ms, err := pingTCP(base.Hostname(), base.Port())
		if err != nil {
			return nil, fmt.Errorf("连接失败: %w", err)
		}
		return map[string]any{"ms": ms}, nil

	case "logout":
		fullResources.Close()
		remote.logout()
		return map[string]any{"ok": true}, nil

	case "accountFind":
		acc, err := remote.accountFind(str(p, "username"))
		if err != nil {
			return nil, err
		}
		return acc, nil

	case "characters":
		chars, cera, err := remote.characters(uint64(num(p, "account_id")))
		if err != nil {
			return nil, err
		}
		for i := range chars {
			chars[i].ClassName = professionLabel(chars[i].Profession)
		}
		return map[string]any{"cera": cera, "characters": chars, "count": len(chars)}, nil

	case "newOperationID":
		id, err := newOperationID()
		return map[string]any{"id": id}, err
	case "history":
		id, err := integer(p, "account", 1, 9007199254740991)
		if err != nil {
			return nil, err
		}
		return remote.result("GET", fmt.Sprintf("/gm/api/history?account=%d", id), nil)
	case "mailList":
		id, err := integer(p, "account", 1, 9007199254740991)
		if err != nil {
			return nil, err
		}
		return remote.mailList(strconv.FormatUint(id, 10), str(p, "status"))
	case "connection":
		return map[string]any{"base": remote.serverBase(), "logged_in": remote.loggedInOK()}, nil
	case "openBackend":
		if !remote.loggedInOK() {
			return nil, errNotLoggedIn
		}
		verb, _ := windows.UTF16PtrFromString("open")
		target, err := windows.UTF16PtrFromString(remote.serverBase() + "/")
		if err != nil {
			return nil, err
		}
		if err := windows.ShellExecute(0, verb, target, nil, nil, windows.SW_SHOWNORMAL); err != nil {
			return nil, err
		}
		return map[string]any{"ok": true}, nil

	}
	return nil, fmt.Errorf("未知方法 %s", method)
}

func boolOf(v any) bool {
	b, _ := v.(bool)
	return b
}

// professionLabel 把职业号换成职业名（growtype_name_<n>）。
func professionLabel(profession int32) string {
	if s := resources.Label("growtype_name_" + strconv.Itoa(int(profession))); s != "" {
		return s
	}
	return fmt.Sprintf("职业 %d", profession)
}
