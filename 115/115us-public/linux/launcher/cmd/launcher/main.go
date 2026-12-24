// DFO-115US 单机一键启动器 · 启动器入口（M0 骨架）
//
// 职责：单实例互斥、运行目录解析、日志总线、RPC 方法注册、启动界面。
// 设计文档：docs/launcher/设计文档.md
package main

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"hash/fnv"
	"os"
	"os/exec"
	"path/filepath"
	"runtime"
	"strings"
	"sync"
	"sync/atomic"
	"time"

	"dfolauncher/internal/appui"
	"dfolauncher/internal/autofire"
	"dfolauncher/internal/buildqueue"
	"dfolauncher/internal/cacheclean"
	"dfolauncher/internal/check"
	"dfolauncher/internal/cli"
	"dfolauncher/internal/config"
	"dfolauncher/internal/diag"
	"dfolauncher/internal/envfix"
	"dfolauncher/internal/logbus"
	"dfolauncher/internal/modkit"
	"dfolauncher/internal/nethealth"
	"dfolauncher/internal/packroot"
	"dfolauncher/internal/pairfix"
	"dfolauncher/internal/portguard"
	"dfolauncher/internal/ports"
	"dfolauncher/internal/prebuilt"
	"dfolauncher/internal/proc"
	"dfolauncher/internal/pvfprep"
	"dfolauncher/internal/run"
	"dfolauncher/internal/savestore"
	"dfolauncher/internal/selfupdate"
	"dfolauncher/internal/sourcecheck"
	"dfolauncher/internal/sourcepolicy"
	"dfolauncher/internal/startgate"
	"dfolauncher/internal/storeboot"
	"dfolauncher/internal/update"
	"dfolauncher/internal/win32"

	"golang.org/x/sys/windows"
)

const (
	appName    = "DFO-115US 单机一键启动器"
	appVersion = "1.8.9"
	// appAuthor 是启动器作者署名（用于界面底部的作者与使用声明）。
	//
	// 这里才是**唯一来源**：index.html 页脚那行静态文本会被 app.js 用后端返回的 info.author
	// 覆盖掉（app.js 的 `if (info.author) $('anAuthor').textContent = info.author`），
	// 所以只改 HTML 是看不出来的 —— 业主 2026-10-06 要求补上 Kink 时，HTML 里本来就写着
	// 「起飞 · Kink」，运行时却仍然只显示这里的一个名字。
	appAuthor = "起飞 · Kink"
)

// afEngine 是「自定义按键连发」引擎（进程内单实例，随启动器退出停止）。
var afEngine *autofire.Engine

// setupState 记录"首次启动静默准备环境"的进度，供界面显示 loading 与事后查询。
type setupState struct {
	mu      sync.Mutex
	running bool
	detail  string
	done    bool
	failed  string
}

var setup setupState

func (s *setupState) begin() {
	s.mu.Lock()
	s.running, s.detail, s.done, s.failed = true, "准备运行环境…", false, ""
	s.mu.Unlock()
}

func (s *setupState) step(detail string) {
	s.mu.Lock()
	s.detail = detail
	s.mu.Unlock()
}

func (s *setupState) finish(failed string) {
	s.mu.Lock()
	s.running, s.done, s.failed = false, true, failed
	s.mu.Unlock()
}

// snapshot 返回给界面看的状态（同时用于 setup.status RPC）。
func (s *setupState) snapshot() map[string]any {
	s.mu.Lock()
	defer s.mu.Unlock()
	return map[string]any{
		"running": s.running,
		"detail":  s.detail,
		"done":    s.done,
		"failed":  s.failed,
	}
}

// launcherQuitting 在"玩家确认关闭窗口"时置位（见 app.closeChoice 与 Options.OnClosing）。
//
// 用途只有一个：排队的服务端编译不再开始 —— 关掉启动器就丢掉排队中的编译是可以接受的
// （业主 2026-10-06 口径：进程内状态，不续传），但在退出路径上抢文件、把编译起一半再被杀掉不行。
var launcherQuitting atomic.Bool

// 启动前端口闸门（「开始游戏」专用）见 internal/startgate：
//
//	挡路的是"能证明属于本项目自己的残留" ⇒ 自动清掉再复测，放行启动（Fix 1，2026-10-05 现场）；
//	外人占着 / 清不掉 ⇒ 照旧发 game.portBlocked 弹「强制清理并继续」，并回报错误挡住启动。
//
// 判定与"哪些进程能清"全部在 internal/portguard（见 AutoCleanOwn），这里只是接线。
// 为什么单独一个包而不是写在本文件里：本包带着 rsrc.syso 的
// `requestedExecutionLevel="highestAvailable"` 清单，测试二进制在非管理员终端里起不来
// （ERROR_ELEVATION_REQUIRED），写在 main 里这条判定就永远测不到。

func main() {
	// 出站请求的产品标识（User-Agent）：GitHub 的接口**要求**带，而缺省值
	// "Go-http-client/1.1" 认不出是谁在打。在**任何**网络请求之前设好（含 CLI 分支）。
	nethealth.SetAppVersion(appVersion)

	// 包根的显式覆盖（命令行 --root，优先于环境变量 DFO_ROOT）必须在**任何** repoRoot() 之前定下来：
	// 单实例锁名、启动日志第一行、可写性检查都读它。
	setRootOverride(os.Args[1:])

	// A scripted invocation runs the same orchestration the GUI does; see cli.go. Flags this
	// file does not recognise decline here and fall through to the interface below.
	if code, handled := tryCLI(os.Args[1:]); handled {
		os.Exit(code)
	}
	if len(os.Args) == 2 && os.Args[1] == "--gm-window" {
		runGMWindow()
		return
	}
	appDir := resolveAppDir()
	defer installCrashGuard(appDir)

	// 单实例锁按项目根路径区分：允许"测试箱"与"正式环境"同时打开。
	lock, first := win32.AcquireSingleInstance(singleInstanceName(repoRoot()))
	if !first {
		win32.ActivateExistingWindow(appName)
		return
	}
	defer lock.Release()

	log := logbus.New(2000)
	if err := log.OpenFile(filepath.Join(appDir, "logs")); err != nil {
		// 日志文件失败不阻塞运行
		_ = err
	}
	defer log.Close()

	// ★ 启动日志的**第一行**就是本次用的包根（业主 2026-10-05 口径）：
	//   使用的整合包：C:\115us（启动器所在目录）/ …（--root 指定）
	// 这一行同时进界面日志面板与日志文件（logbus 的 SetSink 会补发历史行）。
	choice := chosenRoot()
	if choice.err != nil {
		log.Error("无法确定整合包目录：%v", choice.err)
		win32.MessageBox(0, choice.err.Error(), appName, win32.MBOK|win32.MBIconError)
		return
	}
	log.Info("%s", choice.root.LogLine())
	log.Info("%s %s 启动", appName, appVersion)
	log.Info("数据目录：%s", appDir)

	// 可写性：exe 被放在 C:\Program Files\ 这类不可写目录里时要**明确报错**。
	// 绝不静默改用别的目录 —— 那正是"又用上别人那份整合包"的老问题（业主明确禁止）。
	if err := packroot.CheckWritable(choice.root.Path); err != nil {
		log.Error("%s", err.Error())
		log.Error("启动器要把服务端程序、配置与设置写在整合包目录里，所以它必须放在可写目录")
		win32.MessageBox(0, err.Error(), appName, win32.MBOK|win32.MBIconError)
		return
	}

	// 更新源清理（业主 2026-10-07：更新源固定为主源，其它源删除、不再支持自动回退）。
	// 存量设置文件里可能还写着历年被当缺省的地址（GitHub 镜像）或已删除的备用（镜像）源
	// （RicardoLz），以及已不再被任何代码读取的 fallback_endpoint / fallback_branch。
	// 这里把**恰好等于那些历史地址**的项改写成当前唯一源，并删掉失效的 fallback_*。
	// 只改这两类：玩家/业主自选的第三方源一个字都不动（"只支持自定义编辑"）。
	if notice, err := config.MigrateLegacySources(choice.root.Path); err != nil {
		log.Warn("更新源清理未完成（本轮仍按当前主源用，功能不受影响）：%v", err)
	} else if notice != "" {
		log.OK("%s", notice)
	}

	afEngine = autofire.New(func(level, format string, args ...any) {
		if level == "warn" {
			log.Warn(format, args...)
			return
		}
		log.Info(format, args...)
	})

	// 清理上次自更新遗留的临时文件（运行中的程序可被重命名、不可删除，故在下次启动清理）。
	// 命名以**当前 exe 路径**派生（<exe>.old / <exe>.new），顺带清掉历史版本的固定名残留
	// （DFOLauncher.old.exe 等）—— 见 selfupdate.CleanupOld。
	if exe, err := os.Executable(); err == nil {
		if selfupdate.CleanupOld(exe) {
			log.Info("已清理上一版本程序文件（自更新残留）")
		}
	}
	root := choice.root.Path
	if isAdmin() {
		log.OK("已获得管理员权限")
	} else {
		log.Warn("当前为普通权限；后续启动游戏时将请求管理员权限")
	}

	// 自动发现游戏客户端（玩家不必理解目录结构）。
	// 注意：**已配置但指向不存在的目录**时也要重新发现 —— 整合包被移动到别的盘/机器后，
	// 配置里那条绝对路径就失效了，这正是"客户端程序不见了"的常见来源。
	if root != "" {
		cur := config.ClientDir(root)
		if cur == "" || !config.HasClientFiles(cur) {
			switch dir := config.DiscoverClient(root); {
			case dir != "":
				// 写回失败必须留痕：这条路径过去静默吞掉错误（配置带 BOM 时 Open 会失败），
				// 结果就是"明明整合包里就有客户端，界面却一直显示未配置、日志也一个字没有"。
				fix, err := config.SetClientDir(root, dir)
				if err != nil {
					log.Warn("已探测到游戏客户端 %s，但写入 %s 失败：%v",
						dir, config.LauncherPath(root), err)
					log.Warn("请在首页点「选择 DFO.exe…」手动指定；若反复失败请把上面的错误发给提供者")
				} else {
					if cur == "" {
						log.OK("已自动检测到游戏客户端：%s（如不正确，可在首页或设置中重新选择）", dir)
					} else {
						log.Warn("原配置的游戏客户端已失效（%s），已自动改为：%s", cur, dir)
					}
					logServerBinaryFix(log, fix)
				}
			case cur == "":
				log.Info("未自动找到游戏客户端，可在首页引导中选择 DFO.exe")
			default:
				log.Warn("原配置的游戏客户端已失效（%s），且整合包内未找到客户端，请在首页重新选择 DFO.exe", cur)
			}
		}
	}

	// server_binary 是服务端脚本的硬依赖（launch_local.py 直接下标取值，缺了就是
	// KeyError + exit status 1），而上游已停止跟踪 launcher.local.json、新机器上的这份
	// 文件全靠启动器自己建 —— 这里每次启动兜一次，缺失/失效就补成可用默认值。
	if root != "" {
		fix, err := config.EnsureServerBinary(root)
		if err != nil {
			log.Warn("维护 %s 的 server_binary 失败：%v", config.LauncherPath(root), err)
		}
		logServerBinaryFix(log, fix)
	}

	// 读取记忆的窗口状态
	winW, winH, winMax := config.WindowState(root)

	var app *appui.App
	app = appui.New(appui.Options{
		Title:        appName,
		Width:        1440,
		Height:       810,
		WinWidth:     uint(winW),
		WinHeight:    uint(winH),
		WinMaximized: winMax,
		Debug:        debugEnabled(),
		AppDir:       appDir,
		Log:          log,
		UIVariant:    config.UiVariant(root),
		// 窗口关闭前保存状态（大小 + 最大化），下次打开还原
		OnClosing: func() {
			// 正在退出：已排队的服务端编译不再开始（进程内状态，不续传 —— 业主 2026-10-06 认可）。
			launcherQuitting.Store(true)
			if afEngine != nil {
				afEngine.Stop()
			}
			if f := app.Frame(); f != nil {
				w, h, mx := f.CurrentBounds()
				if w > 0 && h > 0 {
					if err := config.SaveWindowState(root, w, h, mx); err != nil {
						log.Warn("窗口状态保存失败：%v", err)
					}
				}
			}
		},
	})
	log.SetSink(func(l logbus.Line) { app.Emit("log", l) })
	registerHandlers(app, log, appDir)
	// 就绪判据（服务端套件 + 客户端配置）：界面用它决定「开始游戏」能不能点，
	// 免得玩家点下去才看到报错（2026-10-05 业主追加要求）。
	registerReadinessHandler(app)

	// 首次（或状态异常）启动时静默准备环境，让整合包"打开就能玩"。
	// 稍等界面加载出来再动手，这样 loading 与进度不会丢。
	go func() {
		time.Sleep(900 * time.Millisecond)
		setup.begin()
		app.Emit("setup.step", map[string]any{"detail": "准备运行环境…"})
		autoPrepare(repoRoot(), app, log)
		snap := setup.snapshot()
		app.Emit("setup.done", map[string]any{
			"ok":      snap["failed"] == "",
			"message": snap["failed"],
		})
		// 首次使用引导：从没配置过游戏客户端位置时，请界面自动弹一次既有的
		// 「选择 DFO.exe…」（在准备遮罩收起之后，两个遮罩不会叠在一起）。
		promptClientIfNeeded(app, log)
		// 就绪判据在准备完成后一定变了（服务端补齐 / 客户端仍未配置）→ 推一次给按钮。
		emitReadiness(app, repoRoot())
	}()

	// 静默检查更新：只提示、不下载（玩家可能想停留在当前版本，最终由他自己点）
	go func() {
		time.Sleep(4 * time.Second)
		quietUpdateCheck(app, log)
	}()

	log.Info("正在创建界面窗口…")
	if err := app.Run(); err != nil {
		log.Error("界面异常退出：%v", err)
		log.Close()
		os.Exit(1)
	}
	log.Info("启动器退出")
}

// autoStopClientLabel 返回「关闭游戏后自动停服」的中文显示名（界面与日志共用一套说法）。
func autoStopClientLabel(on bool) string {
	if on {
		return "开启（退出游戏后自动停止）"
	}
	return "关闭（服务端保持运行）"
}

// logServerBinaryFix 汇报一次 server_binary 维护动作（fix 为 nil 表示无需改动，静默）。
//
// 补字段本身是"让服务端脚本别崩"的必需动作，但**替换**玩家配置里已有的值属于会改变
// 行为的操作，必须留痕：玩家在日志里能看到改前改后与原因，出问题时可追溯。
func logServerBinaryFix(log *logbus.Bus, fix *config.ServerBinaryFix) {
	if fix == nil {
		return
	}
	if fix.Old == "" {
		log.OK("已补全启动器配置的 server_binary：%s", fix.New)
		return
	}
	log.Warn("启动器配置的服务端程序不可用（%s：%s），已改为：%s", fix.Reason, fix.Old, fix.New)
}

// logStoreReady 汇报一次存档初始化结果。
//
// 业主 2026-10-05 决策「彻底移除 pgsql 支持」之后只有内置 SQLite 这一档：
// "初始化"只是落一份 local.json，没有数据库端口可报。
func logStoreReady(log *logbus.Bus, root string) {
	log.OK("存档已就绪（无需初始化数据库）：%s", config.DescribeStorageRoute(root))
}

