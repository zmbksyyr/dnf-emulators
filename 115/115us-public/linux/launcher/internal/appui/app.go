// Package appui 负责启动器的界面宿主：
// 释放内嵌 UI 到本地目录、创建 WebView2 窗口、应用无边框样式、
// 注册 JS ↔ Go 的 RPC 桥与事件推送通道。
//
// 设计文档参考：§5.4（UI 通信协议）、§6.4（无边框窗口）。
package appui

import (
	"encoding/json"
	"fmt"
	"io/fs"
	"os"
	"sync"
	"sync/atomic"
	"time"
	"unsafe"

	webview2 "github.com/jchv/go-webview2"
	"golang.org/x/sys/windows"

	"dfolauncher/internal/logbus"
	"dfolauncher/internal/win32"
)

// Handler 处理一个 RPC 方法调用。
type Handler func(params json.RawMessage) (any, error)

// Options 是启动参数。
type Options struct {
	// WorkAreaFraction 非零时按当前显示器工作区比例设置初始宽高。
	WorkAreaFraction float64
	// Page 选择窗口初始工作区；留空打开启动器主页。
	Page   string
	Title  string
	Width  uint
	Height uint
	// WinWidth / WinHeight / WinMaximized 为记忆的窗口状态（0/false 表示使用默认值）。
	WinWidth     uint
	WinHeight    uint
	WinMaximized bool
	// OnClosing 在守卫放行、窗口即将关闭时调用（用于保存窗口状态等收尾工作）。
	OnClosing func()
	Debug     bool
	AppDir    string // 例如 %LOCALAPPDATA%\DFO115US
	Log       *logbus.Bus
	// >>> [115US-MOD:appui-variants] UI树档位
	// UIVariant 选择打开哪一棵界面树（"simple" 简洁版 / "intuitive" 直观版）。
	// 留空或未知值按简洁版处理 —— 已装机器的默认界面不该被升级换掉。
	UIVariant string
	// <<< [115US-MOD:appui-variants]
}

// App 是界面应用实例。
type App struct {
	opts Options
	// wv 由 Run 在主线程赋值，而 Emit 会从后台 goroutine 读（日志 sink 在 Run 之前就接上了）。
	// 必须加锁：接口值被撕裂读会变成 nil 解引用 → Dispatch panic，而 goroutine 里的 panic 没有 recover，
	// 表现是启动器毫无预兆地消失（2026-10-04 审计）。
	wvMu         sync.RWMutex
	wv           webview2.WebView
	frame        *win32.Frameless
	handlers     map[string]Handler
	asyncMethods map[string]bool
	closed       atomic.Bool
	mu           sync.RWMutex
	uiDir        string
	liveBG       string
	closeGuard   func() bool
	// >>> [115US-MOD:appui-variants] UI树档位
	// uiVariant 与 pageHash 一起决定入口地址；切换档位会改前者并重发 Navigate，
	// 而这两个字段会被后台 goroutine（RPC 处理、Emit）读到，所以走 a.mu。
	uiVariant string
	pageHash  string
}

// 内嵌资源里并存四棵界面树：
//   - ui\                简洁版（默认档），启动器主页
//   - ui\intuitive\      直观版（合并进来的上游那套）
//   - ui\clientlogin\    DFOplayer 客户端登录器（独立 exe 用，见 cmd/clientlogin）
//   - ui\launchergen\    登录器分发配置生成器（服主后台，见 cmd/launchergen）
// 档位取值与 internal/config 的那两个常量字面量一致（那边是落盘的设置值，这边是按它拼路径）。
const (
	UiVariantSimple      = "simple"
	UiVariantIntuitive   = "intuitive"
	UiVariantClientLogin = "clientlogin"
	UiVariantLauncherGen = "launchergen"
	// intuitiveDir / clientLoginDir / launcherGenDir 是各树相对 ui 根的子目录名。
	intuitiveDir   = "intuitive"
	clientLoginDir = "clientlogin"
	launcherGenDir = "launchergen"
)

// normalizeVariant 把任意输入收敛成四档之一，未知值回落简洁版。
func normalizeVariant(v string) string {
	switch v {
	case UiVariantIntuitive:
		return UiVariantIntuitive
	case UiVariantClientLogin:
		return UiVariantClientLogin
	case UiVariantLauncherGen:
		return UiVariantLauncherGen
	}
	return UiVariantSimple
}

