package main

import (
	"encoding/json"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"

	"dfolauncher/internal/appui"
	"dfolauncher/internal/config"
	"dfolauncher/internal/gmbridge"
	"dfolauncher/internal/logbus"
	"dfolauncher/internal/win32"
)

func gmWindowTitle(root string) string { return "DFO 115us · GM 工具 · " + root }

// 同一程序的独立 GM 模式不经过游戏初始化、自更新或主启动器的关闭守卫。
func openGMWindow() error {
	root := repoRoot()
	if root == "" {
		return fmt.Errorf("请先在启动器中选择整合包目录")
	}
	if win32.ActivateExistingWindow(gmWindowTitle(root)) {
		return nil
	}
	exe, err := os.Executable()
	if err != nil {
		return err
	}
	// 不隐藏：目标同样是启动器自身（windowsgui 子系统，没有控制台）。
	cmd := exec.Command(exe, "--gm-window")
	cmd.Dir = root
	cmd.Env = append(os.Environ(), "DFO_ROOT="+root)
	if err = cmd.Start(); err != nil {
		return fmt.Errorf("打开 GM 窗口失败：%w", err)
	}
	go func() { _ = cmd.Wait() }()
	return nil
}

func runGMWindow() {
	root := repoRoot()
	name := singleInstanceName(root) + "-GM"
	lock, first := win32.AcquireSingleInstance(name)
	if !first {
		win32.ActivateExistingWindow(gmWindowTitle(root))
		return
	}
	defer lock.Release()
	// 独立浏览器配置避免两个窗口的消息循环与界面缓存相互影响。
	appDir := filepath.Join(resolveAppDir(), "gm", filepath.Base(name))
	defer installCrashGuard(appDir)
	log := logbus.New(200)
	_ = log.OpenFile(filepath.Join(appDir, "logs"))
	defer log.Close()
	var bridge gmbridge.Client
	defer bridge.Close()
	app := appui.New(appui.Options{
		Title: gmWindowTitle(root), Page: "gm", Width: 1440, Height: 900,
		WorkAreaFraction: 0.70,
		AppDir:           appDir, Debug: debugEnabled(), Log: log, OnClosing: bridge.Close,
		// GM 窗口跟着主窗口用同一棵界面树：两棵树各自带一套 gm.js/gm.css，
		// 分开取会让「简洁版界面 + 直观版工具窗」这种没人验过的组合出现在业主桌面上。
		UIVariant: config.UiVariant(root),
	})
	registerWindowControls(app, log)
	bridge.Progress = func(message string) { app.Emit("gm.progress", map[string]any{"message": message}) }
	app.HandleAsync("gm.call", func(raw json.RawMessage) (any, error) { return bridge.Call(root, raw) })

	// 服务端已有账号清单 → 首页「登录账号」下拉的数据来源（业主 2026-10-09 决策「名字交给
	// 服务端建」：启动器自己不建档，某个名字存在不存在只有服务端知道）。GM 窗口读概览时顺手报一次。
	//
	// 为什么注册在 GM 窗口而不是主窗口：拿这份清单要先跑起 gmtool 桥（解包内置工具、校验客户端
	// 目录、等问候语最长 20 分钟），主窗口为了填一个下拉不该付这个代价，也不该冒这个阻塞。
	//
	// 主窗口可能正在写同一份设置文件：这种冲突由 config 的"盘上基线变了就不写回"拦下，报错原样
	// 回给界面（gm.js 静默忽略，下一次连接概览会重报）。
	app.Handle("account.remember", func(p json.RawMessage) (any, error) {
		var args struct {
			Accounts []string `json:"accounts"`
		}
		if err := json.Unmarshal(p, &args); err != nil {
			return nil, err
		}
		if err := config.RememberAccounts(root, args.Accounts); err != nil {
			return nil, fmt.Errorf("同步服务端账号清单失败：%w", err)
		}
		return map[string]any{"accounts": config.KnownAccounts(root)}, nil
	})
	if err := app.Run(); err != nil {
		log.Error("GM 窗口退出：%v", err)
	}
}

func registerWindowControls(app *appui.App, log *logbus.Bus) {
	app.Handle("win.drag", func(json.RawMessage) (any, error) {
		if f := app.Frame(); f != nil {
			f.Drag()
		}
		return nil, nil
	})
	app.Handle("win.resize", func(raw json.RawMessage) (any, error) {
		var args struct {
			Edge string `json:"edge"`
		}
		if err := json.Unmarshal(raw, &args); err != nil {
			return nil, err
		}
		if f := app.Frame(); f != nil {
			f.Resize(args.Edge)
		}
		return nil, nil
	})
	app.Handle("win.minimize", func(json.RawMessage) (any, error) {
		if f := app.Frame(); f != nil {
			f.Minimize()
		}
		return nil, nil
	})
	app.Handle("win.maximize", func(json.RawMessage) (any, error) {
		if f := app.Frame(); f != nil {
			return map[string]any{"maximized": f.ToggleMaximize()}, nil
		}
		return map[string]any{"maximized": false}, nil
	})
	app.Handle("win.close", func(json.RawMessage) (any, error) {
		log.Info("用户请求关闭窗口")
		app.CloseWindow()
		return nil, nil
	})
}