func registerHandlers(app *appui.App, log *logbus.Bus, appDir string) {
	// 原「汉化补丁」的两个 RPC（mods.status / mods.set）已按业主 2026-10-06 的决策下线：
	// MOD 工具页改成 mod 库管理器（列表 / 导入 / 导出 / 删除 / 批量安装 / 批量卸载），
	// 接线在 cmd/launcher/modlib.go 的 registerModlib。internal/modtool 本身保留 ——
	// 启动链 internal/run 仍在用它注入汉化宿主，只是界面上不再有那个开关。
	app.Handle("gm.open", func(json.RawMessage) (any, error) {
		return nil, openGMWindow()
	})
	frame := func() *win32.Frameless { return app.Frame() }
	noop := func(json.RawMessage) (any, error) { return nil, nil }
	registerWindowControls(app, log)

	app.Handle("app.info", func(json.RawMessage) (any, error) {
		return map[string]any{
			"name":      appName,
			"version":   appVersion,
			"author":    appAuthor,
			"appDir":    appDir,
			"repoRoot":  repoRoot(),
			"clientDir": readClientDir(),
			"admin":     isAdmin(),
		}, nil
	})
	app.Handle("log.snapshot", func(json.RawMessage) (any, error) {
		return log.Snapshot(), nil
	})
	// 界面加载完成后主动查一次准备进度（避免 loading 在界面就绪之前跑完而看不出发生过）
	app.Handle("setup.status", func(json.RawMessage) (any, error) {
		return setup.snapshot(), nil
	})

	// 释放被"非本项目进程"占用的端口（端口冲突会让游戏启动失败）。
	// 只结束占用者本身，并拒绝结束本项目自己的服务（那些应该用「停止游戏」处理）。
	app.Handle("ports.free", func(p json.RawMessage) (any, error) {
		var args struct {
			Port int `json:"port"`
		}
		_ = json.Unmarshal(p, &args)
		if args.Port <= 0 {
			return nil, fmt.Errorf("未指定端口")
		}
		st := ports.Probe(args.Port)
		if !st.Listening {
			return map[string]any{"freed": false, "message": fmt.Sprintf("端口 %d 已经空闲，无需释放", args.Port)}, nil
		}
		if st.PID <= 0 || st.Process == "" {
			return nil, fmt.Errorf("端口 %d 被占用但无法识别占用进程（多为系统保留端口或瞬时状态）——这不是残留进程，请稍后重试", args.Port)
		}
		low := strings.ToLower(st.Process)
		// 名单里只留本项目自己的服务端/探针镜像名：2026-10-05 去掉了 "python"（启动链已无 Python，
		// 叫 "python" 的进程只可能与本项目无关），同一天又去掉了 "postgres"（彻底移除 pgsql 支持
		// 之后本项目不再有任何数据库进程）。
		for _, ours := range []string{"wireprobe"} {
			if strings.HasPrefix(low, ours) {
				return nil, fmt.Errorf("端口 %d 由本项目的服务（%s）占用，属正常状态；要释放请点「停止游戏」", args.Port, st.Process)
			}
		}
		if err := proc.Terminate(st.PID); err != nil {
			return nil, fmt.Errorf("结束 %s（PID %d）失败：%w", st.Process, st.PID, err)
		}
		log.OK("已释放端口 %d：结束了 %s（PID %d）", args.Port, st.Process, st.PID)
		return map[string]any{"freed": true, "process": st.Process, "pid": st.PID}, nil
	})

	app.Handle("check.run", func(p json.RawMessage) (any, error) {
		var args struct {
			Deep bool `json:"deep"`
			// Quiet 用于界面自动刷新（阶段变化、配置变更等）：只把结果给界面，
			// 不往日志面板灌十几条明细，否则关键事件会被挤出面板。
			Quiet bool `json:"quiet"`
		}
		_ = json.Unmarshal(p, &args)

		sink := log
		if args.Quiet {
			sink = nil
		} else {
			mode := "快速"
			if args.Deep {
				mode = "深度"
			}
			log.Info("开始%s体检…", mode)
		}

		res := check.Run(check.Options{RepoRoot: repoRoot(), Deep: args.Deep}, sink, nil)

		if !args.Quiet {
			log.Info("体检完成：%d 正常 / %d 警告 / %d 错误 / %d 信息（耗时 %dms）",
				res.OK, res.Warn, res.Error, res.Info, res.ElapsedMS)
		}
		return res, nil
	})

	// ---------- 配置与存储初始化（M2） ----------

	var bootRunning atomic.Bool

	app.Handle("config.get", func(json.RawMessage) (any, error) {
		root := repoRoot()
		endpoint, branch, enabled := config.UpdateSource(root)
		// 启动器自更新侧：**只有一个内置源**（业主 2026-10-07：不支持源切换，只支持自定义编辑），
		// 所以这里不再回传"内置可选项清单 / 备用源"那些字段 —— 界面也没有对应控件了。
		suEndpoint, suBranch := config.SelfUpdateSource(root)
		mode := config.GameMode(root)
		launch := config.LaunchMode(root)
		account := config.Account(root)
		variant := config.UiVariant(root)
		return map[string]any{
			"clientDir":      config.ClientDir(root),
			"launcherPath":   config.LauncherPath(root),
			"repoRoot":       root,
			"storeState":     string(storeboot.Detect(root)),
			"updateSource":   endpoint + " · " + branch,
			"updateEnabled":  enabled,
			"updateEndpoint": endpoint,
			"updateBranch":   branch,
			// 启动器自更新源（唯一源，只读展示）：界面上的「启动器更新源」那一行用它。
			"launcherSource":   suEndpoint + " · " + suBranch,
			"launcherEndpoint": suEndpoint,
			"launcherBranch":   suBranch,
			// 分支被改写时的一句话说明（现场：设置里写成 master → 服务端仓库只有 main）。
			// 界面把它显示在更新页的状态提示里，玩家不会再看到"拿必然 404 的地址去取清单"。
			"updateBranchNotice": config.ServerBranchNotice(),
			"gameMode":           mode,
			"gameModeLabel":      config.GameModeLabel(mode),
			"launchMode":         launch,
			"launchModeLabel":    config.LaunchModeLabel(launch),
			// 存档库文件的位置（只读展示）：业主 2026-10-05 决策「彻底移除 pgsql 支持」之后
			// 只有内置 SQLite 这一档，没有可切换的启动环境。
			"storageDetail":       config.DescribeStorageRoute(root),
			"autoStopClientExit":  config.AutoStopClientExit(root),
			"autoStopClientLabel": autoStopClientLabel(config.AutoStopClientExit(root)),
			"onboardingDone":      config.OnboardingDone(root),
			// 登录账号（开发账号名）：account 是下次「开始游戏」要登录的那一个，accounts 是下拉
			// 要列的清单（当前账号排最前，其后是服务端报上来的与最近用过的，最后补默认账号）。
			"account":  account,
			"accounts": config.KnownAccounts(root),
			// 界面档位：simple = 本仓这条线的简洁版，intuitive = 上游那套直观版（两棵树都在这颗 exe 里）。
			"uiVariant":      variant,
			"uiVariantLabel": config.UiVariantLabel(variant),
		}, nil
	})

	// 新手指引的完成状态（2026-09-23）：首次打开时演示一遍主要操作，
	// 走过（或点「跳过引导」）就记下来，之后不再自动弹；「说明」页可以重新播放。
	app.Handle("config.setOnboardingDone", func(p json.RawMessage) (any, error) {
		var args struct {
			Done bool `json:"done"`
		}
		if err := json.Unmarshal(p, &args); err != nil {
			return nil, err
		}
		if err := config.SetOnboardingDone(repoRoot(), args.Done); err != nil {
			return nil, fmt.Errorf("保存新手指引状态失败：%w", err)
		}
		return map[string]any{"done": args.Done}, nil
	})

	// 关闭游戏客户端后自动停止服务端环境（默认开）。
	// 这是"玩家忘了点停止游戏"的主力兜底：客户端一退，数据库/缓存/服务端跟着收干净，
	// 端口不会一直被占着。开关改动在下次「开始游戏」生效（正在运行请先「停止游戏」）。
	app.Handle("config.setAutoStopClientExit", func(p json.RawMessage) (any, error) {
		var args struct {
			Enabled bool `json:"enabled"`
		}
		if err := json.Unmarshal(p, &args); err != nil {
			return nil, err
		}
		root := repoRoot()
		previous := config.AutoStopClientExit(root)
		if err := config.SetAutoStopClientExit(root, args.Enabled); err != nil {
			return nil, fmt.Errorf("保存自动停服设置失败：%w", err)
		}
		if args.Enabled != previous {
			state := "已开启"
			if !args.Enabled {
				state = "已关闭"
			}
			log.Info("「关闭游戏后自动停止服务端」%s：下次「开始游戏」生效（正在运行请先「停止游戏」）", state)
		}
		return map[string]any{
			"enabled": args.Enabled,
			"label":   autoStopClientLabel(args.Enabled),
		}, nil
	})

	// 游戏模式：默认「按角色」（不注入 DFO_ODYSSEY_MODE，服务端按角色存档投影）；
	// 强制剧情 / 强制奥德赛是开发者选项（复现问题、做对比时才用）。
	app.Handle("config.setGameMode", func(p json.RawMessage) (any, error) {
		var args struct {
			Mode string `json:"mode"`
		}
		if err := json.Unmarshal(p, &args); err != nil {
			return nil, err
		}
		root := repoRoot()
		previous := config.GameMode(root)
		mode := config.NormalizeGameMode(args.Mode)
		if err := config.SetGameMode(root, mode); err != nil {
			return nil, fmt.Errorf("保存游戏模式失败：%w", err)
		}
		if mode != previous {
			log.Info("游戏模式已改为「%s」：下次「开始游戏」生效（正在运行请先「停止游戏」）",
				config.GameModeLabel(mode))
		}
		return map[string]any{"mode": mode, "label": config.GameModeLabel(mode)}, nil
	})

	// 启动档位（开发者选项）：原生启动 / 调试模式（probe 链路）。同样在下次启动生效。
	app.Handle("config.setLaunchMode", func(p json.RawMessage) (any, error) {
		var args struct {
			Mode string `json:"mode"`
		}
		if err := json.Unmarshal(p, &args); err != nil {
			return nil, err
		}
		root := repoRoot()
		previous := config.LaunchMode(root)
		mode := config.NormalizeLaunchMode(args.Mode)
		if err := config.SetLaunchMode(root, mode); err != nil {
			return nil, fmt.Errorf("保存启动档位失败：%w", err)
		}
		if mode != previous {
			log.Info("启动档位已改为「%s」：下次「开始游戏」生效", config.LaunchModeLabel(mode))
		}
		return map[string]any{"mode": mode, "label": config.LaunchModeLabel(mode)}, nil
	})

	// 登录账号（开发账号名）。这里只做"存下业主选/打的这个名字"：建档归服务端 —— 名字第一次
	// 被登录时由服务端按名字 UPSERT 出一行存档，启动器既不查重也不自建表（业主 2026-10-09 决策
	// 「名字交给服务端建」）。因此"新建账号"与"选旧账号"是同一条 RPC，区别只在名字来路。
	//
	// 名字不合法时一个字节都不写，并把中文理由原样回给界面（账号名决定这一局的存档归谁，
	// 静默改写成默认名会把角色存到别人名下，界面上完全看不出来）。
	app.Handle("config.setAccount", func(p json.RawMessage) (any, error) {
		var args struct {
			Account string `json:"account"`
		}
		if err := json.Unmarshal(p, &args); err != nil {
			return nil, err
		}
		root := repoRoot()
		name := config.NormalizeAccount(args.Account)
		if err := config.ValidateAccount(name); err != nil {
			return nil, err
		}
		previous := config.Account(root)
		if err := config.SetAccount(root, name); err != nil {
			return nil, fmt.Errorf("保存登录账号失败：%w", err)
		}
		if name != previous {
			log.Info("登录账号已改为「%s」：下次「开始游戏」生效（正在运行请先「停止游戏」）", name)
		}
		return map[string]any{
			"account":  name,
			"accounts": config.KnownAccounts(root),
		}, nil
	})

	// 界面档位：两棵界面树（本仓这条线的「简洁版」与上游那套「直观版」）都内嵌在同一颗 exe 里，
	// 这一档只决定这一扇窗口打开哪一棵。
	//
	// 与上面那几个 setter 不同，这里落盘后**立刻**重新导航，不等"下次启动生效"：切界面是业主在设置页
	// 上点出来的动作，看不见变化就等于没切。非法值先报错、既不落盘也不动界面 —— 把打错的档位名
	// 静默存成默认档，界面上完全看不出切换失败过。
	app.Handle("config.setUiVariant", func(p json.RawMessage) (any, error) {
		var args struct {
			Variant string `json:"variant"`
		}
		if err := json.Unmarshal(p, &args); err != nil {
			return nil, err
		}
		if !config.ValidUiVariant(args.Variant) {
			return nil, fmt.Errorf("界面档位只接受 %s（简洁版）与 %s（直观版），收到的是 %q",
				config.UiVariantSimple, config.UiVariantIntuitive, args.Variant)
		}
		root := repoRoot()
		previous := config.UiVariant(root)
		variant := config.NormalizeUiVariant(args.Variant)
		if err := config.SetUiVariant(root, variant); err != nil {
			return nil, fmt.Errorf("保存界面档位失败：%w", err)
		}
		if variant != previous {
			log.Info("界面已切换为「%s」：下次启动仍是这一版，GM 工具窗从下一次打开起跟着同一版",
				config.UiVariantLabel(variant))
		}
		// 换档与给出地址是同一次调用：入口路径与动态背景的相对路径都读 App 里那一份档位，
		// 先写档再取地址，反过来会让新树带着旧树的路径去加载。
		// 跳转由界面按返回的 url 自己完成 —— 理由见 appui 的 SwitchUIVariant。
		entry := app.SwitchUIVariant(variant)
		if entry == "" {
			return nil, fmt.Errorf("界面资源还没就绪，本次切换没生效")
		}
		return map[string]any{
			"variant": variant,
			"label":   config.UiVariantLabel(variant),
			"url":     entry,
		}, nil
	})

	app.Handle("config.pickClientDir", func(json.RawMessage) (any, error) {
		root := repoRoot()
		// 无论成功、取消还是所选目录不完整，都要把最新就绪判据推给界面：按钮的
		// 置灰/启用与提示文案全读它（取消 → 保持未配置，按钮继续灰着并说明下一步）。
		defer func() { emitReadiness(app, repoRoot()) }()
		// 包根固定为启动器所在目录（2026-10-05 业主决策），所以这里只选客户端、不再反推包根。
		exePath, err := win32.PickFile(0,
			"请选择游戏程序 DFO.exe（就在游戏客户端目录里）",
			config.ClientDir(root),
			win32.FileFilter{Label: "游戏客户端 (DFO.exe)", Pattern: "DFO.exe"},
			win32.FileFilter{Label: "所有可执行文件 (*.exe)", Pattern: "*.exe"},
		)
		if err != nil {
			return nil, err
		}
		if exePath == "" {
			// 取消：保持"未配置"，由界面在按钮旁继续给出提示（不写任何东西）。
			return map[string]any{"cancelled": true}, nil
		}
		dir := filepath.Dir(exePath)

		missing := missingClientFiles(dir)
		if len(missing) > 0 {
			log.Warn("所选程序所在目录缺少客户端文件：%s", strings.Join(missing, "、"))
			return map[string]any{
				"cancelled": false,
				"ok":        false,
				"path":      dir,
				"missing":   missing,
			}, nil
		}
		fix, err := config.SetClientDir(root, dir)
		if err != nil {
			return nil, err
		}
		log.OK("已设置游戏客户端目录：%s", dir)
		logServerBinaryFix(log, fix)
		return map[string]any{"cancelled": false, "ok": true, "path": dir}, nil
	})

	app.Handle("config.discover", func(json.RawMessage) (any, error) {
		dir := config.DiscoverClient(repoRoot())
		return map[string]any{"found": dir != "", "dir": dir}, nil
	})

	app.Handle("config.fixCompat", func(json.RawMessage) (any, error) {
		moved, err := check.FixCompat(repoRoot())
		if err != nil {
			return nil, err
		}
		if len(moved) > 0 {
			log.OK("已移出 %d 个不兼容配置到 runtime/disabled-configs（可逆）：%s",
				len(moved), strings.Join(moved, "、"))
		}
		return map[string]any{"moved": moved}, nil
	})

	// 「强制编译服务端」（体检页「服务端程序更新」行的按钮，与更新页行末那个同名）——
	// **强制编译**（业主 2026-10-06 原话：「我需要的是一个一个强制编译按钮」）。
	//
	// 它是"编译本地服务端为 exe"的显式入口：不做任何"能不能编"的自我评估，也不回落到发布仓库的
	// 预编译程序；编译环境优先用整合包内随包的包文件（整包或 .partNN 分片，零下载），真缺的才按
	// 发布清单取回，然后按源码编译并把 server_binary 切到新程序 —— 详见 syncbuild.go 的
	// forceCompileServer。编不出来就大声失败（编译环境没备齐 / 编译报错 / 目标被占用），
	// 盘上原来那份程序原样可用。
	//
	// 2026-10-06 现场（业主日志 00:13）：以前这里走的是"能编就编、不能编就取"的决策点
	// （ensureServerProgram），他的整合包两件都物化不了 → 落到 ensurePrebuiltServer → 受管资源的
	// 版本 ID 闸门又判"未变" → 零网络、零写入，点一下什么都没发生。强制编译这条路不再有这种静默无操作。
	//
	// 更新页/切换/回退那三条路仍然是"能编就编、不能编就取"（ensureServerProgram）——那是自动决策，
	// 不动。下载/编译可能持续几十秒到几分钟，所以仍走既有长任务模式（后台执行 + 事件回报），不阻塞 RPC。
	// RPC 名保持不变（界面按钮仍叫 server.rebuild），免得与正在改 UI 的另一条线撞车。
	//
	// 2026-10-06 追加（业主原话：「下载改为后台下载，不要弹窗占着，大家可以一边玩一边下」）：
	// 这一次点击被拆成**两段**，两段的规则不同（调度与判据在 internal/buildqueue，可单测）：
	//
	//	阶段①取/解压编译环境（prepareCompileEnv）：后台跑、**不弹模态**、**不要求空闲** ——
	//	  会话运行中照跑（它只写 tools/ 与源码），玩家可以一边玩一边下；
	//	阶段②编译 + 发布 + 切换 server_binary（forceCompileServer）：**要求空闲**；
	//	  会话在跑时排队（StageQueued），由停止钩子（runQueuedCompile）或启动前检查
	//	  （beforeSessionStart）接着做完 —— 不丢请求，也绝不在运行中编译/切换。
	var buildTask = buildqueue.New()
	// updateTask 是"已暂存就绪、等空闲窗口落地"的排队器（业主 2026-10-06 的三段式要求）：
	// 暂存（下载）可以与会话并行 —— 它只写包根 runtime/update-staging/，**活树一个字节都不动**；
	// 而落地（替换活树里的源码）绝不能在服务端跑着的时候做（Windows 不能覆盖运行中的 exe，
	// 半更新的源码树对着正在跑的服务端正是要消除的东西）。它与编译共用**同一个收口**：
	// 会话变成 PhaseIdle 时由 onSessionIdle 接着做完（见下方）。
	updateTask := update.NewApplyQueue()
	// stagedUpdate 是一次"暂存完成、等待空闲窗口落地"的更新（进程内交接；进程退出后
	// 暂存区仍在盘上，玩家再点一次「应用更新」即零请求复用并落地）。
	type stagedUpdate struct {
		root     string
		opt      update.Options
		res      update.CheckResult
		stage    update.StageResult
		what     string
		action   string
		switched bool
	}
	var pendingMu sync.Mutex
	var pendingUpdate *stagedUpdate
	// guardIdle / sessionBusy 的实现在下方（getSession 之后）赋值：Go 的词法作用域要求先声明后引用，
	// 而这里注册的 handler 闭包是**运行时**才调用它的，所以先声明变量即可。
	var guardIdle func(what string) error
	var sessionBusy func() bool
	// applyStaged / runQueuedUpdate 的实现在下方（pruneCaches 之后）赋值，理由同上：
	// onSessionIdle 与 game.start 只在运行时调用它们。
	var applyStaged func(u *stagedUpdate)
	var runQueuedUpdate func(trigger string) bool
	app.Handle("server.rebuild", func(json.RawMessage) (any, error) {
		root := repoRoot()
		// 阶段①**不**做空闲守卫：这正是"一边玩一边下"的前提。旧实现先 guardIdle，
		// 运行中直接拒绝 —— 玩家既下不了环境、也被挡在编译之外（业主 2026-10-06 投诉的正是它）。
		//
		// 单飞：阶段①/②/别的互斥任务在进行中时返回"没开始"，**绝不**起第二次下载
		// （连点两下不该下两遍 141 MB）。
		if err := buildTask.TryBeginFetch("正在后台准备编译环境…"); err != nil {
			if errors.Is(err, buildqueue.ErrQueued) {
				return map[string]any{"started": false, "queued": true,
					"detail": "编译已排队：游戏停止后会自动开始（无需重复点击）"}, nil
			}
			return map[string]any{"started": false, "busy": true,
				"detail": "已有强制编译服务端的任务在进行中（若正在准备编译环境，进度见底部状态条与运行日志）"}, nil
		}
		go func() {
			// 阶段①：取/解压编译环境。失败大声报错（不半切换、盘上原程序照旧可用）。
			if err := prepareCompileEnv(root, log, app); err != nil {
				buildTask.FinishFetch(buildqueue.NextNone)
				log.Error("强制编译服务端失败（编译环境没备齐）：%v", err)
				app.Emit("server.rebuild.done", map[string]any{"ok": false, "error": err.Error()})
				return
			}
			// 阶段①做完了：会话空闲就接着编译，运行中就**排队**（业主口径：
			// 「编译环境已备齐；游戏正在运行，将在停止后自动开始编译」）。
			next := buildqueue.DecideAfterFetch(sessionBusy(), nil)
			if next == buildqueue.NextQueue {
				buildTask.UpdateDetail("编译环境已备齐；游戏正在运行，将在停止后自动开始编译")
			}
			buildTask.FinishFetch(next)
			if next == buildqueue.NextQueue {
				log.Info("编译环境已备齐；游戏正在运行，将在停止后自动开始编译（也可以现在点「停止游戏」）")
				app.Emit("server.rebuild.queued", map[string]any{
					"detail": "编译环境已备齐；游戏正在运行，将在停止后自动开始编译"})
				return
			}
			log.Info("编译环境已备齐：会话空闲，紧接着编译服务端（阶段②）")
			defer buildTask.End()
			ok, err := forceCompileServer(root, log, app, triggerButton)
			reportRebuildDone(app, log, root, ok, err)
		}()
		return map[string]any{"started": true}, nil
	})

	// 手动「生成内层 PVF」：给玩家一个明确的、可解释的入口。
	//
	// 为什么需要手动入口：自动路径只在"更新检查点 / 源码恢复收尾"跑（见 ensureInnerPVF），
	// 如果玩家的客户端换了、又没走更新流程，内层归档就会静默过期；体检项刻意不做生成
	// （它在启动前快速守卫里跑，预算几十毫秒，而解一次要读 760 MB）。这里补上"我想现在就重建"。
	app.Handle("pvf.regenerate", func(json.RawMessage) (any, error) {
		root := repoRoot()
		if root == "" {
			return nil, fmt.Errorf("没有找到整合包根目录")
		}
		// 内层 PVF 是服务端正在读的输入文件，运行中重建会让它读到半成品
		if err := guardIdle("重新生成内层 PVF"); err != nil {
			return nil, err
		}
		// 与"强制编译"共用同一个调度（原来是一个共享的 buildRunning 标志）：内层 PVF 是编译的
		// 输入之一，两者不该同时跑。措辞与从前一致。
		if err := buildTask.TryBeginExclusive("正在生成内层 PVF…"); err != nil {
			return nil, fmt.Errorf("已有编译任务在进行中")
		}
		go func() {
			defer buildTask.End()
			app.Emit("setup.step", map[string]any{"detail": "正在生成内层 PVF（约 760MB，可能需要几十秒）…"})
			forced := forceInnerPVF(root, log, app)
			app.Emit("setup.done", map[string]any{"ok": false})
			app.Emit("pvf.regenerate.done", forced)
		}()
		return map[string]any{"started": true}, nil
	})

	// 清理「上游已删除、本机仍残留」的源文件。
	// 只在玩家确认后执行；sourcecheck.Clean 还会二次校验路径（只删对账范围内的 .go）。
	app.Handle("source.clean", func(p json.RawMessage) (any, error) {
		var args struct {
			Files []sourcecheck.File `json:"files"`
		}
		if err := json.Unmarshal(p, &args); err != nil {
			return nil, err
		}
		root := repoRoot()
		removed, err := sourcecheck.Clean(root, args.Files)
		if err != nil {
			return nil, err
		}
		if len(removed) == 0 {
			return map[string]any{"removed": 0, "files": removed}, nil
		}
		log.OK("已清理 %d 个残留源文件：%s", len(removed), strings.Join(removed, "、"))
		go func() {
			// 2026-10-05 业主硬性要求"玩家环境绝不编译"：源码级修复**不再**触发编译。
			// 运行时程序一律来自发布仓库的预编译包，所以这里只复核一次它是否就位（缺则补齐）。
			if ready, _, ensureErr := ensurePrebuiltServer(root, log, app, "清理残留源码后复核"); ensureErr != nil {
				log.Warn("清理残留源码后复核预编译服务端程序失败：%v", ensureErr)
			} else if ready {
				log.OK("残留源码已清理；服务端程序由预编译包提供，本机不做任何编译")
			}
		}()
		return map[string]any{"removed": len(removed), "files": removed}, nil
	})

	// 从上游重新下载这些文件覆盖本地（源码对账的第二半）。
	//
	// 为什么保留：更新是按"基线 → 最新"的差异打补丁，变更清单有数量上限、会被截断，
	// 漏下的文件（玩家实测 internal/character/detail.go）就再也更新不到。源码对账仍有用
	// （开发者用 --source-build 自行编译时它是唯一解法），但**不再触发任何编译**。
	app.Handle("source.restore", func(p json.RawMessage) (any, error) {
		var args struct {
			Files []sourcecheck.File `json:"files"`
		}
		if err := json.Unmarshal(p, &args); err != nil {
			return nil, err
		}
		if len(args.Files) == 0 {
			return nil, fmt.Errorf("没有要恢复的文件")
		}
		root := repoRoot()
		go func() {
			app.Emit("setup.step", map[string]any{"detail": "正在从上游恢复源文件…"})
			ctx, cancel := context.WithTimeout(context.Background(), 10*time.Minute)
			defer cancel()
			endpoint, branch, _ := config.UpdateSource(root)
			res, err := update.Check(ctx, update.Options{
				Root: root, Endpoint: endpoint, Branch: branch,
			})
			if err != nil {
				log.Error("恢复前查询上游失败：%v", err)
				app.Emit("setup.done", map[string]any{"ok": false})
				return
			}
			// 实际提供结果的源（只有一个源，这里如实取回它）：恢复文件必须与清单同源。
			endpoint, branch = res.Endpoint, res.Branch
			progress := func(stage string, done, total int64) {
				app.Emit("tools.progress", map[string]any{"name": "源文件恢复", "done": done, "total": total})
			}
			restored, err := sourcecheck.Restore(ctx, root, endpoint, branch, res.Remote.SHA, args.Files, progress)
			if err != nil {
				log.Error("从上游恢复源文件失败：%v", err)
				app.Emit("setup.done", map[string]any{"ok": false})
				return
			}
			log.OK("已从上游恢复 %d 个源文件：%s", len(restored), strings.Join(restored, "、"))
			// 同 source.clean：源码恢复**不再**触发编译（业主硬性要求"玩家环境绝不编译"），
			// 只复核一次预编译程序是否就位。
			if ready, _, ensureErr := ensurePrebuiltServer(root, log, app, "从上游恢复源文件后复核"); ensureErr != nil {
				log.Warn("恢复源文件后复核预编译服务端程序失败：%v", ensureErr)
			} else if ready {
				log.OK("源文件已恢复；服务端程序由预编译包提供，本机不做任何编译")
			}
		}()
		return map[string]any{"started": true}, nil
	})

	// 修复"整合包搬动后失效的配置路径"（local.json 里的 sqlite_path）。
	// 只改确认失效且整合包内确有正确位置的字段；绝不删除或重建任何数据目录。
	app.Handle("env.fixPaths", func(json.RawMessage) (any, error) {
		changed, err := envfix.Fix(repoRoot())
		if err != nil {
			log.Warn("修复配置路径失败：%v", err)
			return nil, err
		}
		if len(changed) == 0 {
			log.Info("配置路径无需修复")
			return map[string]any{"changed": []string{}}, nil
		}
		for _, c := range changed {
			log.OK("已修复配置路径：%s", c)
		}
		return map[string]any{"changed": changed}, nil
	})

	app.Handle("store.state", func(json.RawMessage) (any, error) {
		return map[string]any{"state": string(storeboot.Detect(repoRoot()))}, nil
	})

	app.Handle("store.init", func(json.RawMessage) (any, error) {
		root := repoRoot()
		if st := storeboot.Detect(root); st != storeboot.StateNoInit {
			return nil, fmt.Errorf("%s", storeboot.ExplainState(root, st))
		}
		if !bootRunning.CompareAndSwap(false, true) {
			return nil, fmt.Errorf("已有初始化任务在进行中")
		}
		go func() {
			defer bootRunning.Store(false)
			log.Info("开始落盘存档配置（SQLite：库文件由服务端首次连接时创建）…")
			res, err := storeboot.Initialize(storeboot.Options{Root: root}, log)
			if err != nil {
				log.Error("存档初始化失败：%v", err)
				app.Emit("store.init.done", map[string]any{"ok": false, "error": err.Error()})
				return
			}
			logStoreReady(log, root)
			app.Emit("store.init.done", map[string]any{"ok": true, "result": res})
		}()
		return map[string]any{"started": true}, nil
	})

	// ---------- 游戏会话编排（M3） ----------

	var session *run.Session
	var closeConfirmed atomic.Bool
	// onSessionIdle 是"会话刚刚停下来"的收口（见下面的赋值）：停止钩子挂在这里 ——
	// 手动「停止游戏」（Stop/StopBlocking）与「退出游戏后自动停服」（onClientGone）最后都会走到
	// run.Session 的同一个出口（s.set(PhaseIdle, …) → 这个 emit 回调），所以**不新增第二个停止机制**。
	var onSessionIdle func()
	getSession := func() *run.Session {
		if session == nil {
			session = run.New(repoRoot(), log, func(phase run.Phase, detail string) {
				app.Emit("game.phase", map[string]any{
					"phase":  string(phase),
					"detail": detail,
				})
				// 会话停下来 = "环境空闲"：排队中的服务端编译在这里接着做完
				// （业主 2026-10-06：「或者停止游戏监听到之后进行」）。
				if phase == run.PhaseIdle {
					onSessionIdle()
				}
			})
			// 需要玩家立刻看见的结论（例如"客户端没起来"）直接弹提示
			session.Alert = func(text string) {
				app.Emit("game.alert", map[string]any{"text": text})
			}
			// 停止之后端口仍被占用：把"是谁占着、能不能清"的结论交给界面，
			// 由界面弹「强制清理并继续」（同一个事件名与启动前校验共用）。
			session.PortBlocked = func() (any, string, string) {
				rep := portguard.Check(repoRoot())
				return rep, rep.Summary, portguard.CleanupHint(repoRoot(), rep)
			}
		}
		return session
	}

	// sessionBusy 报告"会话是不是正占着环境"（运行中/启动中/停止中都算）：
	//   - 阶段②（编译 + 发布 + 切换 server_binary）拿它当闸门（见 syncbuild.go）；
	//   - 阶段①（取/解压编译环境）**刻意不问它** —— 下载可以与会话并行（业主 2026-10-06）。
	// 为什么不把 PhaseError 算忙：报错态意味着上一次启动/停止失败了，环境通常没在跑；
	// 真有残留占用时 buildenv.Build 自己的"目标程序被占用"检查会挡住并说清原因。
	sessionBusy = func() bool {
		phase, _ := getSession().Status()
		return phase != run.PhaseIdle && phase != run.PhaseError
	}

	// guardIdle 在"会替换正在被使用的文件"的动作前检查会话状态。
	//
	// 为什么必须有：服务端程序就是这份源码编出来的，环境运行时
	//   ① Windows 不允许覆盖运行中的 exe —— 编译成功也发不出去；
	//   ② 换掉源码/内层 PVF 会让"源码已更新、跑的还是旧程序"这种半更新状态落地，
	//      下次启动直接 `flag provided but not defined` 失败。
	// 原先只有 update.switch 挡了这一步，而玩家最常点的 update.apply 反而没有守卫
	//（2026-10-04 审计发现）。
	guardIdle = func(what string) error {
		if sessionBusy() {
			return fmt.Errorf("游戏环境正在运行，请先点「停止游戏」再%s", what)
		}
		return nil
	}

	// pairRepairGate 是"配对修复"之前的调度闸门（实现见 syncbuild.go 的 repairMismatchedPair）。
	//
	// 2026-10-06 业主两条硬要求（不要 python / 其它玩家更新启动器后要能正常玩）落地时的必然约束：
	// 修复会替换 configs/** 与（必要时）bin/*.exe，所以它和 guardIdle 一样**必须**先确认环境空闲，
	// 并且不能与阶段②（编译 + 发布 + 切换 server_binary，同样在写 bin/*.exe）同时进行。
	pairRepairGate = func() error {
		if sessionBusy() {
			return fmt.Errorf("游戏环境正在运行：先点「停止游戏」，启动器随后会自动按发布源修复启动配对" +
				"（只取回受管资源，几 MB；修完再点「开始游戏」即可）")
		}
		if buildTask.Stage() == buildqueue.StageBuild {
			return fmt.Errorf("服务端正在编译（编完会自动复核「程序 ⇄ 配置」这一对）：稍等一下再点「开始游戏」")
		}
		return nil
	}

	// onSessionIdle 的赋值：会话一停下来就检查有没有排队的编译。
	//
	// 位置：必须在 getSession 之后（它引用 getSession 的那份会话），
	// 而 getSession 的 emit 回调只在**运行时**调用它，所以先声明后赋值是安全的。
	onSessionIdle = func() {
		if launcherQuitting.Load() {
			// 正在退出：排队的编译/更新落地不再开始（进程内状态，不续传 —— 业主 2026-10-06 认可）。
			// 但要在日志里留一句，免得"关掉再打开发现什么都没编/什么都没更新"变成一个谜。
			if buildTask.Pending() {
				log.Info("启动器正在退出：已排队的服务端编译不再开始（下次点「强制编译服务端」即可）")
			}
			if updateTask.Pending() {
				log.Info("启动器正在退出：已暂存的服务端更新不再落地（暂存区保留在盘上，下次点「应用更新」零请求即可落地）")
			}
			return
		}
		// 停止后自动编译（runQueuedCompile 里会打出「停止后自动编译…」那一行）。
		runQueuedCompile(repoRoot(), log, app, buildTask, triggerStop)
		// 同一个收口：已暂存、等空闲窗口的服务端更新在这里落地（几秒的本地复制，不联网）。
		if runQueuedUpdate != nil {
			runQueuedUpdate(triggerStop)
		}
	}

	// 「从源码编译服务端」的唯一 RPC 入口（开发者页的「只下载编译环境 / 下载并编译」）。
	//
	// 位置要求：必须在 guardIdle 赋值之后（Go 词法作用域先声明后引用）。
	// 2026-10-05 真机缺陷：这一行以前根本不存在 —— 界面点编译得到
	// 「未知方法: server.buildFromSource」，整条从源码编译能力等于不存在。
	registerBuildSource(app, log, func(what string) error { return guardIdle(what) })

	// 「MOD 工具」页的唯一入口（列表 / 导入 / 导出 / 删除 / 批量安装 / 批量卸载）。
	//
	// 位置要求与上面那条相同：批量安装可能就地编译服务端，必须在 guardIdle 赋值之后注册。
	// 2026-10-06：原来的「汉化补丁」勾选框（mods.status / mods.set）随业主决策下线。
	registerModlib(app, log, func(what string) error { return guardIdle(what) })

	// ---------- 存档页（业主 2026-10-06：「存档可以读取到的话加回来」） ----------
	//
	// 这一页在 1.6.10 初版被摘掉，是因为它当时调的 save.* / storage.syncInfo 后端一个都不存在
	// （点了必然报"未知方法"）。现在后端补上了真实现，入口才重新有意义。
	//
	// 三条硬规矩（实现都在 internal/savestore，这里只是接线）：
	//  ① 导出/备份只走**只读快照**（mode=ro + VACUUM INTO）。活存档是 WAL 模式、最新改动可能
	//     整段还躺在 -wal 里（现场实测主文件 737 KB / 未 checkpoint 的 -wal 3 MB），按路径抄
	//     主文件得到的是残档（打开就报 database disk image is malformed）；
	//  ② 导入/删除**先验证、再备份、后原子替换（删除则是后移除）**，任一步失败都不留半成品；
	//  ③ 会话在跑就绝不替换/删除存档 —— 走 guardIdle 与 savestore.CheckIdle 两层。
	//
	// 位置要求：必须在 guardIdle 赋值之后（下面的导入/删除两个写入口要用它）。

	// saveInfo 是存档状态快照（页面三行状态 + 三个按钮的可用性都读它）。
	saveInfo := func() (map[string]any, error) {
		root := repoRoot()
		path := config.StorageDBPath(root)
		configured := config.SQLitePathConfigured(root)
		running := sessionBusy()
		st, err := savestore.DescribeWith(path, running, configured, nil)
		if err != nil {
			return nil, err
		}
		return map[string]any{
			"path":            st.Path,
			"dir":             st.Dir,
			"backupDir":       st.BackupDir,
			"defaultLocation": config.DefaultStorageDBPath(root),
			"exists":          st.Exists,
			"size":            st.Size,
			"sizeText":        savestore.HumanSize(st.Size),
			"modifiedAt":      st.ModifiedAt,
			"readable":        st.Readable,
			"integrityOK":     st.IntegrityOK,
			"looksLikeDFO":    st.LooksLikeDFO,
			"tables":          st.Tables,
			"requiredTables":  len(savestore.RequiredTables),
			"sessionRunning":  st.SessionRunning,
			"configured":      st.Configured,
			"exportable":      st.Exportable(),
			"importable":      st.Importable(),
			"deletable":       st.Exportable() && !st.SessionRunning,
			"reason":          st.Reason,
			"message":         st.Message,
		}, nil
	}

	// 存档状态：页面上的「存档位置 / 存档状态 / 大小与最后写入」都读它。
	app.Handle("store.saveInfo", func(json.RawMessage) (any, error) {
		return saveInfo()
	})

	// 导出存档：弹「另存为」→ 只读快照写过去 → 复验 → 报告最终路径与大小。
	//
	// 为什么用 HandleAsync：另存为对话框是**模态**的，会阻塞调用线程直到玩家选完；
	// 走同步通道会把 WebView2 的 UI 线程一起卡住（窗口看起来像死了）。
	// 不弹进度遮罩：这一步是本地几毫秒的事（业主口径：导出不要模态进度）。
	app.HandleAsync("store.export", func(json.RawMessage) (any, error) {
		root := repoRoot()
		savePath := config.StorageDBPath(root)
		running := sessionBusy()
		st, err := savestore.DescribeWith(savePath, running, config.SQLitePathConfigured(root), nil)
		if err != nil {
			return nil, err
		}
		if !st.Exportable() {
			return nil, fmt.Errorf("当前存档不可导出：%s", st.Reason)
		}
		dest, err := win32.PickSaveFile(0, "导出存档（保存为 SQLite 数据库文件）",
			filepath.Dir(savePath), "dfolan-"+time.Now().Format("20060102-150405")+".sqlite3", "sqlite3",
			win32.FileFilter{Label: "SQLite 存档 (*.sqlite3)", Pattern: "*.sqlite3"},
			win32.FileFilter{Label: "所有文件 (*.*)", Pattern: "*.*"})
		if err != nil {
			log.Warn("打开「另存为」对话框失败：%v", err)
			return nil, err
		}
		if dest == "" {
			return map[string]any{"cancelled": true}, nil // 玩家取消：不是错误
		}
		res, err := savestore.Export(savestore.ExportOptions{
			SavePath:       savePath,
			Dest:           dest,
			SessionRunning: running,
		})
		if err != nil {
			log.Warn("导出存档失败：%v", err)
			return nil, err
		}
		log.OK("存档已导出（只读快照，含未 checkpoint 的改动）：%s（%s）",
			res.Path, savestore.HumanSize(res.Size))
		return map[string]any{
			"path":     res.Path,
			"size":     res.Size,
			"sizeText": savestore.HumanSize(res.Size),
			"source":   res.Source,
			"backend":  res.Backend,
		}, nil
	})

	// 导入存档：弹「打开」→ 校验候选 → 自动备份当前存档 → 原子替换 → 复验。
	app.HandleAsync("store.import", func(json.RawMessage) (any, error) {
		root := repoRoot()
		savePath := config.StorageDBPath(root)
		// 会话守卫放在最前面（连弹对话框之前就问）：游戏在跑时不该让玩家白选一遍文件。
		if err := guardIdle("导入存档"); err != nil {
			log.Warn("导入存档被拒绝：%v", err)
			return nil, err
		}
		running := sessionBusy()
		// 目标目录先建出来：存档还不存在时它可能还没有，否则替换会失败在
		// "系统找不到指定的路径"这种离原因很远的地方。
		if err := savestore.EnsureParentDir(savePath); err != nil {
			return nil, err
		}
		candidate, err := win32.PickFile(0, "选择要导入的存档（SQLite 数据库文件）",
			filepath.Dir(savePath),
			win32.FileFilter{Label: "SQLite 存档 (*.sqlite3)", Pattern: "*.sqlite3"},
			win32.FileFilter{Label: "所有文件 (*.*)", Pattern: "*.*"})
		if err != nil {
			log.Warn("打开存档选择对话框失败：%v", err)
			return nil, err
		}
		if candidate == "" {
			return map[string]any{"cancelled": true}, nil
		}
		res, err := savestore.Import(savestore.ImportOptions{
			SavePath:       savePath,
			Candidate:      candidate,
			SessionRunning: running,
		})
		if err != nil {
			log.Warn("导入存档失败：%v", err)
			return nil, err
		}
		if res.Backup != "" {
			log.OK("存档已导入：%s（导入前的存档已备份在 %s，可随时找回）", savePath, res.Backup)
		} else {
			log.OK("存档已导入：%s（原本没有存档，无需备份）", savePath)
		}
		return map[string]any{
			"path":       res.Path,
			"size":       res.Size,
			"sizeText":   savestore.HumanSize(res.Size),
			"candidate":  res.Candidate,
			"backup":     res.Backup,
			"backupNote": res.BackupNote,
			"characters": res.Characters,
			"accounts":   res.Accounts,
			"verified":   res.Verified,
		}, nil
	})

	// 删除存档：**先备份、后移除**，且必须显式确认。
	//
	// 后端侧的确认参数（confirm=true）不是走形式：界面点了「确认删除」才会带上它，
	// 这样误调用/脚本调用不可能把玩家唯一一份存档删掉。真正的防手滑在界面那一次
	// 二次确认上（先点开确认面板、再点「确认删除」）。
	app.HandleAsync("store.delete", func(p json.RawMessage) (any, error) {
		var args struct {
			Confirm bool `json:"confirm"`
		}
		_ = json.Unmarshal(p, &args)
		if err := guardIdle("删除存档"); err != nil {
			log.Warn("删除存档被拒绝：%v", err)
			return nil, err
		}
		root := repoRoot()
		savePath := config.StorageDBPath(root)
		res, err := savestore.Delete(savestore.DeleteOptions{
			SavePath:       savePath,
			Confirm:        args.Confirm,
			SessionRunning: sessionBusy(),
		})
		if err != nil {
			log.Warn("删除存档失败：%v", err)
			return nil, err
		}
		if res.Deleted {
			// 这一行就是业主口径里那句「备份在 <path>，可随时找回」。
			log.OK("存档已删除（备份在 %s，可随时找回）：%s", res.Backup, res.Path)
		} else {
			log.Info("删除存档：%s", res.Message)
		}
		return map[string]any{
			"path":            res.Path,
			"deleted":         res.Deleted,
			"message":         res.Message,
			"backup":          res.Backup,
			"backupSize":      res.BackupSize,
			"backupSizeText":  savestore.HumanSize(res.BackupSize),
			"size":            res.Size,
			"sizeText":        savestore.HumanSize(res.Size),
			"removedSidecars": res.RemovedSidecars,
		}, nil
	})

	// pruneCaches 是"缓存用后即清"的统一入口（用户规则 2026-10-04）。
	// includeBuildCache 只在"刚编译过"的场景传 true：清掉包内的 Go 构建缓存。
	pruneCaches := func(includeBuildCache bool, reason string) cacheclean.Result {
		root := repoRoot()
		if root == "" {
			return cacheclean.Result{}
		}
		if err := guardIdle("清理缓存"); err != nil {
			return cacheclean.Result{}
		}
		res := cacheclean.Prune(cacheclean.Options{
			Root:              root,
			Log:               log,
			IncludeBuildCache: includeBuildCache,
		})
		if res.Freed > 0 {
			log.OK("%s：已清理 %d 项缓存，释放约 %s（%s）",
				reason, len(res.Removed), cacheclean.HumanMB(res.Freed), strings.Join(res.Removed, "、"))
		}
		return res
	}

	// 启动后静默清一次：缓存不该随着"每次更新/每次编译"越攒越大。
	go func() {
		time.Sleep(3 * time.Second)
		pruneCaches(false, "启动清理")
	}()

	// ---------- 服务端更新：暂存 → 空闲窗口落地（业主 2026-10-06 的三段式） ----------
	//
	// applyStaged 是"落地"这件事的**唯一执行体**：进来之前所有文件都已经在暂存区备好并校验过
	// （见 internal/update.Stage / VerifyStage），所以这里只有本地复制/删除 + 写基线，秒级完成、
	// **期间不联网**；中途失败仍然整体回滚。调用方必须已经保证会话空闲（单飞位由 updateTask 管）。
	applyStaged = func(u *stagedUpdate) {
		if u == nil {
			return
		}
		// 落地单独算预算：暂存（下载）可能已经用掉几分钟，共用一个截止时间会把落地掐断。
		ctx, cancel := context.WithTimeout(context.Background(), 15*time.Minute)
		defer cancel()
		log.Info("开始把已暂存的%s落地（%d 个文件已备好并校验；本地复制，不再联网）…",
			u.what, u.stage.Staged)
		out, err := update.ApplyStaged(ctx, u.opt, u.res, u.stage)
		if err != nil {
			// 落地失败仍然整体回滚（活树回到更新前），暂存区保留，重点一次即可重试。
			log.Error("%s失败（已回滚）：%v", u.what, err)
			app.Emit("update.done", map[string]any{"ok": false, "error": err.Error(),
				"switched": u.switched, "action": u.action, "staged": u.stage.Staged, "stage_failed": false})
			return
		}
		// 服务端程序这一步（编译 / 按发布清单取预编译）的结论，最后要跟着 update.done 交出去。
		// 跳过落地（变化都在 server/ 之外）时不编译，这一位保持 true。
		programOK, programErr := true, ""

		if out.Skipped {
			if n := len(out.Preserved); n > 0 {
				log.OK("本次清单里的 %d 个文件都是本地改动，已全部保留（基线推进到 %s）",
					n, u.res.Remote.ShortSHA)
			} else {
				log.OK("本次变化都在 server/ 之外，已跳过（基线推进到 %s）", u.res.Remote.ShortSHA)
			}
		} else {
			log.OK("%s完成：新增 %d / 更新 %d / 删除 %d / 未变 %d / 保留本地改动 %d（备份见 %s）",
				u.what, out.Added, out.Updated, out.Deleted, out.Unchanged, len(out.Preserved), out.Backup)
			if len(out.Preserved) > 0 {
				// 业主 2026-10-06 口径：本地修改的更新要保留。放过清单已经落盘（见 localguard.go），
				// 这里再说一句"下次怎么强制对齐"，免得有人以为是更新没做完。
				log.Info("被保留的本地改动不会被后续同步覆盖；要强制对齐上游，用环境变量 %s=1 再同步一次（清单见 %s）",
					update.ForceEnv, update.PreservedReportPath(u.root))
			}
			if len(out.Aligned) > 0 {
				// 两边都改的冲突文件：不再保留本地版（保留会导致新旧混装/编译失败），已对齐上游；
				// 本地版在本次落地前已整体备份（out.Backup），可找回。
				paths := out.Aligned
				if len(paths) > 8 {
					paths = paths[:8]
				}
				log.Warn("%d 个本地改动文件因上游本次提交也修改（两边都改），已按上游目标对齐；本地版已备份（%s），可找回：%s",
					len(out.Aligned), out.Backup, strings.Join(paths, "、"))
			}
			if len(out.Cleaned) > 0 {
				log.Info("已清理过期暂存/缓存：%s", strings.Join(out.Cleaned, "、"))
			}
			// 源码已经换成新的，盘上的服务端程序还是旧的（bin/*.exe 不在更新范围内，上游 .gitignore
			// 排除了它）。所以同步成功后**必须**把程序弄到位 —— 业主 2026-10-05 口径：
			// 「手动点击更新到最新则应该自动编译」。判据与两条路的处置都收敛在 ensureServerProgram。
			reason := "服务端源码刚刚更新"
			if u.action == "follow" {
				reason = "已同步服务端源码到最新"
			} else if u.action == "rollback" {
				reason = "已回退服务端源码版本"
			}
			// 业主 2026-10-10 口径：「同步完先等它编译一次再收工」。这一步本来就是同步的 ——
			// 下面那句 update.done 跑不到它前面，文件落地后一定要等程序这条路走完才收工。
			// 这里要修的是**结论**：以前无论程序最后有没有就位，update.done 一律报 ok:true，
			// 界面就同时弹出「服务端更新完成」和「服务端程序没能更新」两句互相打脸的话，
			// 而取预编译程序那条路（本机没有编译环境）失败时连一句提示都没有。
			if ready, compiled, progErr := ensureServerProgram(u.root, log, app, reason); progErr != nil {
				programOK, programErr = false, progErr.Error()
				log.Warn("更新完成，但服务端程序没有就位（下次启动可能因源码与程序不匹配失败）：%v", progErr)
			} else if !ready {
				programOK, programErr = false, "服务端程序没有就位（本机没有编译环境，预编译程序也没能取回）"
				log.Warn("更新完成，但服务端程序没有就位：%s", programErr)
			} else if compiled {
				log.Info("更新后已按源码编译本地服务端：之后「开始游戏」用的就是这份新程序")
			} else {
				log.Info("已确认预编译服务端程序就位（本机未备齐编译环境，不编译）")
			}
			// 同步收掉这次更新留下的可再生缓存（旧备份/过期 PVF 归档缓存）。
			pruneCaches(false, "更新后清理")
		}
		app.Emit("update.done", map[string]any{
			"ok": true, "sha": out.NewSHA, "added": out.Added,
			"updated": out.Updated, "deleted": out.Deleted, "skipped": out.Skipped,
			"preserved": len(out.Preserved), // 本地改动被保留的个数（界面暂未展示，先如实带出来）
			"switched":  u.switched, "action": u.action,
			// 服务端程序这一步的结论：文件落地成功 ≠ 能启动。界面按这两个键选措辞，
			// 不再把"程序没就位"报成一句「服务端更新完成」。
			"program_ok":    programOK,
			"program_error": programErr,
		})
	}

	// runQueuedUpdate 是"排队的更新落地"的执行体：会话空闲之后（停止钩子或启动前检查）唯一的入口。
	//
	// 与编译那条路（runQueuedCompile）共用同一个收口，日志里点名是谁触发的：
	//
	//	triggerStop  —— 会话停止（手动「停止游戏」或「退出游戏后自动停服」）之后的收口；
	//	triggerStart —— 启动会话之前发现还有已暂存、等待落地的更新。
	//
	// 没有排队时什么都不做（返回 false）—— 停止是高频动作，不能每次都在日志里写一行。
	runQueuedUpdate = func(trigger string) bool {
		// 先抢单飞位再取待办：反过来的话，"取走待办"与"开始落地"之间会有一个空档，
		// 玩家正好在这时点「开始游戏」就会让会话跑在一个正在被替换的活树上。
		if !updateTask.Begin() {
			return false
		}
		pendingMu.Lock()
		u := pendingUpdate
		pendingUpdate = nil
		pendingMu.Unlock()
		if u == nil {
			updateTask.End()
			return false
		}
		updateTask.TakePending() // 清掉"待落地"标记（下面这次就是它的执行）
		label := "停止后自动把已暂存的服务端更新落地"
		if trigger == triggerStart {
			label = "启动前把已暂存的服务端更新落地"
		}
		log.Info("%s（%d 个文件，本地复制、不再联网）…", label, u.stage.Staged)
		go func() {
			defer updateTask.End()
			applyStaged(u)
		}()
		return true
	}

	// server.pairRepair：「修复」按钮的**唯一**入口（异步：修复要联网取 1~2 个受管包，几秒到几十秒）。
	//
	// 业主 2026-10-06 决策（原话）：「不需要（打开启动器时静默自愈），只需要在有问题的时候提示玩家，
	// 然后给出修复或取消按钮即可」—— 所以这个 RPC 的**唯一**调用者是界面上的「修复」按钮：
	// 启动路径（game.start）只返回一份"要玩家决定"的载荷，更新/编译收尾只推同一条事件
	// （pairDecisionEvent），三处都不再自己动手。玩家点「取消」= 前端一个 API 都不调 ⇒ 零动作。
	//
	// 用 HandleAsync（与 store.import / store.delete 同一手法）：修复期间界面不能被冻住，
	// 进度走两条**非模态**出口 —— 运行日志（internal/resources 逐文件写，含备份路径）与
	// 「开始游戏」旁那句既有提示（prebuilt.progress）。刻意**不用** buildenv.progress /
	// server.rebuild.*：那两套的措辞是"后台准备编译环境"/"强制编译完成"，这次根本没编译，用了就是骗玩家。
	app.HandleAsync(pairRepairRPC, func(json.RawMessage) (any, error) {
		root := repoRoot()
		log.Info("玩家选择「修复」：按发布源把「服务端程序 ⇄ 启动配置」这一对换成同一版" +
			"（只取回受管包；换前先备份、换完重新问一次程序本人）…")
		if err := repairMismatchedPair(context.Background(), root, log, app, pairRepairGate); err != nil {
			// 大声失败：internal/pairfix 的文案里写清了换了哪些文件、备份在哪、下一步做什么。
			log.Error("按发布源修复「服务端程序 ⇄ 启动配置」失败：%v", err)
			return nil, err
		}
		// 复核刚换完文件的这一对：丢掉按 (程序 mtime+size, 配置 mtime) 失效的旧结论，
		// 重新问一次程序本人 —— 体检行（server.profile）随后那次读取读到的就是这一次的结论。
		check.ForgetProfileVerdict(root)
		if m := check.PairCheck(root); m != nil {
			// 理论上到不了（EnsureMatching 只在复核通过时才返回 nil）：如实报出来，绝不假装成功。
			return nil, m.Err
		}
		return map[string]any{"ok": true, "note": pairfix.LastRepairNote(root)}, nil
	})

	app.Handle("game.start", func(p json.RawMessage) (any, error) {
		var args struct {
			Mode string `json:"mode"`
		}
		_ = json.Unmarshal(p, &args)
		if args.Mode == "" {
			// 启动档位来自开发者设置（原生 / 调试）；前端不再用独立按钮传参。
			args.Mode = run.ModeCompat
			if config.LaunchMode(repoRoot()) == config.LaunchModeDebug {
				args.Mode = run.ModeInteractive
			}
		}
		// 服务端更新正在落地 / 已暂存就绪：绝不能让会话起在一个"正在被替换"或"还没换完"的
		// 源码树上（这是本次改动要消除的那个窗口）。落地是秒级的本地复制，等它做完再点即可。
		if updateTask.Applying() {
			return nil, fmt.Errorf("服务端更新正在落地（文件都已暂存好，只是本地复制，几秒钟）：稍等一下再点「开始游戏」")
		}
		if updateTask.Pending() {
			runQueuedUpdate(triggerStart)
			return nil, fmt.Errorf("发现一次已暂存、等待落地的服务端更新：正在应用（几秒钟），完成后再点「开始游戏」")
		}
		// 启动前的编译调度检查（业主 2026-10-06 追加：「仍必须在环境空闲时可以在启动前检查
		// 是否存在候选，或者停止游戏监听到之后进行」）：
		//   · 阶段②正在编译 → 本次不启动（不能在编译/切换进行中把会话拉起来）；
		//   · 有排队的编译（环境已备齐）→ 立刻在后台开始编译，本次不启动；
		//   · 盘上有"已编好但没启用"的候选程序 → 先发布并切过去，会话用最新构建。
		// **只做本地动作**：编译环境没物化时它一个字都不做（不下载、不编译），
		// 「开始游戏」绝不会被这一步拖住或挡住（守卫测试钉住这条路不编译）。
		if startErr := beforeSessionStart(repoRoot(), log, app, buildTask); startErr != nil {
			return nil, startErr
		}
		// 2026-10-05 业主硬性要求：启动游戏这条路上**绝不编译**。盘上缺预编译服务端程序
		// （从 git 走的分发包天生不带 server/work/dfo-lan/bin/）时就地按清单取回；已就位时
		// 这一步零开销（只 stat + 一次 --help 能力探测，不发任何请求）。
		//
		// 必须放在下面的体检守卫**之前**：缺 server-bin 的包往往同时也缺网络隔离探针
		// （server/work/dfo_probe_tools/probe.exe 同样是 .gitignore 排除的产物），体检会判
		// error 并把玩家挡在"自动补齐"之外 —— 那样这一步永远走不到。
		if _, _, ensureErr := ensurePrebuiltServer(repoRoot(), log, app, "开始游戏前检查"); ensureErr != nil {
			return nil, ensureErr
		}
		// 客户端没配好就别往下走：界面上按钮本来就是灰的，这里是 RPC 层的兜底
		// （界面没刷新、或玩家用「仅启动服务端」以外的入口直接调用时）。
		if args.Mode != run.ModeServerOnly {
			if dir := config.ClientDir(repoRoot()); dir == "" || len(missingClientFiles(dir)) > 0 {
				return nil, fmt.Errorf("还没有配置好游戏客户端：请先点「选择 DFO.exe…」选中游戏目录里的 " +
					"DFO.exe（它旁边应有 Script.pvf / sk.dat）")
			}
		}
		// 程序 ⇄ 配置守卫（2026-10-06 现场 01:54）：会话编排程序在加载 configs/pvf-default.json 时
		// 不认识某些键就直接退出（「Unknown profile key or invalid value: …」），而那一步在这下面那次
		// 体检之后、会话真正开始之前 —— 玩家看到的只有一句"启动失败"。所以这里先用同一条判据挡下，
		// 并给出**方向准确**的处置（重编 / 取匹配的受管资源 / 删掉配置里那个键），而不是让他去猜。
		//
		// 位置：必须在 ensurePrebuiltServer 之后（那一步可能刚补上/换掉程序，这一对可能因此变好），
		// 且必须在下面那次体检之前 —— 它给出的信息比"环境体检未通过（N 项错误）"具体得多。
		//
		// 2026-10-06 业主决策（原话）：「不需要（打开启动器时静默自愈），只需要在有问题的时候提示玩家，
		// 然后给出修复或取消按钮即可」—— 所以这条路**不再自动修复**，也**不是报错**：
		// 守卫证明这一对读不通时，game.start 直接返回一份"要玩家决定"的结构化结果（界面弹
		// 「修复 / 取消」确认框，见 app.js 的 showPairDecision）。在玩家选择之前**一个字节都不写**：
		// 取包与替换只在 server.pairRepair 里，而它只由「修复」按钮触发。
		if m := check.PairCheck(repoRoot()); m != nil {
			log.Warn("启动配置与服务端程序不匹配（%d 个键）：等待玩家在界面上选择「修复」或「取消」"+
				"（在此之前不会改动任何文件，也没有发起任何请求）", len(m.Keys))
			payload := pairDecisionPayload(repoRoot(), m, "start")
			// 载荷必须包在 decision 这一层里：界面的 startGame 读的是 r.decision，
			// 而事件那条路（server.pairDecision）才是整份载荷直接进 showPairDecision。
			// 从前这里把载荷摊平返回，「修复 / 取消」在点「开始游戏」这条路上一次都没弹过
			// —— 玩家只看到一句"启动失败"，而守门用例只查界面文本，查不出这条断线。
			return map[string]any{"decision": payload, "started": false}, nil
		}
		// 已装的 mod ⇄ 当前服务端程序（业主 2026-10-12 定档：安装回报 + 起前一键去编译）。
		//
		// 为什么要挡在这：装了带 Go 钩子的 mod、而盘上那颗程序里没有它时，服务端进程会被它
		// 自己的 fail-closed 守卫顶死（「mod 声明与注册不一致」：声明了却没注册），玩家看到的
		// 只是客户端永远停在连接界面。这句事实在 MOD 列表那一列早就有，但没人会在启动前去翻它。
		//
		// 位置：必须在 ensurePrebuiltServer 之后（那一步可能刚换上/补上一颗程序，缺口是它造成的），
		// 且在体检之前 —— 它给出的处置比"环境体检未通过"具体得多。
		//
		// 这里**不编译、不写盘**：编译只在玩家点「编译并继续」之后由 server.rebuild 发起
		//（与「修复 / 取消」同一口径：不许静默自愈，要人决定）。
		if rep, gapErr := modCompileGaps(repoRoot()); gapErr != nil {
			// 判据本身读不到（mod 库目录异常等）⇒ 这一条**没判成**：在日志里留痕后放行。
			// 不因为一条没跑成的检查把玩家锁在门外，也绝不把它写成"已确认程序里有它们"。
			log.Info("没能确认已装的 mod 是否都在当前服务端程序里（%v）：这一条没判成，本次不拦截", gapErr)
		} else if len(rep.Gaps) > 0 {
			log.Warn("开始游戏前发现 %d 个已装的服务端层 mod 不在当前服务端程序里（%s）："+
				"等待玩家选择「编译并继续」或「取消」，这一步没有发起编译、也没有改动任何文件",
				len(rep.Gaps), modGateIDs(rep.Gaps))
			return map[string]any{"compileGate": modGatePayload(&rep), "started": false}, nil
		}
		// 启动前快速体检守卫（约 30ms）：存在 error 级问题则拒绝启动。
		// 静默执行（不写日志面板）：结论会通过下面的报错或后续启动日志体现。
		res := check.Run(check.Options{RepoRoot: repoRoot()}, nil, nil)
		if res.Error > 0 {
			return nil, fmt.Errorf("环境体检未通过（%d 项错误），请先修复后再启动", res.Error)
		}
		// 启动前的端口 / 残留进程校验（2026-10-05 业主新增）。
		//
		// 为什么放在体检之后、拉起会话之前：体检判的是"环境齐不齐"，这一关判的是
		// "现在这一秒能不能真的绑上端口"。上一次停止没停干净（网关端口还占着、或
		// 某个 wireprobe/probe 还在跑）时，网关起来 30~40 秒后才会失败
		// （gateway.err 里那种"写不出 ready.json 就退出"），玩家白等一场。
		//
		// 2026-10-05 现场修订（Fix 1）：挡路的是**我们自己**的残留时，闸门会先自动清掉再复测
		// （现场里那个 wireprobe-listenfix.exe · PID 26048），不再让玩家点一次「强制清理」；
		// 外人占着或清不掉时，走的仍是原来那条确认流程（文案与事件名不变）。见 internal/startgate。
		if err := startgate.Run(repoRoot(), log, app.Emit); err != nil {
			return nil, err
		}
		s := getSession()
		// 游戏模式：默认「按角色」——不注入 DFO_ODYSSEY_MODE，服务端按角色存档投影
		// （internal/character/odyssey.go 的空变量分支）；只有强制档才注入 0 / 1。
		gameMode := config.GameMode(repoRoot())
		env := config.GameModeEnv(gameMode)
		// 2026-10-05 业主决策"没有 python、不留回退"：以前这里会在"服务端脚本是旧版"时
		// 自动降级为「强制奥德赛」，那条回退已删除 —— Go 编排固定按角色存档投影，不再看
		// DFO_ODYSSEY_MODE（见 config.ServerSupportsPerRoleMode 的注释）。
		if env != "" {
			s.Env = []string{env}
		} else {
			s.Env = nil
		}
		// 登录账号：同样只在"不是默认账号"时才注入 DFO_ACCOUNT —— 默认账号一个键都不加，服务端
		// 用它自己的缺省名，这条路径与加功能之前逐字节相同。走变量而不走命令行参数：旧的服务端
		// 二进制会忽略认不出的变量（继续登录它自己的默认账号），而不认识的参数会被能力探测剪掉，
		// 两种情况下界面上都是"选了新账号但登的还是旧账号"，变量这一条至少不会伪装成已生效。
		account := config.Account(repoRoot())
		if accountEnv := config.AccountEnv(account); accountEnv != "" {
			s.Env = append(s.Env, accountEnv)
			log.Info("本次以账号「%s」登录（服务端程序早于该功能时仍会登录「%s」）", account, config.AccountDefault)
		} else {
			log.Info("本次以默认账号「%s」登录", config.AccountDefault)
		}
		// 关闭游戏后自动停服：只对"带客户端的会话"有意义；「仅启动服务端」这一档
		// 本来就没有客户端，打开它只会让监控等一个永远不来的进程，所以按档位关掉。
		s.AutoStopOnClientExit = config.AutoStopClientExit(repoRoot()) && args.Mode != run.ModeServerOnly
		log.Info("本次以「%s」模式启动", config.GameModeLabel(gameMode))
		extensions, err := autofire.Load(repoRoot())
		if err != nil {
			return nil, fmt.Errorf("读取自动拾取设置失败：%w", err)
		}
		// Lua 奖励规则脚本目录：把**权威地址**直接注入服务端进程
		// （DFO_REWARD_SCRIPTS_DIR=<启动器根>/mods）。服务端侧按它的优先级直接命中，
		// 不必再按相对路径猜（见 modkit.RewardScriptsEnv / modkit.RewardScriptsDir）。
		s.Env = append(s.Env, modkit.RewardScriptsEnv(repoRoot()))
		pickupEnv := "DFO_AUTO_PICKUP=0"
		if extensions.AutoPickup {
			pickupEnv = "DFO_AUTO_PICKUP=1"
			log.Info("已请求开启本机掉落自动入包（需配套服务端，完整重启环境后生效）")
		}
		s.Env = append(s.Env, pickupEnv)
		if s.AutoStopOnClientExit {
			log.Info("已开启「关闭游戏后自动停止服务端」：退出游戏客户端后会自动停掉服务端环境")
		}
		if err := s.Start(args.Mode); err != nil {
			return nil, err
		}
		return map[string]any{"started": true}, nil
	})

	// cache.clean：手动清理缓存（「快捷」页的按钮）。跟着"用后即清"的规则走，
	// 但允许玩家主动再清一次（例如想知道到底占了多少、或刚跑过一次编译）。
	app.Handle("cache.clean", func(json.RawMessage) (any, error) {
		if err := guardIdle("清理缓存"); err != nil {
			return nil, err
		}
		res := pruneCaches(true, "手动清理")
		return map[string]any{
			"freed_bytes": res.Freed,
			"freed_human": cacheclean.HumanMB(res.Freed),
			"removed":     res.Removed,
			"kept":        res.Kept,
		}, nil
	})

	app.Handle("game.stop", func(json.RawMessage) (any, error) {
		err := getSession().Stop()
		if err == nil {
			return map[string]any{"stopping": true}, nil
		}
		// 停止没做完最常见的一种是"游戏网关端口还被占着"。把结构化占用者清单推给界面，
		// 让它弹「强制清理」的确认框；界面拿不到事件时，日志里的文字结论照样能读。
		var blocked *run.PortBlockedError
		if errors.As(err, &blocked) {
			app.Emit("game.portBlocked", map[string]any{
				"where":  "stop",
				"report": blocked.Report,
				"hint":   blocked.Hint,
			})
		}
		return nil, err
	})

	// game.forceClean：把挡住环境的残留**强清**掉（界面上的「强制清理」按钮）。
	//
	// 语义边界（重要）：
	//   - 只结束**本项目自己人**的进程（服务端 / 会话编排 / 探针，见 internal/portguard 的
	//     killable 判定）与挡住网关端口的自家占用；不认识、不属于本项目的进程一律只报不杀；
	//   - 由界面显式确认后才调用（二次确认），启动器不会自动杀任何东西；
	//   - 行动前后都给出同一套结论（清了哪些 PID、还剩谁占着），失败也如实返回而不是抛错 ——
	//     清不掉的时候，玩家最需要的是"还剩谁占着"，不是一句 error。
	app.Handle("game.forceClean", func(json.RawMessage) (any, error) {
		root := repoRoot()
		before := portguard.Check(root)
		log.Info("强制清理：%s", before.Summary)
		rep := portguard.Kill(root)
		if len(rep.Killed) > 0 {
			log.OK("强制清理：已结束残留进程 PID %v", rep.Killed)
		}
		if len(rep.Failed) > 0 {
			log.Warn("强制清理：有 %d 个进程没能结束：%s", len(rep.Failed), strings.Join(rep.Failed, "、"))
		}
		if rep.BlockedNow() {
			log.Warn("强制清理后端口仍被占用：%s", rep.Summary)
		} else {
			log.OK("强制清理完成：%s", rep.Summary)
		}
		return map[string]any{
			"report":  rep,
			"blocked": rep.BlockedNow(),
			"hint":    portguard.CleanupHint(root, rep),
			"summary": rep.Summary,
		}, nil
	})

	app.Handle("game.status", func(json.RawMessage) (any, error) {
		s := getSession()
		s.Refresh()
		phase, detail := s.Status()
		return map[string]any{"phase": string(phase), "detail": detail}, nil
	})

	// 关闭窗口守卫（M3.1：改为**应用内**对话框，不再用原生 MessageBox）：
	// 环境在运行时拦截本次关闭，推事件让 UI 弹窗；用户选择后经 app.closeChoice 收口。
	app.SetCloseGuard(func() bool {
		if closeConfirmed.Load() {
			return true
		}
		s := getSession()
		if !s.Active() {
			return true
		}
		_, detail := s.Status()
		app.Emit("app.confirm-close", map[string]any{"detail": detail})
		return false
	})

	app.Handle("app.closeChoice", func(p json.RawMessage) (any, error) {
		var args struct {
			Choice string `json:"choice"`
		}
		_ = json.Unmarshal(p, &args)
		switch args.Choice {
		case "stop":
			// 退出前先置位：排队的服务端编译不再开始（StopBlocking → PhaseIdle 会走到停止钩子，
			// 钩子看到这个标志就只记一行日志、不启动编译）。
			launcherQuitting.Store(true)
			log.Info("用户选择：停止环境并退出")
			go func() {
				getSession().StopBlocking()
				closeConfirmed.Store(true)
				app.CloseWindow()
			}()
		case "keep":
			launcherQuitting.Store(true)
			log.Info("用户选择：保持环境运行并退出")
			closeConfirmed.Store(true)
			app.CloseWindow()
		case "cancel":
			log.Info("用户取消关闭")
		default:
			return nil, fmt.Errorf("未知选择：%s", args.Choice)
		}
		return map[string]any{"ok": true}, nil
	})

	// ---------- 服务端更新（v1.3：跟随上游仓库提交） ----------

	var updateRunning atomic.Bool
	var updateCheckRunning atomic.Bool
	var updateBaselineRunning atomic.Bool
	var selfUpdateRunning atomic.Bool
	var selfUpdateCheckRunning atomic.Bool
	// 跟随参数（源/分支可在 launcher.settings.json 的 update 段覆盖）。
	// **只有一个源**（业主 2026-10-07：其它源与自动回退已整体删除）：主源失败就如实报错，
	// update.Check 不会再整轮改用别的源（Options.Fallback 字段已删除）。
	updateOpts := func(root string) update.Options {
		ep, branch, _ := config.UpdateSource(root)
		return update.Options{
			Endpoint: ep, Branch: branch, Root: root, Log: log,
		}
	}

	// resolveFollowRef 在「Release 通道 + 跟随最新」时解析"当前最新发布版本"，作为本次远端目标。
	//
	// 为什么需要它：跟随目标存在设置的 update.branch 里，Release 通道下它是一个**标签**（不可变）。
	// 只按它当远端目标的话，上游之后新发布的版本永远发现不了 —— 玩家明明勾着"跟随最新"，
	// 检查更新却一直说"已是最新"、角标不亮。
	//
	// 返回空串表示"不适用"：Dev 通道跟随的是会动的分支（本身就是动态的）；回退模式则必须
	// 严格按玩家所选提交同步，不能被"最新"覆盖。
	resolveFollowRef := func(root string, opt update.Options) string {
		if config.UpdateChannel(root) != update.ChannelRelease || !config.UpdateFollowLatest(root) {
			return ""
		}
		ctx, cancel := context.WithTimeout(context.Background(), 60*time.Second)
		defer cancel()
		ref, label, err := update.LatestRef(ctx, opt, update.ChannelRelease)
		if err != nil {
			log.Warn("解析最新发布版本失败，本次改用设置里的跟随目标（%s）：%v", opt.Branch, err)
			return ""
		}
		log.Info("已跟随最新发布版本：%s", label)
		return ref
	}

	app.Handle("update.check", func(json.RawMessage) (any, error) {
		// 检查涉及对更新源（GitHub 镜像或海外 GitLab）的多次串行 HTTP 请求，慢时可达十几秒。
		// RPC 回调跑在 WebView2 的 UI 线程上，同步执行会把窗口堵死（标题变"未响应"），
		// 所以与 update.apply 一样：先返回 started，结果经 update.check.done 事件回报。
		if !updateCheckRunning.CompareAndSwap(false, true) {
			return nil, fmt.Errorf("已有检查任务在进行中")
		}
		root := repoRoot()
		go func() {
			defer updateCheckRunning.Store(false)
			// 每轮先清掉上一次的分支提示，再读一次设置 —— 这样日志里留下的永远是**本轮**的结论。
			config.ServerBranchNoticeReset()
			opt := updateOpts(root)
			if notice := config.ServerBranchNotice(); notice != "" {
				log.Warn("%s", notice)
			}
			// Release 通道 + 「跟随最新」：远端目标按"当前最新发布版本"重新解析（见 resolveFollowRef）
			if ref := resolveFollowRef(root, opt); ref != "" {
				opt.TargetRef = ref
			}
			ctx, cancel := context.WithTimeout(context.Background(), 60*time.Second)
			defer cancel()
			log.Info("正在检查服务端更新（跟随 %s · %s）…", opt.Endpoint, opt.Branch)
			res, err := update.Check(ctx, opt)
			if err != nil {
				log.Warn("检查服务端更新失败：%v", err)
				app.Emit("update.check.done", map[string]any{"ok": false, "error": err.Error()})
				return
			}
			switch {
			case res.NoBaseline:
				log.Info("尚未建立更新基线（首次使用或更换了更新源/分支）")
			case !res.HasUpdate:
				log.OK("服务端已是最新（%s）", res.Remote.ShortSHA)
			default:
				log.Info("发现 %d 个新提交，涉及 server/ 下 %d 个文件（忽略 %d 个非 server 变更）",
					len(res.Commits), len(res.Files), res.Ignored)
				if res.DiffsTruncated && res.DiffsHealed {
					log.Info("上游变更达到 compare 接口上限（%d 条），已改用「基线清单 vs 目标清单」逐文件比对补齐：本次的上游改动判据不受该上限影响",
						update.CompareDiffLimit)
				} else if res.DiffsTruncated {
					log.Warn("上游变更达到 compare 接口上限（%d 条），且这次没能用完整清单补齐，清单可能不完整 —— 文本类文件已按全量比对兜底，应用完成后还会做一次全量对账，漏网文件会自动补齐",
						update.CompareDiffLimit)
				}
			}
			// 清单截断（GitHub 的 git/trees 返回 truncated）：这次连文本类内容比对都没做成
			// （只有 GitLab 分页与 GitHub 全树两条路，后者在大仓库上会截断）。不是致命错误，
			// 但必须让玩家知道"这次看到的清单可能不完整"，而不是当成"已是最新"。
			if res.TreeDegraded {
				log.Warn("上游文件清单被截断（git/trees 返回 truncated），本次未做文本类内容比对，清单退回变更对比结果，可能不完整")
			}
			app.Emit("update.check.done", map[string]any{"ok": true, "result": res})
		}()
		return map[string]any{"started": true}, nil
	})

	// 「切换更新源」这两个动作已按业主要求**禁用**（2026-10-07：更新源固定为主源，不支持源切换）。
	// 实现与"明确报错"的文案在 internal/sourcepolicy（独立成包是为了能被普通单测直接调用并断言）。
	sourcepolicy.RegisterGuards(app, repoRoot)

	// 首次引导：把上游当前提交记录为基线（"以此为起点"，不下载任何文件）
	app.Handle("update.baseline", func(json.RawMessage) (any, error) {
		// 同样涉及慢速网络请求，后台执行，结果经 update.baseline.done 事件回报。
		if !updateBaselineRunning.CompareAndSwap(false, true) {
			return nil, fmt.Errorf("已有基线任务在进行中")
		}
		root := repoRoot()
		go func() {
			defer updateBaselineRunning.Store(false)
			opt := updateOpts(root)
			ctx, cancel := context.WithTimeout(context.Background(), 60*time.Second)
			defer cancel()
			c, err := update.SetBaselineNow(ctx, opt)
			if err != nil {
				log.Warn("建立更新基线失败：%v", err)
				app.Emit("update.baseline.done", map[string]any{"ok": false, "error": err.Error()})
				return
			}
			log.OK("已把上游当前版本（%s）记录为更新基线", c.ShortSHA)
			// "以此为起点"的语义就是"从这一刻起跟着走"：把模式也复位成"跟随最新"，
			// 否则若之前在回退模式，界面会一直显示未勾选 + "已回退到 <最新>" 这种自相矛盾的话。
			if err := config.SetUpdateFollowLatest(root, true); err != nil {
				log.Warn("记录更新模式失败：%v", err)
			}
			app.Emit("update.baseline.done", map[string]any{
				"ok": true, "result": map[string]any{"sha": c.ShortSHA, "title": c.Title}})
		}()
		return map[string]any{"started": true}, nil
	})

	// runServerUpdate 执行一次"服务端同步"：重新检查 → 应用 → 成功后把服务端程序弄到位。
	//
	// update.apply 与 update.switch 共用本函数，action 决定文案与事件标记：
	//   "update"   —— 更新到跟随目标的最新；
	//   "follow"   —— 跟随最新（勾选「跟随最新」）：调用方已把跟随目标设为当前通道最新；
	//   "rollback" —— 本地回退到 targetRef（**不改跟随目标**，基线落到目标提交上，
	//                 下次"检查更新"照旧对比分支最新，于是还能往前走回最新）。
	//
	// 三种都必须以"把服务端程序弄到位"收尾：源码换了而盘上的服务端程序没换，下次启动就会因
	// "源码要新参数、旧程序不认识"直接失败。业主 2026-10-05 口径：手动点更新到最新时，
	// 本机**已备齐编译环境**就按源码编译（编出本地 exe 并切过去），否则仍按发布清单取回预编译程序
	// —— 判据与处置见 syncbuild.go 的 ensureServerProgram。
	runServerUpdate := func(root string, app *appui.App, action, targetRef string) {
		ctx, cancel := context.WithTimeout(context.Background(), 30*time.Minute)
		defer cancel()
		opt := updateOpts(root)
		opt.TargetRef = targetRef
		// 回退模式必须严格按玩家所选提交同步；其余情况（普通更新 / 同步到最新）在 Release 通道下
		// 按"当前最新发布版本"解析目标，否则会一直停在设置里那个历史标签上。
		if action != "rollback" {
			if ref := resolveFollowRef(root, opt); ref != "" {
				opt.TargetRef = ref
			}
		}
		switched := action != "update"
		what := "服务端更新"
		switch action {
		case "follow":
			what = "服务端同步到最新"
		case "rollback":
			what = "服务端源码回退"
		}
		// 重新检查：保证应用的是目标 ref 的最新提交及其文件列表。
		//
		// 2026-10-06 业主现场（日志 00:14）：他跟随的源换了（update-state.json 里那条基线属于旧源），
		// 点「更新到最新」被 NoBaseline 顶回来 —— 玩家要的是更新，不是"再点一次「以此为起点」"。
		// 所以按**这次动作的意图**分流（判据在 internal/update.CheckForSync）：
		//   · "update"（「应用更新」）与 "follow"（界面上的「更新到最新」按钮 = update.switch 勾选
		//     跟随最新，见 update.switch 的 action 赋值与 internal/appui/ui/app.js 的按钮接线）——
		//     玩家要的是"同步到当前跟随源的最新" ⇒ 没有基线时先用「以此为起点」同一份实现
		//     （update.baseline 也调 SetBaselineNow）把当前状态记为起点，然后在**同一次点击**里继续同步；
		//   · "rollback"（「回退到此提交」）—— 目标是玩家另选的一个提交，自动把当前状态记成起点会
		//     把 state.go 顶部那段审计警告重新引回来（本地落后甚至来自另一个仓库却被记成"已同步"），
		//     所以这条路仍然必须由玩家显式点「以此为起点」。
		syncKind := update.SyncToLatest
		if action == "rollback" {
			syncKind = update.SyncToCommit
		}
		res, baseEstablished, err := update.CheckForSync(ctx, opt, syncKind)
		if err != nil {
			app.Emit("update.done", map[string]any{"ok": false, "error": err.Error(), "switched": switched, "action": action})
			return
		}
		if res.NoBaseline {
			// 到这里只剩"回退/切换到一个具体提交"这条路（SyncToCommit）：照旧要求显式建立基线。
			app.Emit("update.done", map[string]any{"ok": false, "switched": switched, "action": action,
				"error": "尚未建立更新基线，请先点「以此为起点」"})
			return
		}
		if !res.HasUpdate {
			if switched {
				// 目标就是本地已经在的版本（回退到自己 or 已经是最新）：不是错误，如实说清
				log.OK("已经在 %s 上（%s），无需改动", res.Remote.ShortSHA, what)
				app.Emit("update.done", map[string]any{"ok": true, "switched": true, "action": action,
					"sha": res.Remote.SHA, "skipped": true, "no_change": true})
				return
			}
			if baseEstablished {
				// 起点是这次点击里刚建立的（CheckForSync 已写明那一句）：这里的"最新"含义是
				// "当前状态就是这个源的最新"，必须补一句，免得被读成"上游没有任何新东西"。
				log.OK("已把当前状态记为更新起点：本地与 %s 一致，没有需要下载的改动", res.Remote.ShortSHA)
			}
			app.Emit("update.done", map[string]any{"ok": false, "error": "已是最新，无需更新"})
			return
		}
		opt.Progress = func(stage string, done, total int64) {
			app.Emit("update.progress", map[string]any{"stage": stage, "done": done, "total": total})
		}
		from := res.Baseline
		if len(from) > 8 {
			from = from[:8]
		}
		log.Info("开始%s（%s → %s，%d 个文件）…", what, from, res.Remote.ShortSHA, len(res.Files))

		// ① 暂存：全部文件先下到包根 runtime/update-staging/<sha>/，**活树一个字节都不动**。
		//    这一段可以在会话运行中做（业主 2026-10-06 的三段式要求）；失败时已经备好的部分、
		//    半截 .part 与台账全部保留 —— 业主追加口径「并且增加错误断点续传功能」指的就是它：
		//    再点一次是**接着上次**（已备好的零请求复用），不是从头再来一遍 2158 个文件。
		stage, err := update.Stage(ctx, opt, res)
		if err != nil {
			// 措辞刻意与"落地失败（已回滚）"分开：暂存阶段活树一个字节都没改，没有"回滚"可言。
			log.Error("%s失败（暂存阶段：当前源码一个字节都没改；已备好的文件保留在 %s，重试会从断点续传）：%v",
				what, stage.Dir, err)
			app.Emit("update.done", map[string]any{"ok": false, "error": err.Error(),
				"switched": switched, "action": action, "staged": stage.Staged, "stage_failed": true})
			return
		}
		u := &stagedUpdate{root: root, opt: opt, res: res, stage: stage, what: what, action: action, switched: switched}

		// ② 落地：只在**会话空闲**时做。会话在跑就排队，由空闲钩子（与编译同一个收口：
		//    onSessionIdle）或启动前检查接着做完 —— 绝不静默丢掉这次更新。
		if update.DecideAfterStage(sessionBusy()) == update.QueueUntilIdle {
			updateTask.EnqueueForIdle(log, stage)
			pendingMu.Lock()
			pendingUpdate = u
			pendingMu.Unlock()
			app.Emit("update.staged", map[string]any{"ok": true, "sha": stage.SHA,
				"staged": stage.Staged, "queued": true,
				"detail": "已暂存就绪：游戏会话空闲后自动应用（现在可以照常玩）"})
			return
		}
		if !updateTask.Begin() {
			// 已有一次落地在跑（理论上不会：单飞由 update.apply/update.switch 的 CAS + 本函数保证）：
			// 保持排队，等空闲钩子接手，不重复落地、也不丢这次更新。
			log.Warn("已有一次服务端更新正在落地：本次暂存结果排队，等空闲窗口自动应用")
			updateTask.EnqueueForIdle(log, stage)
			pendingMu.Lock()
			pendingUpdate = u
			pendingMu.Unlock()
			return
		}
		applyStaged(u)
		updateTask.End()
	}

	/* ---------- 更新通道与版本（服务端源码仓库）----------
	   用户 2026-10-04：更新页要能选通道（Release 发布版本 / Dev 默认分支提交记录）与具体版本，
	   默认最新、列表从新到旧，切换后取回预编译服务端程序。 */
	app.Handle("update.channels", func(json.RawMessage) (any, error) {
		root := repoRoot()
		ep, ref, enabled := config.UpdateSource(root)
		// 基线与跟随目标一并回给界面：这两个值就在本地状态文件里（update-state.json），
		// 读它不花网络。有了它们，更新页的提示行不必再去拉一份版本清单才能写全 ——
		// 清单是这条链上唯一慢的一步（实测 20~39s），把它从"进页签/换通道"这两个动作里摘掉，
		// 换成点「回退服务端」时按需加载（见 app.js 的 showRollbackDialog）。
		st, _ := update.LoadState(root)
		return map[string]any{
			"channels":      update.Channels(),
			"channel":       config.UpdateChannel(root),
			"ref":           ref,
			"endpoint":      ep,
			"enabled":       enabled,
			"follow_latest": config.UpdateFollowLatest(root),
			"baseline":      strings.TrimSpace(st.BaselineSHA),
			"follow_ref":    strings.TrimSpace(st.Branch),
		}, nil
	})

	// update.refs：列出某通道的版本清单（release=标签/发布分支；dev=默认分支的提交记录，分页）。
	//
	// 必须走 HandleAsync：这条是纯外网调用（Release 通道要串标签 + 发布分支 + 每条分支的提交，
	// ctx 预算 60s，而 gitgud.io 实测单次往返 2~30s）。用 Handle 时 handler 就跑在窗口消息线程上
	// （见 internal/appui/app.go 的 Handle/HandleAsync 注释），于是**点一下通道按钮整个窗口冻住**
	// —— 业主 2026-10-06 报的"切换 Dev 和 Release 会导致窗口卡死"就是这个。异步回执经 rpc.result
	// 按请求编号送回，前端的 api.call 已经认这个协议（store.export 等用的就是同一条路）。
	app.HandleAsync("update.refs", func(p json.RawMessage) (any, error) {
		args := struct {
			Channel string `json:"channel"`
			Page    int    `json:"page"`
		}{Channel: config.UpdateChannel(repoRoot()), Page: 1}
		if len(p) > 0 {
			if err := json.Unmarshal(p, &args); err != nil {
				return nil, err
			}
		}
		root := repoRoot()
		// 前端没带通道（或带了空串）时按设置里的通道：Unmarshal 会把默认值覆盖成 ""，
		// 那样 Release 通道会被静默当成 Dev。
		if strings.TrimSpace(args.Channel) == "" {
			args.Channel = config.UpdateChannel(root)
		}
		if ep, _, enabled := config.UpdateSource(root); !enabled || ep == "" {
			return nil, fmt.Errorf("服务端更新源未启用")
		}
		opt := updateOpts(root)
		ctx, cancel := context.WithTimeout(context.Background(), 60*time.Second)
		defer cancel()
		if args.Page < 1 {
			args.Page = 1
		}
		refs, err := update.Refs(ctx, opt, args.Channel, args.Page, 50)
		if err != nil {
			return nil, err
		}
		// 把"模式"（跟随最新 / 本地回退）一并给界面：它必须来自持久化的意图，
		// 不能由"本地是否恰好在最新提交上"推断 —— 落后一个提交不等于回退。
		refs.FollowLatest = config.UpdateFollowLatest(root)
		// Release 通道 + 跟随最新：设置里存的是一个历史标签（不可变），但界面该显示真正在跟随的
		// "最新发布版本"，否则提示行会写着 v1.0.5 而实际按 v1.0.7 同步，玩家对不上。
		if refs.FollowLatest && refs.Channel == update.ChannelRelease && len(refs.Entries) > 0 {
			if name := refs.Entries[0].Name; name != "" {
				refs.FollowRef = name
			}
		}
		return refs, nil
	})

	// update.switch：勾选「跟随最新」＝原逻辑（同步到当前通道最新）；取消勾选＝**本地回退**到
	// 所选提交（用户 2026-10-04 纠正的语义：不是把"跟随目标"改成那个提交，而是把本地代码回退
	// 过去 —— 该提交之后的新文件被删掉、被改动的文件恢复成那一版；跟随目标保持不变，
	// 所以之后照旧点「检查更新」就能往前走回最新）。
	app.Handle("update.switch", func(p json.RawMessage) (any, error) {
		var args struct {
			Channel      string `json:"channel"`
			Ref          string `json:"ref"`
			Label        string `json:"label"`
			FollowLatest bool   `json:"follow_latest"`
		}
		if err := json.Unmarshal(p, &args); err != nil {
			return nil, err
		}
		ref := strings.TrimSpace(args.Ref)
		if ref == "" && !args.FollowLatest {
			return nil, fmt.Errorf("未选择要回退到的提交")
		}
		root := repoRoot()
		if root == "" {
			return nil, fmt.Errorf("未找到整合包目录")
		}
		// 已暂存、正在等空闲窗口的那次更新优先：不要因为玩家又点了一次而重走一遍
		// （暂存阶段虽然零请求，但重复排队只会让人以为"怎么又在下"）。
		if updateTask.Applying() {
			return nil, fmt.Errorf("服务端更新正在落地（文件都已暂存好，只是本地复制，几秒钟）：稍等一下")
		}
		if updateTask.Pending() {
			return nil, fmt.Errorf("已有一次更新已暂存就绪，正在等游戏会话空闲后自动应用（无需重复操作）")
		}
		// 服务端正在跑（或正在启停）时不能换源码：进程用的就是这份源码编出来的程序，
		// 而且重编会覆盖它正在运行的可执行文件。
		if err := guardIdle("回退或同步版本"); err != nil {
			return nil, err
		}
		if !updateRunning.CompareAndSwap(false, true) {
			return nil, fmt.Errorf("已有更新任务在进行中")
		}
		ep, oldRef, enabled := config.UpdateSource(root)
		if !enabled || ep == "" {
			updateRunning.Store(false)
			return nil, fmt.Errorf("服务端更新源未启用")
		}
		// 解析"当前通道的最新"：勾选「跟随最新」时它就是同步目标；回退模式下它只是跟随目标
		// （本地回退不改跟随目标，之后才能再往前走）。**回退不该因为这次解析失败而失败** ——
		// 它只需要玩家选的那个提交；解析不成就保持原跟随目标。
		ctx, cancel := context.WithTimeout(context.Background(), 60*time.Second)
		latestRef, latestLabel, latestErr := update.LatestRef(ctx, updateOpts(root), args.Channel)
		cancel()
		if latestErr != nil {
			if args.FollowLatest {
				updateRunning.Store(false)
				return nil, fmt.Errorf("解析当前通道最新版本失败：%w", latestErr)
			}
			log.Warn("解析当前通道最新版本失败，本次保持原跟随目标（%s）：%v", oldRef, latestErr)
			latestRef, latestLabel = "", ""
		}
		action, targetRef := "rollback", ref
		label := strings.TrimSpace(args.Label)
		if args.FollowLatest {
			action, targetRef = "follow", ""
			ref, label = latestRef, latestLabel
		}
		if label == "" {
			label = ref
		}
		if err := config.SetUpdateChannel(root, args.Channel); err != nil {
			updateRunning.Store(false)
			return nil, err
		}
		// 跟随目标指向通道最新（回退模式下它不变，只是这一次同步到 targetRef）；
		// 解析失败时（latestRef 为空）保持原目标不动。
		if latestRef != "" {
			if err := config.SetUpdateSource(root, ep, latestRef); err != nil {
				updateRunning.Store(false)
				return nil, err
			}
		}
		// 记下"模式"：勾选跟随最新 → true；本地回退 → false。界面下次进来照它渲染复选框，
		// 而不是靠"本地是否在最新提交上"猜（那样上游一推新提交就会把勾选自动取消）。
		wasRollback := !config.UpdateFollowLatest(root)
		if err := config.SetUpdateFollowLatest(root, args.FollowLatest); err != nil {
			updateRunning.Store(false)
			return nil, err
		}
		if args.FollowLatest {
			if wasRollback {
				// 之前处于回退模式：这次「更新服务端」等于放弃回退、把本地拉回最新。
				// 玩家常误以为"切回首页就自动更新"——实际是这颗按钮干的，日志里点明。
				log.Warn("当前处于回退模式：本次将放弃回退，把本地源码同步回最新：%s（原跟随目标：%s）…", label, oldRef)
			} else {
				log.Info("已把服务端跟随目标设为最新：%s（原：%s），开始同步…", label, oldRef)
			}
		} else {
			follow := latestRef
			if follow == "" {
				follow = oldRef // 解析最新失败：沿用原跟随目标
			}
			log.Info("开始把本地服务端源码回退到 %s（跟随目标保持 %s）…", label, follow)
		}
		go func() {
			defer updateRunning.Store(false)
			runServerUpdate(root, app, action, targetRef)
		}()
		return map[string]any{
			"started": true, "ref": ref, "label": label,
			"follow_latest": args.FollowLatest, "action": action, "target_ref": targetRef,
		}, nil
	})

	app.Handle("update.apply", func(json.RawMessage) (any, error) {
		// 已暂存、正在等空闲窗口的那次更新优先：玩家再点一次不该重走一遍下载/暂存，
		// 也不该把这次更新丢掉（它会由会话空闲钩子自动落地）。
		if updateTask.Applying() {
			return nil, fmt.Errorf("服务端更新正在落地（文件都已暂存好，只是本地复制，几秒钟）：稍等一下")
		}
		if updateTask.Pending() {
			return nil, fmt.Errorf("已有一次更新已暂存就绪，正在等游戏会话空闲后自动应用（无需重复操作）")
		}
		// 与 update.switch 同一条守卫：更新会替换 server/** 并重编，环境运行中既发不出去新程序、
		// 又会留下"源码新、程序旧"的半更新状态（以前只有 switch 挡了，主路径反而没挡）。
		if err := guardIdle("更新服务端"); err != nil {
			return nil, err
		}
		if !updateRunning.CompareAndSwap(false, true) {
			return nil, fmt.Errorf("已有更新任务在进行中")
		}
		root := repoRoot()
		// 走一次普通更新 = 回到"跟随最新"模式（回退之后玩家就是这样往前走回最新的）
		if err := config.SetUpdateFollowLatest(root, true); err != nil {
			log.Warn("记录更新模式失败：%v", err)
		}
		go func() {
			defer updateRunning.Store(false)
			runServerUpdate(root, app, "update", "")
		}()
		return map[string]any{"started": true}, nil
	})

	/* ---------- 启动器自身更新（v1.2：独立发布仓库 yh9/115us-dfolauncher）---------- */

	app.Handle("selfupdate.check", func(json.RawMessage) (any, error) {
		// 检查启动器更新同样走网络（海外 GitLab），后台执行，结果经 selfupdate.check.done 事件回报。
		if !selfUpdateCheckRunning.CompareAndSwap(false, true) {
			return nil, fmt.Errorf("已有检查任务在进行中")
		}
		root := repoRoot()
		go func() {
			defer selfUpdateCheckRunning.Store(false)
			endpoint, branch := config.SelfUpdateSource(root)
			ctx, cancel := context.WithTimeout(context.Background(), 30*time.Second)
			defer cancel()
			log.Info("正在检查启动器更新（%s）…", endpoint)
			// 只有一个源（业主 2026-10-07 已移除备用源与自动回退）：取不到就如实报错，
			// 由界面展示，绝不静默换源。
			// 传本地 exe 路径：版本号相同但发布件重新打包（内容哈希不同）也判定有更新，
			// 否则重打包的修复到不了已装同版本号的存量玩家。
			exePath, _ := os.Executable()
			st, err := selfupdate.CheckExe(ctx, endpoint, branch, exePath, appVersion)
			if err != nil {
				log.Warn("检查启动器更新失败：%v", err)
				app.Emit("selfupdate.check.done", map[string]any{"ok": false, "error": err.Error()})
				return
			}
			if st.HasUpdate {
				if st.SameVersionDifferentBytes {
					log.Info("启动器有更新：版本号仍为 %s，但发布件已重新打包（内容不同）", st.Current)
				} else {
					log.Info("启动器有新版本：%s（当前 %s）", st.Latest, st.Current)
				}
			} else {
				log.OK("启动器已是最新（%s）", st.Current)
			}
			app.Emit("selfupdate.check.done", map[string]any{"ok": true, "result": st})
		}()
		return map[string]any{"started": true}, nil
	})

	app.Handle("selfupdate.apply", func(json.RawMessage) (any, error) {
		if !selfUpdateRunning.CompareAndSwap(false, true) {
			return nil, fmt.Errorf("已有更新任务在进行中")
		}
		root := repoRoot()
		// 更新成功后会自动重启（见下），所以先把窗口状态存下来，重启后能还原大小/最大化。
		// 这一步必须在同步段做：界面对象不能在后台 goroutine 里碰。
		if f := frame(); f != nil {
			if w, h, mx := f.CurrentBounds(); w > 0 && h > 0 {
				_ = config.SaveWindowState(root, w, h, mx)
			}
		}
		go func() {
			defer selfUpdateRunning.Store(false)
			ctx, cancel := context.WithTimeout(context.Background(), 20*time.Minute)
			defer cancel()
			endpoint, branch := config.SelfUpdateSource(root)
			exe, err := os.Executable()
			if err != nil {
				app.Emit("selfupdate.done", map[string]any{"ok": false, "error": err.Error()})
				return
			}
			// 传本地 exe 路径：版本号相同但发布件重新打包（内容哈希不同）也判定有更新。
			st, err := selfupdate.CheckExe(ctx, endpoint, branch, exe, appVersion)
			if err != nil {
				app.Emit("selfupdate.done", map[string]any{"ok": false, "error": err.Error()})
				return
			}
			if !st.HasUpdate {
				app.Emit("selfupdate.done", map[string]any{"ok": false, "error": "已是最新版本"})
				return
			}
			if st.SameVersionDifferentBytes {
				log.Info("发布件已重新打包（版本号仍为 %s，内容不同），重新下载…", st.Current)
			}
			log.Info("开始下载启动器新版本 %s…", st.Latest)
			// 只有一个源：exe 就从这个源（st.Endpoint 即它自己）取，清单与 exe 必然同源。
			// exe 取不到时如实报错，不会改用别的源重下（ApplyWithFallback 已删除）。
			err = selfupdate.Apply(ctx, st.Endpoint, branch, st.Manifest, exe,
				func(done, total int64) {
					app.Emit("selfupdate.progress", map[string]any{"done": done, "total": total})
				})
			if err != nil {
				log.Error("启动器更新失败：%v", err)
				app.Emit("selfupdate.done", map[string]any{"ok": false, "error": err.Error()})
				return
			}
			log.OK("启动器已更新到 %s，正在重启…", st.Latest)
			app.Emit("selfupdate.done", map[string]any{"ok": true, "version": st.Latest, "restarting": true})
			// 自动重启：换上去的新 exe 必须重新启动才生效。旧实现是弹窗问"是否现在重启"，
			// 玩家一点「稍后手动重启」就停在旧进程上（看着像更新没成功）。这里留 2 秒让界面
			// 把结果画出来，然后启动新进程并退出当前进程（窗口状态已在同步段存好）。
			time.Sleep(2 * time.Second)
			if err := selfupdate.StartNew(exe); err != nil {
				log.Error("自动重启失败，请手动打开启动器：%v", err)
				return
			}
			os.Exit(0)
		}()
		return map[string]any{"started": true}, nil
	})

	app.Handle("selfupdate.restart", func(json.RawMessage) (any, error) {
		exe, err := os.Executable()
		if err != nil {
			return nil, err
		}
		if f := frame(); f != nil {
			if w, h, mx := f.CurrentBounds(); w > 0 && h > 0 {
				_ = config.SaveWindowState(repoRoot(), w, h, mx)
			}
		}
		log.Info("正在重启启动器…")
		go func() {
			time.Sleep(400 * time.Millisecond) // 等本次 RPC 返回、界面提示完成
			if err := selfupdate.StartNew(exe); err != nil {
				log.Error("重启失败，请手动打开启动器：%v", err)
				return
			}
			os.Exit(0)
		}()
		return map[string]any{"restarting": true}, nil
	})

	// ---------- 扩展：自定义按键连发 ----------
	// 第一版只做「按键连发」（按住某个键时自动重复该键 / 用开关热键持续连发）。
	// 一键搓招、连招序列见后续版本。
	afCfg, cfgErr := autofire.Load(repoRoot())
	if cfgErr != nil {
		log.Warn("读取连发设置失败，已回退默认值：%v", cfgErr)
	}
	if afCfg.Enabled {
		if err := afEngine.Start(afCfg); err != nil {
			log.Warn("连发未能自动启用：%v", err)
		} else {
			log.Info("已按上次设置启用连发（%d 个按键）", len(afCfg.Entries))
		}
	}

	app.Handle("autofire.get", func(json.RawMessage) (any, error) {
		cfg, err := autofire.Load(repoRoot())
		if err != nil {
			return nil, err
		}
		return map[string]any{
			"config": cfg,
			"state":  afEngine.State(),
			"keys":   autofire.KeyOptions(),
		}, nil
	})

	app.Handle("autofire.save", func(p json.RawMessage) (any, error) {
		var cfg autofire.Config
		if err := json.Unmarshal(p, &cfg); err != nil {
			return nil, fmt.Errorf("连发设置格式错误：%w", err)
		}
		if err := cfg.Validate(); err != nil {
			return nil, err
		}
		if err := autofire.Save(repoRoot(), cfg); err != nil {
			return nil, fmt.Errorf("保存连发设置失败：%w", err)
		}
		if cfg.Enabled {
			if err := afEngine.Start(cfg); err != nil {
				return nil, err
			}
		} else {
			afEngine.Stop()
			afEngine.Update(cfg)
		}
		return map[string]any{"config": cfg, "state": afEngine.State()}, nil
	})

	app.Handle("autofire.stop", func(json.RawMessage) (any, error) {
		afEngine.Stop()
		return map[string]any{"state": afEngine.State()}, nil
	})

	// 轻量状态查询：界面轮询用，避免把用户正在编辑的配置覆盖掉。
	app.Handle("autofire.state", func(json.RawMessage) (any, error) {
		return afEngine.State(), nil
	})

	// ---------- 缺失文件修复（发布方提供的文件，如 probe.exe） ----------
	// probe.exe 是 probe.cpp 的编译产物，长期不在源码仓库（*.exe 被 .gitignore 排除），
	// 从仓库导出的整合包可能缺它 → 提供"从更新源定点补取"的修复动作。
	app.Handle("probe.repair", func(json.RawMessage) (any, error) {
		root := repoRoot()
		dst := filepath.Join(root, filepath.FromSlash(update.ProbeRelPath))
		if isFile(dst) {
			return map[string]any{"ok": true, "already": true, "path": dst}, nil
		}
		endpoint, branch, enabled := config.UpdateSource(root)
		if !enabled {
			return nil, fmt.Errorf("服务端更新源已关闭，无法自动补取；请从完整整合包获取该文件")
		}
		// 补取是从更新源下载文件（最多 5 分钟超时），与检查更新同属"同步网络堵死 UI 线程"
		// 的缺陷类：后台执行，结果经 probe.repair.done 事件回报。
		go func() {
			ctx, cancel := context.WithTimeout(context.Background(), 5*time.Minute)
			defer cancel()
			p, err := update.FetchServerFile(ctx, update.Options{
				Endpoint: endpoint, Branch: branch, Root: root, Log: log,
			}, update.ProbeRelPath)
			if err != nil {
				log.Warn("补取 %s 失败：%v", update.ProbeRelPath, err)
				app.Emit("probe.repair.done", map[string]any{"ok": false, "error": err.Error()})
				return
			}
			log.OK("已补取缺失文件：%s", update.ProbeRelPath)
			app.Emit("probe.repair.done", map[string]any{"ok": true, "already": false, "path": p})
		}()
		return map[string]any{"started": true}, nil
	})

	app.Handle("shell.openAppDir", func(json.RawMessage) (any, error) {
		return nil, openInExplorer(appDir)
	})

	// 打开指定目录：限制在整合包或启动器数据目录之内，避免变成"任意路径执行器"
	app.Handle("shell.openPath", func(p json.RawMessage) (any, error) {
		var args struct {
			Path string `json:"path"`
		}
		_ = json.Unmarshal(p, &args)
		if args.Path == "" {
			return nil, fmt.Errorf("路径为空")
		}
		if !underDir(repoRoot(), args.Path) && !underDir(appDir, args.Path) {
			return nil, fmt.Errorf("拒绝打开整合包/启动器数据目录之外的路径")
		}
		if !isDir(args.Path) {
			return nil, fmt.Errorf("目录不存在：%s", args.Path)
		}
		return nil, openInExplorer(args.Path)
	})
	// 导出诊断包：启动器日志 + 本次运行目录打包成一个 zip，玩家直接发给提供者
	app.Handle("diag.export", func(json.RawMessage) (any, error) {
		path, err := diag.Export(diag.Options{
			AppDir:  appDir,
			Root:    repoRoot(),
			RunDir:  getSession().LatestRunDir(),
			Version: appVersion,
			Log:     log,
		})
		if err != nil {
			log.Warn("导出诊断包失败：%v", err)
			return nil, err
		}
		log.OK("诊断包已导出：%s", path)
		if err := revealInExplorer(path); err != nil {
			log.Warn("打开诊断包位置失败：%v", err)
		}
		return map[string]any{"path": path}, nil
	})
	app.Handle("shell.openRepo", func(json.RawMessage) (any, error) {
		root := repoRoot()
		if root == "" {
			return nil, fmt.Errorf("未找到项目根目录（需包含 server/ 与 tools/）")
		}
		return nil, openInExplorer(root)
	})
	// 打开启动器设置文件（不存在时先落一份空文档，便于用户编辑更新源等）
	app.Handle("shell.openSettings", func(json.RawMessage) (any, error) {
		root := repoRoot()
		p := config.SettingsPath(root)
		if !isFile(p) {
			if d, err := config.LoadSettings(root); err == nil {
				_ = d.Save()
			}
		}
		// 不隐藏：explorer.exe 是 GUI 子系统程序，不会分配控制台。
		return nil, exec.Command("explorer.exe", "/select,"+p).Start()
	})

	// ---------- 动态背景（内置视频壁纸） ----------
	// 素材编译进 exe、启动时释放到 ui\assets\ 下（见 internal/appui 的 extractLiveBG），
	// 且只带视频轨，所以后端只有一个开关要存。
	bgSnapshot := func() map[string]any {
		return map[string]any{
			"enabled": config.WallpaperEnabled(repoRoot()),
			"url":     app.LiveBG(),
		}
	}

	app.Handle("bg.get", func(json.RawMessage) (any, error) {
		return bgSnapshot(), nil
	})

	app.Handle("bg.set", func(p json.RawMessage) (any, error) {
		var args struct {
			Enabled *bool `json:"enabled"`
		}
		if err := json.Unmarshal(p, &args); err != nil {
			return nil, err
		}
		if args.Enabled != nil {
			if err := config.SetWallpaperEnabled(repoRoot(), *args.Enabled); err != nil {
				return nil, fmt.Errorf("保存动态背景设置失败：%w", err)
			}
		}
		return bgSnapshot(), nil
	})

	_ = noop
}