// entryRel 返回这一档要加载的入口文件（相对内嵌 ui 目录）。
func entryRel(variant string) string {
	switch normalizeVariant(variant) {
	case UiVariantIntuitive:
		return intuitiveDir + "/index.html"
	case UiVariantClientLogin:
		return clientLoginDir + "/index.html"
	case UiVariantLauncherGen:
		return launcherGenDir + "/index.html"
	}
	return "index.html"
}

// liveBGRelFor 把内置动态背景换成「从这一档的入口页看过去」的相对路径。
//
// 素材只释放一份（二十多 MB，拷两份是白占盘），而直观版/登录器/生成器那几页住在子目录里，
// 所以要往上退一层；简洁版那一页还在原位，返回值与升级前逐字节相同。
func liveBGRelFor(variant, rel string) string {
	if rel == "" {
		return ""
	}
	switch normalizeVariant(variant) {
	case UiVariantIntuitive, UiVariantClientLogin, UiVariantLauncherGen:
		return "../" + rel
	}
	return rel
	// <<< [115US-MOD:appui-variants]
}

// New 构造应用（尚未创建窗口）。
func New(opts Options) *App {
	// >>> [115US-MOD:appui-variants] UI树档位
	return &App{
		opts:         opts,
		handlers:     map[string]Handler{},
		asyncMethods: map[string]bool{},
		uiVariant:    normalizeVariant(opts.UIVariant),
	}
	// <<< [115US-MOD:appui-variants]
}

// SetCloseGuard 注册关闭前守卫：返回 false 可阻止本次关闭。
func (a *App) SetCloseGuard(fn func() bool) { a.closeGuard = fn }

// CloseWindow 请求关闭窗口（仍会再次经过 closeGuard，除非守卫已放行）。
func (a *App) CloseWindow() {
	if a.frame != nil {
		a.frame.Close()
	}
}

// Handle 注册一个 RPC 方法。
func (a *App) Handle(method string, h Handler) {
	a.mu.Lock()
	a.handlers[method] = h
	a.mu.Unlock()
}

// HandleAsync 将耗时业务移出窗口消息线程，完成后通过事件回送原请求结果。
// 拖动、关闭等窗口操作仍使用 Handle，保留原线程约束。
func (a *App) HandleAsync(method string, h Handler) {
	a.mu.Lock()
	defer a.mu.Unlock()
	a.handlers[method] = h
	a.asyncMethods[method] = true
}

func (a *App) handler(method string) (Handler, bool) {
	a.mu.RLock()
	defer a.mu.RUnlock()
	h, ok := a.handlers[method]
	return h, ok
}

