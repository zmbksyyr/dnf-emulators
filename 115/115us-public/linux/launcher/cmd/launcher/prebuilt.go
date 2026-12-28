// 启动链上的"预编译服务端程序套件"接缝：把 internal/prebuilt 的判定与补齐接到界面上。
//
// 2026-10-05 业主硬性要求：最终的启动器 exe 在「开始游戏」时绝不能让玩家环境做任何编译。
// 判定与取包逻辑在 internal/prebuilt（那里才是可单测的地方 —— cmd/launcher 带一份要求提权的
// rsrc.syso，测试二进制在普通权限下起不来）；这里只负责：
//
//	① 把进度接到"准备环境"遮罩与界面事件上；
//	② 给出"现在能不能点开始游戏"的判据（服务端套件 + 客户端配置）；
//	③ 首次运行请玩家选 DFO.exe。
package main

import (
	"encoding/json"

	"dfolauncher/internal/appui"
	"dfolauncher/internal/config"
	"dfolauncher/internal/logbus"
	"dfolauncher/internal/prebuilt"
)

// probeOrchestratorCLI 是"盘上那份编排 CLI 自述支持 launch 吗"的探测（实现见 internal/prebuilt）。
func probeOrchestratorCLI(root string) string {
	return prebuilt.Probe(root, nil).CLI
}

// ensurePrebuiltServer 确保预编译服务端程序套件就位（**绝不编译**），并把过程讲给界面听。
//
// 已经齐备时零开销（不发任何网络请求、也不弹遮罩）；返回 ready/installed 与可展示的错误。
func ensurePrebuiltServer(root string, log *logbus.Bus, app *appui.App, reason string) (ready, installed bool, err error) {
	if root == "" {
		return false, false, nil
	}
	shown := false
	hooks := prebuilt.Hooks{
		Step: func(detail string) {
			shown = true
			emitSetupStep(app, detail)
			if app != nil {
				// 按钮旁那句"正在获取服务端程序 42%"（与遮罩同一套文案）。
				app.Emit("prebuilt.progress", map[string]any{"detail": detail})
			}
		},
		Progress: func(name string, done, total int64) {
			if app != nil {
				app.Emit("tools.progress", map[string]any{"name": name, "done": done, "total": total})
			}
		},
	}
	ready, installed, err = prebuilt.Ensure(root, log, hooks, reason)
	if shown {
		// 遮罩由这里收尾；静默准备（autoPrepare）正在跑时 hideSetupIfIdle 不会抢它的遮罩。
		hideSetupIfIdle(app)
		log.Info("套件状态：%s", prebuilt.Probe(root, nil).MissingText())
	}
	if app != nil && (err != nil || installed || !ready) {
		// 状态确实变了才推判据：probeOrchestratorCLI 会起一次 `--help` 探测进程，
		// 在"本来就齐备"的常见路径上不该白跑。
		emitReadiness(app, root)
	}
	return ready, installed, err
}

// emitSetupStep 把一句进度文案推到界面的准备遮罩上（与 autoPrepare / server.rebuild 同一机制）。
func emitSetupStep(app *appui.App, detail string) {
	if app == nil {
		return
	}
	setup.step(detail) // 让 setup.status 也能查到当前步骤
	app.Emit("setup.step", map[string]any{"detail": detail})
}

// hideSetupIfIdle 收起准备遮罩，但**不抢**静默准备（autoPrepare）的遮罩：它还在跑时由它自己收。
func hideSetupIfIdle(app *appui.App) {
	if app == nil {
		return
	}
	if snap := setup.snapshot(); snap["running"] == true {
		return
	}
	// ok:false 且不带 message：界面只收遮罩、不弹"环境已准备完成"的 toast（与 server.rebuild 同法）。
	app.Emit("setup.done", map[string]any{"ok": false})
}