// installCrashGuard 捕获 panic 并落盘：GUI 子系统没有控制台，崩溃栈默认不可见。
func installCrashGuard(appDir string) {
	r := recover()
	if r == nil {
		return
	}
	stack := make([]byte, 64<<10)
	n := runtime.Stack(stack, false)
	msg := fmt.Sprintf("panic: %v\n\n%s", r, stack[:n])

	dir := filepath.Join(appDir, "logs")
	if err := os.MkdirAll(dir, 0o755); err != nil {
		dir = os.TempDir()
	}
	name := filepath.Join(dir, "crash-"+time.Now().Format("20060102-150405")+".log")
	_ = os.WriteFile(name, []byte(msg), 0o644)
	os.Exit(2)
}

// ---------- 环境探测 ----------

// singleInstanceName 依据项目根路径生成互斥体名：
// 不同安装目录（如测试箱与正式环境）互不影响，同一目录仍保持单实例。
func singleInstanceName(root string) string {
	h := fnv.New32a()
	_, _ = h.Write([]byte(strings.ToLower(root)))
	return fmt.Sprintf(`Global\DFO115US-SingleInstance-%08x`, h.Sum32())
}

// resolveAppDir 返回启动器数据目录：
// 优先 DFO_LAUNCHER_HOME（便携部署/测试用），否则 %LOCALAPPDATA%\DFO115US。
func resolveAppDir() string {
	if v := strings.TrimSpace(os.Getenv("DFO_LAUNCHER_HOME")); v != "" {
		return v
	}
	base := os.Getenv("LOCALAPPDATA")
	if base == "" {
		base = os.TempDir()
	}
	return filepath.Join(base, "DFO115US")
}

