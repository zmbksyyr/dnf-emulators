// [115US-NEW:gmlocal] 二开新增（上游基线无此文件）
// Command gmlocal 是本地独立 GM 工具：读取本地客户端 PVF/NPK 解析物品，
// 远程连接 5051 gmtool 的 admin 授权接口执行 GM 操作。
//
// 界面宿主：从根模块 internal/appui 提炼的精简 WebView2 宿主（gm 模块不能
// import 根模块 internal 包）。RPC 采用 clientlogin/launchergen 已验证稳定的
// 单通道方案：JS→Go 只走 window.__dfolRpc 的 method=jslog（msg 单字符串），
// Go→JS 用 Emit("rpc.result") 回执，绕开多字段 RPC 丢消息的问题。
package main

import (
	"encoding/json"
	"fmt"
	"io/fs"
	"net/url"
	"os"
	"path/filepath"
	"sync"
	"sync/atomic"
	"unsafe"

	webview2 "github.com/jchv/go-webview2"
	"golang.org/x/sys/windows"
)

type hostOptions struct {
	Title     string
	Width     uint
	Height    uint
	DataDir   string // WebView2 用户数据目录
	EntryURL  string // 已释放到磁盘的入口页 file:/// 地址
	OnClosing func()
}

type host struct {
	opts     hostOptions
	wvMu     sync.RWMutex
	wv       webview2.WebView
	frame    *frameless
	closed   atomic.Bool
	onClosed func()
}

// newHost 构造宿主（尚未创建窗口）。
func newHost(opts hostOptions) *host { return &host{opts: opts} }

// Frame 返回无边框窗口控制器（Run 之后才可用，可能为 nil）。
func (h *host) Frame() *frameless { return h.frame }

// Run 创建窗口并进入消息循环（阻塞）。
func (h *host) Run(bind func(raw string) string) error {
	wv := webview2.NewWithOptions(webview2.WebViewOptions{
		Debug:     false,
		AutoFocus: true,
		DataPath:  h.opts.DataDir,
		WindowOptions: webview2.WindowOptions{
			Title:  h.opts.Title,
			Width:  h.opts.Width,
			Height: h.opts.Height,
			Center: true,
		},
	})
	if wv == nil {
		showErrorBox(h.opts.Title,
			"无法创建界面窗口。\n\n可能缺少 Microsoft Edge WebView2 运行时。\n"+
				"请安装后重试：https://developer.microsoft.com/microsoft-edge/webview2/")
		return fmt.Errorf("WebView2 初始化失败")
	}
	h.wvMu.Lock()
	h.wv = wv
	h.wvMu.Unlock()

	if hwnd := windows.HWND(uintptr(wv.Window())); hwnd != 0 {
		frame, err := applyFrameless(hwnd)
		if err != nil {
			diag("无边框窗口应用失败，已降级为系统边框: %v", err)
		} else {
			h.frame = frame
			frame.SetOnClose(func() bool {
				if h.opts.OnClosing != nil {
					h.opts.OnClosing()
				}
				if h.onClosed != nil {
					h.onClosed()
				}
				return true
			})
		}
	}

	_ = wv.Bind("__dfolRpc", func(raw string) (string, error) {
		var req struct {
			ID     uint64 `json:"id"`
			Method string `json:"method"`
			Params struct {
				Msg string `json:"msg"`
			} `json:"params"`
		}
		if err := json.Unmarshal([]byte(raw), &req); err != nil {
			diag("RPC 解析失败: %v raw=%s", err, truncate(raw, 200))
			return "", fmt.Errorf("请求格式错误: %w", err)
		}
		if req.Method != "jslog" {
			// 与 clientlogin 的结论一致：多字段通道不可靠，出现即记日志排查
			diag("RPC 意外通道 method=%s id=%d raw=%s", req.Method, req.ID, truncate(raw, 200))
			return `{"ok":true}`, nil
		}
		return bind(req.Params.Msg), nil
	})

	wv.Navigate(h.opts.EntryURL)
	wv.Run()
	h.closed.Store(true)
	return nil
}

// Emit 向 UI 推送事件（可从任意 goroutine 调用）。
func (h *host) Emit(event string, payload any) {
	wv := func() webview2.WebView { h.wvMu.RLock(); defer h.wvMu.RUnlock(); return h.wv }()
	if wv == nil || h.closed.Load() {
		return
	}
	b, err := json.Marshal(struct {
		Event   string `json:"event"`
		Payload any    `json:"payload"`
	}{event, payload})
	if err != nil {
		return
	}
	script := "window.__dfol && window.__dfol.dispatch(" + string(b) + ")"
	wv.Dispatch(func() {
		if !h.closed.Load() {
			h.wvMu.RLock()
			w := h.wv
			h.wvMu.RUnlock()
			if w != nil {
				w.Eval(script)
			}
		}
	})
}

// extractUI 把内嵌 UI 释放到本地目录，返回入口页 file:/// 地址。
func extractUI(appDir string) (string, error) {
	dir := filepath.Join(appDir, "ui")
	if err := os.MkdirAll(dir, 0o755); err != nil {
		return "", err
	}
	err := fs.WalkDir(uiFS, "ui", func(path string, d fs.DirEntry, err error) error {
		if err != nil {
			return err
		}
		dst := filepath.Join(appDir, filepath.FromSlash(path))
		if d.IsDir() {
			return os.MkdirAll(dst, 0755)
		}
		raw, err := uiFS.ReadFile(path)
		if err != nil {
			return err
		}
		return os.WriteFile(dst, raw, 0644)
	})
	if err != nil {
		return "", err
	}

	u := url.URL{Scheme: "file", Path: filepath.ToSlash(filepath.Join(dir, "index.html"))}
	return u.String() + "?v=" + version, nil
}

func truncate(s string, n int) string {
	if len(s) <= n {
		return s
	}
	return s[:n] + "…"
}

func showErrorBox(title, text string) {
	u := windows.NewLazySystemDLL("user32.dll")
	p := u.NewProc("MessageBoxW")
	t, err1 := windows.UTF16PtrFromString(text)
	c, err2 := windows.UTF16PtrFromString(title)
	if err1 != nil || err2 != nil {
		return
	}
	_, _, _ = p.Call(0, uintptr(unsafe.Pointer(t)), uintptr(unsafe.Pointer(c)), 0x10)
}