// readinessSnapshot 是"现在能不能点开始游戏"的完整判据（界面禁用/启用按钮与提示文案都读它）。
//
// 两档分开给：can_start = 完整启动（要客户端），server_can_start = 「仅启动服务端」那一档
// （不需要客户端）。界面据此分别置灰「开始游戏」与「仅启动服务端」。
func readinessSnapshot(root string) map[string]any {
	st := prebuilt.Probe(root, nil)
	busy, busyDetail := prebuilt.DefaultStatus.Snapshot()
	clientDir := config.ClientDir(root)
	clientOK := clientDir != "" && len(missingClientFiles(clientDir)) == 0

	serverGate := ""
	switch {
	case busy:
		serverGate = busyDetail
	case !st.Ready():
		serverGate = "正在准备服务端程序…（" + st.MissingText() + "）"
	}
	clientGate := ""
	if !clientOK {
		if clientDir == "" {
			clientGate = "请先点「选择 DFO.exe…」选中游戏目录里的 DFO.exe（它旁边应有 Script.pvf / sk.dat）"
		} else {
			clientGate = "所选游戏目录里找不到 DFO.exe / Script.pvf / sk.dat：请重新点「选择 DFO.exe…」"
		}
	}
	gate := serverGate
	if gate == "" {
		gate = clientGate
	}
	return map[string]any{
		"server_ready":      st.Ready(),
		"server_missing":    st.MissingText(),
		"server_busy":       busy,
		"server_can_start":  st.Ready() && !busy,
		"server_detail":     serverGate,
		"client_configured": clientDir != "",
		"client_ready":      clientOK,
		"client_dir":        clientDir,
		"client_detail":     clientGate,
		"can_start":         st.Ready() && clientOK && !busy,
		"detail":            gate,
		"root":              root,
	}
}

// emitReadiness 把最新判据推给界面（按钮置灰/启用、提示文案）。
func emitReadiness(app *appui.App, root string) {
	if app == nil {
		return
	}
	app.Emit("readiness.changed", readinessSnapshot(root))
}

// registerReadinessHandler 注册 readiness.state：界面加载后、以及每次状态变化后拉一次判据。
func registerReadinessHandler(app *appui.App) {
	app.Handle("readiness.state", func(json.RawMessage) (any, error) {
		return readinessSnapshot(repoRoot()), nil
	})
}

// startupPrepared 是"打开启动器后的静默准备"里与预编译程序有关的那一段：
// 补齐服务端程序/编排 CLI/配置（只下载，绝不编译），然后把就绪判据推给界面。
//
// 位置说明：它在 storeboot 初始化之后、配置兼容性检查之前跑 —— 兼容性检查要读服务端程序，
// 而空包（只有一个 exe）上这一步才刚把程序下载下来。
func startupPrepared(root string, log *logbus.Bus, app *appui.App) {
	if root == "" {
		return
	}
	if _, _, err := ensurePrebuiltServer(root, log, app, "打开启动器时静默检查"); err != nil {
		// 启动时的静默准备是"尽力而为"：失败只如实记一条（玩家还能进界面看引导），
		// 真正的报错留给「开始游戏」那一步（那时他才需要一个可执行的下一步）。
		log.Warn("启动时补齐预编译服务端程序失败：%v", err)
	}
	emitReadiness(app, root)
}

// promptClientIfNeeded 在"从来没配置过客户端位置"时，请界面自动弹一次既有的「选择 DFO.exe…」引导。
//
// 只**请求**界面弹（事件 client.prompt），真正的选择器仍是既有的 config.pickClientDir
// （原生文件对话框与其文案不变）—— 不新造对话框。
func promptClientIfNeeded(app *appui.App, log *logbus.Bus) {
	root := repoRoot()
	detail := prebuilt.NeedsClientPrompt(root)
	if detail == "" {
		return
	}
	log.Info("尚未配置游戏客户端位置：%s", detail)
	if app != nil {
		app.Emit("client.prompt", map[string]any{"detail": detail})
	}
}

// missingClientFiles 检查客户端目录是否包含三件套，返回缺失的文件名。
//
// 实现收敛到 internal/prebuilt.ClientMissing（与 readiness 判据同一份清单）。
func missingClientFiles(dir string) []string {
	return prebuilt.ClientMissing(dir)
}