// ---------- 包根（整合包目录） ----------
//
// ★ 2026-10-05 业主明确指令：**启动器不再去找整合包** —— 包根的唯一来源是"启动器 exe 所在目录"。
//
// 删掉的老行为（业主现场复现，有截图）：exe 向上找含 server/ 与 tools/ 的目录 → 再退回
// "%LOCALAPPDATA%\DFO115US\root.txt 里上次记住的整合包目录"。于是把 exe 单独放进空目录 C:\115us
// 启动时，界面显示"环境就绪"、日志却在清理 C:\Game\dof\115us\115\server\work\dfo-lan\runtime\roles_persist_…，
// 而那个空目录里一个文件都没生成 —— 用的就是 root.txt 里记着的那份别的整合包。
// 业主机器上放着好几份包，所以它永远用别人那份；玩家机器上则会误用旧包。
//
// 现在只剩一条规则（外加一个显式例外）：
//   - 包根 = 启动器 exe 所在目录；
//   - **显式**指定（命令行 --root，其次环境变量 DFO_ROOT）优先 —— 自检/验收/脚本要能钉死目录；
//   - exe 自身路径取不到（极少见）时退回当前工作目录，并由启动日志如实写明来源。
// 解析与可写性检查都在 internal/packroot（那里有专门的门禁用例）。