// Run 释放 UI、创建窗口并进入消息循环（阻塞）。
func (a *App) Run() error {
	defer a.closed.Store(true)
	uiDir, err := extractUI(a.opts.AppDir)
	if err != nil {
		return fmt.Errorf("释放界面资源失败: %w", err)
	}
	a.uiDir = uiDir

	// 内置动态背景：释放失败只意味着没有动态背景（界面会留在静态原画上），
	// 不值得为此打不开启动器，所以这里只记日志、不返回错误。
	liveBG, err := extractLiveBG(uiDir)
	if err != nil {
		a.log("warn", "内置动态背景释放失败，本次只有静态背景: "+err.Error())
	}
	a.liveBG = liveBG

	w, h := a.opts.WinWidth, a.opts.WinHeight
	// 记忆尺寸低于合理下限时视为坏数据，忽略之、退回默认值。
	// 背景：历史上"最小化状态下退出"会经 GetWindowRect 存下 ~160×16 的垃圾尺寸
	// （值都是正数，骗过了保存侧 w>0/h>0 的守卫），下次启动窗口就变得特别小。
	// 保存侧已在 Frameless.CurrentBounds 修根（最小化时改读正常态位置），这里是防御。
	if w != 0 && w < win32.MinWindowWidth || h != 0 && h < win32.MinWindowHeight {
		a.log("warn", fmt.Sprintf("忽略异常的窗口记忆尺寸 %dx%d，改用默认尺寸", w, h))
		w, h = 0, 0
		a.opts.WinMaximized = false
	}
	if w == 0 {
		w = a.opts.Width
	}
	if h == 0 {
		h = a.opts.Height
	}
	if w == 0 {
		w = 1440
	}
	if h == 0 {
		h = 810
	}
	sw, sh := primaryScreenSize()
	area, haveArea := win32.ForegroundWorkArea()
	fitWorkArea := haveArea && a.opts.WorkAreaFraction > 0 && a.opts.WorkAreaFraction <= 1
	if fitWorkArea {
		w = uint(float64(area.Width) * a.opts.WorkAreaFraction)
		h = uint(float64(area.Height) * a.opts.WorkAreaFraction)
	}
	if !fitWorkArea && sw > 0 && int(w) > int(float64(sw)*0.92) {
		w = uint(float64(sw) * 0.92)
		h = w * 9 / 16
	}
	if !fitWorkArea && sh > 0 && int(h) > int(float64(sh)*0.92) {
		h = uint(float64(sh) * 0.92)
		w = h * 16 / 9
	}

	wv, why := a.newWebView2(w, h)
	if wv == nil {
		showErrorDialog(a.opts.Title, webViewFailureText(a.opts.AppDir, why))
		return fmt.Errorf("WebView2 初始化失败（%s）", why)
	}
	a.setWV(wv)

	if hwnd := windows.HWND(uintptr(wv.Window())); hwnd != 0 {
		if fitWorkArea {
			area.CenterWindow(hwnd, w, h)
		}
		frame, err := win32.Apply(hwnd)
		if err != nil {
			a.log("warn", "无边框窗口应用失败，已降级为系统边框: "+err.Error())
		} else {
			a.frame = frame
			frame.SetOnClose(func() bool {
				if a.closeGuard != nil && !a.closeGuard() {
					return false
				}
				if a.opts.OnClosing != nil {
					a.opts.OnClosing()
				}
				return true
			})
			if a.opts.WinMaximized {
				frame.ToggleMaximize()
			}
		}
	}

	a.bindRPC()

	// [115US-DEL:appui-variants] 删除上游代码: url := "file:///" + toSlash(uiDir) + "/index.html"
	if a.opts.Page == "gm" {
		// >>> [115US-MOD:appui-variants] UI树档位
		a.pageHash = "#gm"
	}
	wv.Navigate(a.entryURL())
		// <<< [115US-MOD:appui-variants]
	wv.Run()
	return nil
// >>> [115US-MOD:appui-variants] UI树档位
}

// entryURL 拼当前档位的入口地址（含 GM 窗口那一段 hash）。
func (a *App) entryURL() string {
	a.mu.RLock()
	uiDir, variant, hash := a.uiDir, a.uiVariant, a.pageHash
	a.mu.RUnlock()
	if uiDir == "" {
		return ""
	}
	return "file:///" + toSlash(uiDir) + "/" + entryRel(variant) + hash
}

// UIVariant 返回当前界面档位（"simple" / "intuitive"）。
func (a *App) UIVariant() string {
	a.mu.RLock()
	defer a.mu.RUnlock()
	return a.uiVariant
}

// SwitchUIVariant 记下新档位并返回切过去之后的入口地址（不自己发导航）。
//
// 落盘由调用方负责（见 cmd/launcher 的 config.setUiVariant），真正换页交给界面那一侧
// 用返回的地址自己跳：Go 这边如果在一次 RPC 回调里直接调 Navigate，就变成"在 UI 线程正
// 处理这条消息的同时，再排队并等待另一条 UI 线程消息"，那是会把窗口钉住的形状。
// 让页面自己跳同一条地址，语义与手动刷新一致，没有任何跨线程等待。
//
// 返回空串表示界面还没释放好（Run 之前），调用方据此报错而不是跳去一个空地址。
func (a *App) SwitchUIVariant(variant string) string {
	a.mu.Lock()
	a.uiVariant = normalizeVariant(variant)
	a.mu.Unlock()
	return a.entryURL()
// <<< [115US-MOD:appui-variants]
}

// setWV / getWV 串行化 WebView 引用的读写（理由见 wvMu 字段注释）。
func (a *App) setWV(w webview2.WebView) {
	a.wvMu.Lock()
	a.wv = w
	a.wvMu.Unlock()
}

func (a *App) getWV() webview2.WebView {
	a.wvMu.RLock()
	defer a.wvMu.RUnlock()
	return a.wv
}

// Frame 暴露无边框窗口控制器（可能为 nil）。
func (a *App) Frame() *win32.Frameless { return a.frame }

