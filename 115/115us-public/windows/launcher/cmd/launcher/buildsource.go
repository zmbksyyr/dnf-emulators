package main

// 「从源码编译服务端」的 IPC 接线：整条编译能力只有这一个入口（`server.buildFromSource`）。
//
// 业主 2026-10-05 定位：编译能力是「开发者」页里的**额外选项** ——"点击了就下载，不点击不带"。
// 所以这里没有任何自动触发：只有界面点「下载并编译」/「只下载编译环境」才会调这个 RPC；
// State / Estimate 只做只读探测（stat），打开开发者页不会下载一个字节。
//
// 为什么实现不写在这里：cmd/launcher 带一份 requireAdministrator 清单（rsrc.syso），
// 只要该包下出现 _test.go，`go test ./...` 就会因为测试二进制要求提权而整体失败（历史事故，
// 已实测复现）。所以实现放在 internal/buildenv（可测、有替身编译器测试），这里只做三件事：
//
//	① 把 RPC 参数原样交给 buildenv.IPC 分发（action=estimate|ensure|build）；
//	② 把进度/结果翻成界面事件：build.progress / build.done / build.failed；
//	③ 在会替换正在运行的程序之前挡一下（guard 由 registerHandlers 注入会话状态判断）。
//
// 【接线（一行）】cmd/launcher/main.go 的 registerHandlers 里，在 guardIdle 定义**之后**
// （例如紧跟在 registerStorageSync(...) 那行后面）加：
//
//	registerBuildSource(app, log, func(what string) error { return guardIdle(what) })
//
// 加这一行之前，本函数不会被调用，界面调用 server.buildFromSource 会得到"未知方法"。
// 之所以不直接改进 main.go：那条线由另一位（源链/备用源 + 版本号 1.6.5）负责，避免同文件冲突。

import (
	"encoding/json"

	"dfolauncher/internal/appui"
	"dfolauncher/internal/buildenv"
	"dfolauncher/internal/logbus"
)

// registerBuildSource 注册唯一的「从源码编译」RPC 方法。
//
// guard 可为 nil（无会话判断时不做拦截）；参数形如 {"action":"build"}，缺省 action = build。
func registerBuildSource(app *appui.App, log *logbus.Bus, guard func(what string) error) {
	app.HandleAsync("server.buildFromSource", func(raw json.RawMessage) (any, error) {
		ipc := buildenv.IPC{
			Root:  repoRoot(),
			Log:   log,
			Guard: guard,
			// 阶段通知：界面用 stage 区分"取包 / 编译中 / 完成"，detail 直接显示。
			Phase: func(phase, detail string) {
				app.Emit("build.progress", map[string]any{
					"stage":  phase,
					"detail": detail,
				})
			},
			// 下载字节进度：界面按 done/total 画进度条（total<=0 = 进入解压，无百分比）。
			Progress: func(name string, done, total int64) {
				app.Emit("build.progress", map[string]any{
					"stage": "download",
					"name":  name,
					"done":  done,
					"total": total,
				})
			},
		}
		result, err := ipc.Dispatch(raw)
		if err != nil {
			app.Emit("build.failed", map[string]any{"ok": false, "error": err.Error()})
			return nil, err
		}
		app.Emit("build.done", map[string]any{"ok": true, "result": result})
		return result, nil
	})
}