// rootOverride 是显式指定的包根（进程启动最开始定下来，之后不再变）。
var rootOverride struct {
	mu     sync.Mutex
	path   string
	source string
}

// setRootOverride 记下显式覆盖。必须在**任何** repoRoot() 之前调用（单实例锁名、启动日志第一行、
// 可写性检查都读它）。命令行 --root 优先于环境变量 DFO_ROOT。
func setRootOverride(args []string) {
	if path, ok := cli.RootFlag(args); ok {
		rootOverride.mu.Lock()
		rootOverride.path, rootOverride.source = path, packroot.SourceRootFlag
		rootOverride.mu.Unlock()
		return
	}
	if v := strings.TrimSpace(os.Getenv("DFO_ROOT")); v != "" {
		rootOverride.mu.Lock()
		rootOverride.path, rootOverride.source = v, packroot.SourceEnvRoot
		rootOverride.mu.Unlock()
	}
}

func rootOverrideValue() packroot.Override {
	rootOverride.mu.Lock()
	defer rootOverride.mu.Unlock()
	return packroot.Override{Path: rootOverride.path, Source: rootOverride.source}
}

// rootChoice 是本次进程最终定下来的包根（只解析一次，之后到处复用 —— 中途绝不允许换目录）。
type rootChoice struct {
	root packroot.Root
	err  error
}