// >>> [115US-MOD:appui-variants] UI树档位
// LiveBG 返回内置动态背景相对**当前档位入口页**的路径；没释放出来时返回空串。
// <<< [115US-MOD:appui-variants]
// Run 之前调用同样返回空串——RPC 回调都在 Run 之后，取得到。
// >>> [115US-MOD:appui-variants] UI树档位
func (a *App) LiveBG() string {
	a.mu.RLock()
	rel, variant := a.liveBG, a.uiVariant
	a.mu.RUnlock()
	return liveBGRelFor(variant, rel)
}
// <<< [115US-MOD:appui-variants]

// Emit 向 UI 推送事件。
func (a *App) Emit(event string, payload any) {
	wv := a.getWV()
	if wv == nil || a.closed.Load() {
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
		if !a.closed.Load() {
			a.getWV().Eval(script)
		}
	})
}

// bindRPC 注册唯一的 JS→Go 入口；JS 侧封装为 window.__dfol.call(method, params)。
func (a *App) bindRPC() {
	_ = a.getWV().Bind("__dfolRpc", func(raw string) (string, error) {
		var req struct {
			ID     uint64          `json:"id"`
			Method string          `json:"method"`
			Params json.RawMessage `json:"params"`
		}
		if err := json.Unmarshal([]byte(raw), &req); err != nil {
			return "", fmt.Errorf("请求格式错误: %w", err)
		}
		h, ok := a.handler(req.Method)
		if !ok {
			return "", fmt.Errorf("未知方法: %s", req.Method)
		}
		a.mu.RLock()
		asynchronous := a.asyncMethods[req.Method]
		a.mu.RUnlock()
		if asynchronous {
			if req.ID == 0 {
				return "", fmt.Errorf("异步请求缺少编号")
			}
			go func() {
				result, err := h(req.Params)
				response := map[string]any{"id": req.ID, "result": result}
				if err != nil {
					response["error"] = err.Error()
				}
				a.Emit("rpc.result", response)
			}()
			return `{"ok":true,"pending":true}`, nil
		}
		res, err := h(req.Params)
		if err != nil {
			return "", err
		}
		b, err := json.Marshal(map[string]any{"ok": true, "result": res})
		if err != nil {
			return "", err
		}
		return string(b), nil
	})
}

func (a *App) log(level, text string) {
	if a.opts.Log != nil {
		switch level {
		case "warn":
			a.opts.Log.Warn("%s", text)
		case "error":
			a.opts.Log.Error("%s", text)
		default:
			a.opts.Log.Info("%s", text)
		}
	}
}

// ---------- 小工具 ----------

func toSlash(p string) string {
	out := make([]rune, 0, len(p))
	for _, r := range p {
		if r == '\\' {
			r = '/'
		}
		out = append(out, r)
	}
	return string(out)
}

func filepathJoin(dir, name string) string {
	if len(dir) > 0 && (dir[len(dir)-1] == '\\' || dir[len(dir)-1] == '/') {
		return dir + name
	}
	return dir + "\\" + name
}

func primaryScreenSize() (int32, int32) {
	u := windows.NewLazySystemDLL("user32.dll")
	p := u.NewProc("GetSystemMetrics")
	w, _, _ := p.Call(0) // SM_CXSCREEN
	h, _, _ := p.Call(1) // SM_CYSCREEN
	return int32(w), int32(h)
}

// newWebView2 建界面窗口，失败时带一句能用的人话原因。
//
// 为什么要自己兜一层：上游 go-webview2 判 WebView2 回调失败用的是 int64(res) < 0，
// 而 HRESULT 是 32 位有符号值，被加宽成 int64 后恒为正 —— 判据在 amd64 上从不成立，
// 于是控制器创建失败时它带着 NULL 继续走到空指针 panic；-H windowsgui 下 panic 只进
// stderr，玩家看到的就是"双击后窗口一闪就没"。构建期用 build\patches\go-webview2 的
// overlay 把判据本身修好，这里再兜一层 recover：任何未知道底都要留下一条日志加一个弹窗。
func (a *App) newWebView2(w, h uint) (webview2.WebView, string) {
	cause := "未知原因"
	for attempt := 1; attempt <= 2; attempt++ {
		if attempt > 1 {
			// 失败多半是机器一时的事（盘写满、运行时正在自更新），隔一秒多再给一次机会。
			time.Sleep(1200 * time.Millisecond)
		}
		wv, why, ok := tryNewWebView2(a, w, h)
		if ok {
			return wv, ""
		}
		cause = why
		a.log("warn", fmt.Sprintf("界面窗口第 %d 次创建失败: %s", attempt, why))
	}
	return nil, cause
}