var (
	rootOnce   sync.Once
	rootChosen rootChoice
)

// chosenRoot 解析包根：显式覆盖 → exe 所在目录 → （极少见）当前工作目录。
func chosenRoot() rootChoice {
	rootOnce.Do(func() {
		// 取不到自身路径时传空串：packroot 会退回当前工作目录，并把"未能确定启动器自身位置"写进日志行。
		exePath, err := os.Executable()
		if err != nil {
			exePath = ""
		}
		root, rerr := packroot.Resolve(exePath, rootOverrideValue())
		rootChosen = rootChoice{root: root, err: rerr}
	})
	return rootChosen
}

// repoRoot 返回本次进程使用的整合包目录（唯一来源：启动器 exe 所在目录，见 chosenRoot）。
func repoRoot() string { return chosenRoot().root.Path }

// readClientDir 读取 server/launcher.local.json 的 client_dir（M0 只读展示）。
func readClientDir() string {
	root := repoRoot()
	if root == "" {
		return ""
	}
	data, err := os.ReadFile(filepath.Join(root, "server", "launcher.local.json"))
	if err != nil {
		return ""
	}
	var cfg struct {
		ClientDir string `json:"client_dir"`
	}
	// 同一份配置在别处也可能由外部工具写出（带 BOM），这里同样要先剥 BOM。
	if json.Unmarshal(config.TrimBOM(data), &cfg) != nil {
		return ""
	}
	return cfg.ClientDir
}

func isDir(p string) bool {
	st, err := os.Stat(p)
	return err == nil && st.IsDir()
}

func isFile(p string) bool {
	st, err := os.Stat(p)
	return err == nil && st.Mode().IsRegular()
}

// isAdmin 判断当前进程是否处于提权状态。
func isAdmin() bool {
	return windows.GetCurrentProcessToken().IsElevated()
}

// debugEnabled 由环境变量控制 WebView2 调试能力（DevTools / 右键菜单）。
func debugEnabled() bool {
	v := strings.TrimSpace(os.Getenv("DFO_LAUNCHER_DEBUG"))
	return v == "1" || strings.EqualFold(v, "true")
}

func openInExplorer(path string) error {
	if path == "" {
		return fmt.Errorf("路径为空")
	}
	// 不隐藏：explorer.exe 是 GUI 子系统程序，不会分配控制台。
	return exec.Command("explorer.exe", path).Start()
}

// revealInExplorer 在资源管理器中定位到指定文件（选中它，而不是打开所在目录）。
func revealInExplorer(path string) error {
	if path == "" {
		return fmt.Errorf("路径为空")
	}
	// 不隐藏：explorer.exe 是 GUI 子系统程序，不会分配控制台。
	return exec.Command("explorer.exe", "/select,"+path).Start()
}