func tryNewWebView2(a *App, w, h uint) (wv webview2.WebView, why string, ok bool) {
	defer func() {
		if r := recover(); r != nil {
			wv, why, ok = nil, fmt.Sprintf("界面宿主异常（%v）", r), false
		}
	}()
	wv = webview2.NewWithOptions(webview2.WebViewOptions{
		Debug:     a.opts.Debug,
		AutoFocus: true,
		DataPath:  filepathJoin(a.opts.AppDir, "webview2"),
		WindowOptions: webview2.WindowOptions{
			Title:  a.opts.Title,
			Width:  w,
			Height: h,
			Center: true,
		},
	})
	if wv == nil {
		return nil, "WebView2 没能创建界面（HRESULT 见同目录日志）", false
	}
	return wv, "", true
}

// webViewFailureText 是玩家看到的那一句说明。只写"初始化失败"没法自助，所以把界面数据
// 目录所在盘的剩余空间和 WebView2 运行时线索一起带上 —— 这两项正是现场最常被卡住的地方。
func webViewFailureText(appDir, why string) string {
	text := "无法创建界面窗口。\n\n原因：" + why + "\n"
	if avail, total, err := driveFree(appDir); err == nil && total > 0 {
		text += fmt.Sprintf("\n界面数据目录所在盘剩余：%.2f GB / 共 %.0f GB\n",
			float64(avail)/1073741824.0, float64(total)/1073741824.0)
	}
	if hint := webview2RuntimeHint(); hint != "" {
		text += "WebView2 运行时：" + hint + "\n（磁盘接近写满时它会起不来，请先清理空间再重试）"
	} else {
		text += "\n本机未找到 Microsoft Edge WebView2 运行时，请安装后重试：\n" +
			"https://developer.microsoft.com/microsoft-edge/webview2/"
	}
	return text
}

func driveFree(dir string) (avail, total uint64, err error) {
	if dir == "" {
		dir = "."
	}
	wide, err := windows.UTF16PtrFromString(dir)
	if err != nil {
		return 0, 0, err
	}
	if err := windows.GetDiskFreeSpaceEx(wide, &avail, &total, nil); err != nil {
		return 0, 0, err
	}
	return avail, total, nil
}

// webview2RuntimeHint 报本机 WebView2 运行时目录里最近改动过的版本号；找不到返回空串。
func webview2RuntimeHint() string {
	for _, root := range []string{
		`C:\Program Files (x86)\Microsoft\EdgeWebView\Application`,
		`C:\Program Files\Microsoft\EdgeWebView\Application`,
	} {
		entries, err := os.ReadDir(root)
		if err != nil {
			continue
		}
		best, bestInfo := "", fs.FileInfo(nil)
		for _, e := range entries {
			info, ierr := e.Info()
			if ierr != nil || !e.IsDir() || !looksLikeVersion(e.Name()) {
				continue
			}
			if bestInfo == nil || info.ModTime().After(bestInfo.ModTime()) {
				best, bestInfo = e.Name(), info
			}
		}
		if best != "" {
			return best
		}
	}
	return ""
}

func looksLikeVersion(s string) bool {
	dots, digits := 0, 0
	for i := 0; i < len(s); i++ {
		switch c := s[i]; {
		case c == '.':
			dots++
		case c >= '0' && c <= '9':
			digits++
		default:
			return false
		}
	}
	return dots >= 2 && digits > 0
}

// ShowError 给玩家弹一句错误说明，阻塞到点掉为止。双击 exe 启动的宿主没有控制台，
// 这是"程序不见了"唯一能被玩家看见的出口，收尾失败一定要走它而不是 return error。
func ShowError(title, text string) { showErrorDialog(title, text) }

func showErrorDialog(title, text string) {
	u := windows.NewLazySystemDLL("user32.dll")
	p := u.NewProc("MessageBoxW")
	t, err1 := windows.UTF16PtrFromString(text)
	c, err2 := windows.UTF16PtrFromString(title)
	if err1 != nil || err2 != nil {
		return
	}
	_, _, _ = p.Call(0, uintptr(unsafe.Pointer(t)), uintptr(unsafe.Pointer(c)), 0x10) // MB_ICONERROR
}