// underDir 报告 path 是否位于 base 之下。
// 用于限制"打开指定目录"这类 RPC 的作用范围，避免被当成任意路径执行器。
func underDir(base, path string) bool {
	if base == "" || path == "" {
		return false
	}
	rel, err := filepath.Rel(base, path)
	if err != nil {
		return false
	}
	return rel == "." || (!strings.HasPrefix(rel, "..") && !filepath.IsAbs(rel))
}

// ---------- 首次启动静默准备环境 ----------

// serverBinaryRelOrDefault 读当前生效的服务端程序相对路径；未声明时用默认档。
func serverBinaryRelOrDefault(root string) string {
	if rel := config.ServerBinaryRel(root); rel != "" {
		return rel
	}
	return config.DefaultServerBinary
}

// ensureInnerPVF 在"服务端源码/程序刚更新"的检查点顺带刷新内层 PVF（PVF 直读模式的输入）。
//
// 落点选择的理由：本函数是更新与源恢复两条路径的公共收尾，与服务端程序重编同一节拍；
// 而体检项里**刻意不做生成**（体检也在启动前快速守卫里跑，预算几十毫秒，解一次要读 760 MB）。
//
// 失败不阻断流程：内层归档缺失只影响 PVF 直读模式，玩家仍可用 --json-mode 回退；
// 且此处多为"客户端还没配好"这类可恢复情形，如实记 warn 即可。
func ensureInnerPVF(root string, log *logbus.Bus, app *appui.App) {
	if root == "" {
		return
	}
	binRel := config.ServerBinaryRel(root)
	// 声明为空时按默认程序（PVF 直读）处理：更新收尾这一步默认档就是走直读的。
	if binRel == "" {
		binRel = config.DefaultServerBinary
	}
	if !check.UsesPVFDirect(binRel) {
		return // JSON 模式不需要内层归档
	}
	clientDir := config.ClientDir(root)
	if clientDir == "" {
		clientDir = filepath.Join(root, "client")
	}
	ctx, cancel := context.WithTimeout(context.Background(), 20*time.Minute)
	defer cancel()
	if app != nil {
		app.Emit("tools.stage", map[string]any{"stage": "pvf"})
	}
	res, err := pvfprep.EnsureInnerPVF(ctx, root, clientDir, log)
	if err != nil {
		log.Warn("内层 PVF 未就绪：%v", err)
		return
	}
	if res.Generated {
		log.OK("内层 PVF 已生成（耗时 %.1fs）", res.Elapsed.Seconds())
	} else {
		log.Info("内层 PVF 无需重建：%s", res.Reason)
	}
}

// forceInnerPVF 是「生成内层 PVF」按钮的实现：与 ensureInnerPVF 走同一套四态门禁，
// 但**先删掉清单**，把状态强制推到"不可信 → 重建"。返回给 UI 的结果负载。
//
// 为什么用删清单而不是加一个 force 参数：清单是"这份内层可信"的唯一凭据，删了它
// 就等价于"我不知道这份内层从哪来"，语义比一个绕过标志更诚实；也复用了已有测试覆盖的路径
// （pvfprep 的四态门禁测试都在验这条分支）。旧件由 pvfprep 轮换成 .stale-<stamp>，不删，可回溯。
func forceInnerPVF(root string, log *logbus.Bus, app *appui.App) map[string]any {
	if root == "" {
		return map[string]any{"ok": false, "error": "没有找到整合包根目录"}
	}
	binRel := config.ServerBinaryRel(root)
	if binRel == "" {
		binRel = config.DefaultServerBinary
	}
	if !check.UsesPVFDirect(binRel) {
		return map[string]any{"ok": false, "error": "当前是 JSON 模式，不需要内层 PVF"}
	}
	clientDir := config.ClientDir(root)
	if clientDir == "" {
		clientDir = filepath.Join(root, "client")
	}
	// 强制重建：拿掉可信凭据，四态门禁自然落到"无清单 → 重建"。
	if err := os.Remove(pvfprep.ManifestPath(root)); err != nil && !os.IsNotExist(err) {
		log.Warn("清理旧内层 PVF 清单失败：%v", err)
	}
	ctx, cancel := context.WithTimeout(context.Background(), 20*time.Minute)
	defer cancel()
	res, err := pvfprep.EnsureInnerPVF(ctx, root, clientDir, log)
	if err != nil {
		log.Error("内层 PVF 生成失败：%v", err)
		return map[string]any{"ok": false, "error": err.Error()}
	}
	log.OK("内层 PVF 已生成（耗时 %.1fs）", res.Elapsed.Seconds())
	return map[string]any{"ok": true, "elapsed": res.Elapsed.Seconds()}
}

// orNone 把空串显示成"未设置"，避免日志里出现"原："后面什么都没有。
func orNone(s string) string {
	if s == "" {
		return "未设置"
	}
	return s
}

// autoPrepare 在后台把"玩家本来要手动点的初始化"提前做掉，让整合包开箱即用。
//
// 安全边界（重要）：
//   - 存档已就绪（StateReady）→ 一律不动，绝不碰玩家的库文件；
//   - 只自动处理 no-init（还没写过 local.json）这一种可安全初始化的状态；
//   - 配置兼容性只处理体检判为 error 的项，移出的文件放在 runtime/disabled-configs（可逆）。
//
// 这一步很轻：业主 2026-10-05 决策「彻底移除 pgsql 支持」之后只剩内置 SQLite，
// "初始化"就是落一份 local.json（毫秒级），库文件由服务端首次连接时创建。
func autoPrepare(root string, app *appui.App, log *logbus.Bus) {
	if root == "" {
		setup.finish("未找到整合包目录（需包含 server 与 tools 文件夹）")
		return
	}
	step := func(detail string) {
		setup.step(detail)
		log.Info("%s", detail)
		app.Emit("setup.step", map[string]any{"detail": detail})
	}

	switch storeboot.Detect(root) {
	case storeboot.StateReady:
		// 已经就绪：什么都不做
	case storeboot.StateNoInit:
		step("首次使用：正在准备存档配置…")
		if _, err := storeboot.Initialize(storeboot.Options{Root: root}, log); err != nil {
			log.Error("准备存档失败：%v", err)
			setup.finish("准备存档失败：" + err.Error())
			return
		}
	}

	// 运行环境（tools/）曾经是项目依赖，现在**已不再是**：启动不再检查、不再提示、也不再
	// 下载 Go 工具链 —— 启动链上没有任何编译（业主硬性要求 2026-10-05）。
	//
	// 启动即自检 + 自动补齐（这一条要在**玩家什么都不点**的时候就完成）：服务端程序、
	// 会话编排 CLI、服务端配置三者缺一不可，全部从发布仓库的预编译包取得，**绝不编译**。
	// 位置：放在存储初始化之后（空包上那一步只是落一份 local.json）、配置兼容性检查之前
	// （兼容性检查要读服务端程序，而空包上程序正是这一步刚下载下来的）。
	// 业主 2026-10-06「准备环境有些慢」：**套件已经齐备时，整段网络探测挪到遮罩之后跑**。
	//
	// 慢的根本不是下载 —— 套件齐备时这一段里唯一可能发网络请求的是资源检查的版本 ID 闸门
	// （只读、几 KB 的 tools/manifest.json 指纹），而它三种结果没有一个需要在遮罩里等：
	// 拿不到指纹它自己就把启动器指纹写进账本（下次连这一次请求都省，见 gateByVersionID
	// 分支 C），看到新版也**只报告不应用**。这台机器实测同一请求直连 0.9–40 秒、走系统代理
	// 1.5–40 秒，而取源只有一次（不再有两源串行的最坏情况）—— 玩家不必在遮罩后面白等。
	//
	// 缺件（空包 / 首次装）时**照旧挡住**：下面的配置兼容性检查要读那个刚下载下来的服务端
	// 程序，顺序不能倒；而且那时玩家等的是一次真下载，遮罩是诚实的。
	// 并发安全：prebuilt 里那把包级 mu 已经把"取预编译服务端程序"串行化（DefaultStatus 也
	// 会报 busy），所以后台这一轮与玩家同时点「开始游戏」不会各下一份。
	if st := prebuilt.Probe(root, nil); st.Ready() {
		log.OK("环境已准备完成")
		setup.finish("")
		go func() {
			startupPrepared(root, log, app)
			// 后台这一轮只写日志：遮罩已经收了，再发 setup.step 会把 loading 顶回来。
			prepareConfigCompat(root, log, func(detail string) { log.Info("%s", detail) })
			// 补齐结果与兼容性处理都可能改判据 → 再推一次给按钮（界面置灰/放行读的就是它）。
			emitReadiness(app, root)
		}()
		return
	}

	startupPrepared(root, log, app)

	// 服务端程序与配置是否匹配：盘上那份是发布方验证过的预编译程序，启动器**不改写它**
	// （不再就地编译），不匹配时只走可逆的"把配置移出"—— 保证"能启动"永远优先。
	prepareConfigCompat(root, log, step)

	log.OK("环境已准备完成")
	setup.finish("")
}

// prepareConfigCompat 是准备链里"配置要配得上当前服务端程序"那一段。
//
// step 只用来把进度讲给遮罩听；后台跑的那一轮传一个只写日志的实现（见 autoPrepare），
// 遮罩已经收了，这时候再发 setup.step 会把 loading 重新顶出来。
func prepareConfigCompat(root string, log *logbus.Bus, step func(string)) {
	step("检查服务端配置兼容性…")
	if conflicts := check.IncompatibleConfigs(root); len(conflicts) > 0 {
		step(fmt.Sprintf("有 %d 处配置需要更新的服务端程序，正在处理…", len(conflicts)))
		log.Info("有 %d 处配置需要更新的服务端程序；当前程序来自发布仓库的预编译包，"+
			"启动器不会就地编译，改为把不兼容的配置移出（可逆）", len(conflicts))
		if moved, err := check.FixCompat(root); err != nil {
			log.Warn("自动处理不兼容配置失败：%v", err)
		} else if len(moved) > 0 {
			log.OK("已自动移出 %d 个与服务端不匹配的配置（可逆，位于 runtime/disabled-configs）", len(moved))
		}
	}
}

// quietUpdateCheck 启动后静默检查服务端与启动器自身是否有更新：只提示、不下载。
func quietUpdateCheck(app *appui.App, log *logbus.Bus) {
	root := repoRoot()
	if root == "" {
		return
	}
	// 独立日志总线：不接界面、不落盘，避免探测过程刷屏
	quiet := logbus.New(20)
	ctx, cancel := context.WithTimeout(context.Background(), 60*time.Second)
	defer cancel()

	if ep, branch, enabled := config.UpdateSource(root); enabled {
		res, err := update.Check(ctx, update.Options{
			Endpoint: ep, Branch: branch, Root: root, Log: quiet,
		})
		if err == nil && res.HasUpdate {
			log.Info("检测到服务端更新：%d 个新提交（「更新」页可见，不会自动下载）", len(res.Commits))
			app.Emit("update.available", map[string]any{
				"commits": len(res.Commits),
				"files":   len(res.Files),
				"latest":  res.Remote.ShortSHA,
			})
		}
	}

	sep, sbranch := config.SelfUpdateSource(root)
	exePath, _ := os.Executable()
	if st, err := selfupdate.CheckExe(ctx, sep, sbranch, exePath, appVersion); err == nil && st.HasUpdate {
		if st.SameVersionDifferentBytes {
			log.Info("启动器有更新：版本号仍为 %s，但发布件已重新打包（内容不同，「设置」页可更新）", st.Current)
		} else {
			log.Info("启动器有新版本：%s（当前 %s，「设置」页可更新）", st.Latest, st.Current)
		}
		app.Emit("selfupdate.available", map[string]any{
			"latest":  st.Latest,
			"current": st.Current,
			"notes":   st.Notes,
		})
	}
}
