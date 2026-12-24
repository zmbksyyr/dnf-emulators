package main

// 「MOD 工具」页的 IPC 接线：mod 库的列表 / 导入 / 导出 / 删除 / 批量安装 / 批量卸载。
//
// 设计口径来自业主文档（mods/modkit-web/README.md §六「给启动器接入用的 API 契约」）：
// 那份文档给的是"把 store.go 的三处换成启动器的实现"的接入建议 —— 本文件就是照它做的：
//
//	列表 / 导入校验 / 导出 / 删除 → internal/modlib（校验用引擎的 modkit.LoadPackage）
//	安装 / 卸载                  → internal/modkit 的 InstallLayers / UninstallLayers
//
// 为什么不在这里实现业务：cmd/launcher 带一份要求提权的 rsrc.syso，只要有 _test.go，
// `go test ./...` 就会因为测试二进制要提权而整体失败（历史事故）。所以能测的全在 internal/modlib。
//
// 原「汉化补丁」的两个 RPC（mods.status / mods.set）已按业主 2026-10-06 的决策下线：
// 那个勾选框与它背后的 modtool.Inspect/Set 不再是界面入口（internal/modtool 本身保留 ——
// 启动链 internal/run 仍在用它注入汉化宿主）。

import (
	"encoding/json"
	"fmt"
	"net/url"
	"os"
	"path/filepath"
	"sort"
	"strings"
	"time"

	"dfolauncher/internal/appui"
	"dfolauncher/internal/config"
	"dfolauncher/internal/logbus"
	"dfolauncher/internal/modlib"
	"dfolauncher/internal/win32"
)

// modPageSizes 是界面允许的每页条数（与 modkit-web 一致）。
var modPageSizes = []int{10, 20, 50, 100}

// registerModlib 注册「MOD 工具」页的全部 RPC。
//
// guard 可为 nil；非 nil 时"批量安装/卸载"（真写盘那一半）要求游戏环境空闲 ——
// 装 server 层要就地编译服务端，环境跑着的时候编译出来的东西换不上去，还会留下
// "源码已换、跑的还是旧程序"的半更新状态。
func registerModlib(app *appui.App, log *logbus.Bus, guard func(what string) error) {
	store := func() (*modlib.Store, error) {
		root := repoRoot()
		return modlib.New(modlib.DefaultDir(root), config.ClientDir(root), root)
	}

	// ---- 列表（分页）----
	//
	// 走异步：这一条要遍历库目录并统计每个 mod 的字节数（dirSize），库里放了一个几十万文件的
	// mod 时同步跑会把 WebView2 的窗口消息线程一起堵住（窗口看起来像死了）。
	// 界面的 api.call 两种通道都吃，异步不会让它多写一行。
	app.HandleAsync("mods.list", func(raw json.RawMessage) (any, error) {
		var args struct {
			Page int `json:"page"`
			Size int `json:"size"`
		}
		_ = json.Unmarshal(raw, &args)

		s, err := store()
		if err != nil {
			return nil, err
		}
		items, note, err := s.List()
		if err != nil {
			return nil, err
		}
		// 把"注册表说已安装、但不在库内"的 mod 补进来。
		//
		// 列表只扫库目录，安装状态来自注册表 —— 两者不一致时那些 mod 在页面上是**隐形的**
		//（注册表有、列表没有）。任何非库内安装路径都会造成它：CLI、脚本、别的工具。
		// 实测：115us.dragonrobe4.npkindex 从 .tmp 直接装，客户端上生效了但页面上凭空少一条。
		// 这些条目的 DirName 为空，界面据此渲染成只读。
		if extra, xerr := s.OutsideLibrary(); xerr == nil && len(extra) > 0 {
			items = append(items, extra...)
		}

		size := args.Size
		if !validPageSize(size) {
			size = 20
		}
		total := len(items)
		pages := (total + size - 1) / size
		if pages < 1 {
			pages = 1
		}
		page := args.Page
		if page < 1 {
			page = 1
		}
		if page > pages {
			page = pages
		}
		start := (page - 1) * size
		end := start + size
		if end > total {
			end = total
		}
		rows := items[start:end]
		if rows == nil {
			rows = []modlib.Mod{}
		}

		client := config.ClientDir(repoRoot())
		return map[string]any{
			"modsDir":   s.Dir,
			"clientDir": client,
			"note":      note,
			"page":      page,
			"size":      size,
			"pages":     pages,
			"total":     total,
			"sizes":     modPageSizes,
			"items":     rows,
		}, nil
	})

	// ---- mod 自带编辑页：操作列那颗「编辑」按钮 ----
	//
	// 契约（mods/modkit-web/README.md §2.1）：mod 包里带 settings/manifest.json +
	// settings/index.html = 它拥有自己的管理页，页面与数据读写都归 mod 自己负责，
	// 启动器只做三件事：发现它、把它渲染出来、替它读写它声明过的那几个文件。
	// 这里把编辑页以本机 HTTP 服务方式暴露，并交给系统默认浏览器打开 ——
	// 与 modkit-web 的体验一致（那套工具本身就是在浏览器里用的）。
	//
	// 为什么是系统浏览器而不是启动器内嵌窗口：编辑页是 mod 作者写的任意 HTML，
	// 它按 modkit-web 的 HTTP 契约拿数据（同源 fetch），内嵌的 file:// 界面接不了；
	// 而浏览器就是这些页面的原生容器。
	app.Handle("mods.edit.open", func(raw json.RawMessage) (any, error) {
		var args struct {
			Key string `json:"key"`
		}
		if err := json.Unmarshal(raw, &args); err != nil || strings.TrimSpace(args.Key) == "" {
			return nil, fmt.Errorf("没有指定要打开的 mod")
		}
		s, err := store()
		if err != nil {
			return nil, err
		}
		mod, err := s.FindModByKey(args.Key)
		if err != nil {
			return nil, err
		}
		if mod == nil {
			return nil, fmt.Errorf("列表里没有这一项：%s", args.Key)
		}
		hint := s.SettingsHint(*mod)
		if hint == nil {
			return nil, fmt.Errorf("这个 mod 没有自带管理页（包里没有 settings 目录）")
		}
		base, err := ensureSettingsServer(repoRoot())
		if err != nil {
			return nil, fmt.Errorf("启动编辑页服务失败：%w", err)
		}
		pageURL := base + "/api/settings/page?key=" + url.QueryEscape(args.Key)
		if err := openInBrowser(pageURL); err != nil {
			log.Warn("打开编辑页失败：%v", err)
			return nil, fmt.Errorf("打开浏览器失败：%w", err)
		}
		log.OK("已打开「%s」的编辑页：%s", hint.Title, pageURL)
		return map[string]any{"url": pageURL, "title": hint.Title}, nil
	})

	// ---- 导入：先弹「打开」，再只校验不落盘（把每个 mod 的通过/问题逐条交给界面）----
	//
	// 异步：文件选择框是模态的，会阻塞调用线程直到玩家选完；走同步会把 WebView2
	// 的 UI 线程一起卡住（窗口看起来像死了）。同 store.import 的既有口径。
	app.HandleAsync("mods.inspect", func(json.RawMessage) (any, error) {
		s, err := store()
		if err != nil {
			return nil, err
		}
		zipPath, err := win32.PickFile(0, "选择要导入的 mod 包（.zip）",
			filepath.Dir(s.Dir),
			win32.FileFilter{Label: "mod 包 (*.zip)", Pattern: "*.zip"},
			win32.FileFilter{Label: "所有文件 (*.*)", Pattern: "*.*"})
		if err != nil {
			log.Warn("打开 mod 包选择对话框失败：%v", err)
			return nil, err
		}
		if zipPath == "" {
			return map[string]any{"cancelled": true}, nil
		}
		cands, err := s.Inspect(zipPath)
		if err != nil {
			log.Warn("校验 mod 包失败（%s）：%v", filepath.Base(zipPath), err)
			return map[string]any{"zip": zipPath, "error": err.Error()}, nil
		}
		ok := 0
		for _, c := range cands {
			if len(c.Problems) == 0 {
				ok++
			}
		}
		log.Info("mod 包校验完成：%s（%d 个 mod，%d 个通过）", filepath.Base(zipPath), len(cands), ok)
		return map[string]any{"zip": zipPath, "candidates": cands, "ok": ok}, nil
	})

	// ---- 导入：校验通过才落盘（overwrite=false 时已存在的目录跳过）----
	app.HandleAsync("mods.import", func(raw json.RawMessage) (any, error) {
		var args struct {
			Zip       string `json:"zip"`
			Overwrite bool   `json:"overwrite"`
			DryRun    bool   `json:"dryRun"`
		}
		if err := json.Unmarshal(raw, &args); err != nil || strings.TrimSpace(args.Zip) == "" {
			return nil, fmt.Errorf("没有指定要导入的 mod 包")
		}
		s, err := store()
		if err != nil {
			return nil, err
		}
		rep, err := s.Import(args.Zip, args.Overwrite, args.DryRun)
		if err != nil {
			log.Warn("导入 mod 失败：%v", err)
			return map[string]any{"report": rep, "error": err.Error()}, nil
		}
		if len(rep.Imported) > 0 {
			log.OK("已导入 %d 个 mod：%s", len(rep.Imported), strings.Join(rep.Imported, "、"))
		}
		for _, skip := range rep.Skipped {
			log.Info("导入跳过：%s", skip)
		}
		return map[string]any{"report": rep}, nil
	})

	// ---- 导出：1 个 = 形态 A（zip 根就是 mod 根）；多个 = 形态 B（每个一个子目录）----
	app.HandleAsync("mods.export", func(raw json.RawMessage) (any, error) {
		var args struct {
			Keys []string `json:"keys"`
		}
		_ = json.Unmarshal(raw, &args)
		s, err := store()
		if err != nil {
			return nil, err
		}
		if len(args.Keys) == 0 {
			return nil, fmt.Errorf("请先勾选要导出的 mod")
		}
		names := make([]string, 0, len(args.Keys))
		for _, k := range args.Keys {
			names = append(names, filepath.Base(strings.ReplaceAll(k, "\\", "/")))
		}
		sort.Strings(names)
		defName := names[0]
		if len(names) > 1 {
			defName = fmt.Sprintf("mods-%d个-%s", len(names), time.Now().Format("20060102-150405"))
		}
		dest, err := win32.PickSaveFile(0, "导出 mod 包（保存为 .zip）",
			filepath.Dir(s.Dir), defName+".zip", "zip",
			win32.FileFilter{Label: "mod 包 (*.zip)", Pattern: "*.zip"},
			win32.FileFilter{Label: "所有文件 (*.*)", Pattern: "*.*"})
		if err != nil {
			log.Warn("打开「另存为」对话框失败：%v", err)
			return nil, err
		}
		if dest == "" {
			return map[string]any{"cancelled": true}, nil
		}

		f, err := os.Create(dest)
		if err != nil {
			return nil, err
		}
		exported, expErr := s.Export(args.Keys, f)
		closeErr := f.Close()
		if expErr != nil {
			// 半截包不许留在盘上：它会看起来像一个能用的 zip（导入时才报错）。
			_ = os.Remove(dest)
			log.Warn("导出 mod 失败：%v", expErr)
			return nil, expErr
		}
		if closeErr != nil {
			_ = os.Remove(dest)
			return nil, closeErr
		}
		fi, statErr := os.Stat(dest)
		var size int64
		if statErr == nil {
			size = fi.Size()
		}
		log.OK("已导出 %d 个 mod（%s）：%s", len(exported), modlib.HumanSize(size), dest)
		return map[string]any{
			"path":     dest,
			"count":    len(exported),
			"names":    exported,
			"size":     size,
			"sizeText": modlib.HumanSize(size),
		}, nil
	})

	// ---- 批量删除（含依赖检查：被别的 mod 依赖时整批拒绝）----
	app.HandleAsync("mods.delete", func(raw json.RawMessage) (any, error) {
		var args struct {
			Keys []string `json:"keys"`
		}
		_ = json.Unmarshal(raw, &args)
		s, err := store()
		if err != nil {
			return nil, err
		}
		if len(args.Keys) == 0 {
			return nil, fmt.Errorf("请先勾选要删除的 mod")
		}
		res, err := s.Delete(args.Keys)
		if err != nil {
			log.Warn("删除 mod 失败：%v", err)
			return map[string]any{"done": res.Done, "error": err.Error()}, nil
		}
		log.OK("已删除 %d 个 mod：%s", len(res.Done), strings.Join(res.Done, "、"))
		return map[string]any{"done": res.Done}, nil
	})

	// ---- 批量安装 / 卸载：走引擎的四层安装与逐字节还原 ----
	//
	// 位置要求：这两个 RPC 必须在 guardIdle 赋值之后注册（本函数在 main.go 里就是这么调的）。
	app.HandleAsync("mods.install", func(raw json.RawMessage) (any, error) {
		return runModOp(app, log, guard, raw, true)
	})
	app.HandleAsync("mods.uninstall", func(raw json.RawMessage) (any, error) {
		return runModOp(app, log, guard, raw, false)
	})

	// ---- 启用 / 停用：一枚开关，落点由这个 mod 自己认的凭据决定 ----
	//
	// 为什么**不设空闲闸门**（与安装/卸载相反）：这一条既不重编译也不落位文件，改的只是启停凭据；
	// 而服务端从 2026-10-11 起每秒轮询那份清单并把在跑的集合迁过去（internal/servermod 的
	// Reconcile + cmd/wireprobe/servermod_live.go）。游戏跑着的时候翻开关，效果当场就来 ——
	// 加了闸门就等于把这套热加载又降级回"重启服务端才生效"。客户端那一半同理：
	// 插件按存盘即生效的那类（rules.json）也不用退游戏。
	//
	// 为什么拒绝"哪一半都不管"的 id：写进去就是一条僵尸记录（目录早没了、名单里还挂着 id），
	// 或者更糟 —— 改了一个没人看的键。落点判据全在 internal/modlib/enable.go，这里只转发。
	app.HandleAsync("mods.setEnabled", func(raw json.RawMessage) (any, error) {
		var args struct {
			ID      string `json:"id"`
			Enabled bool   `json:"enabled"`
		}
		if err := json.Unmarshal(raw, &args); err != nil || strings.TrimSpace(args.ID) == "" {
			return nil, fmt.Errorf("没有指定要切换的 mod")
		}
		s, err := store()
		if err != nil {
			return nil, err
		}
		plan, err := s.EnablePlanBy(args.ID)
		if err != nil {
			return nil, err
		}
		res, err := s.SetEnabled(plan, args.Enabled, "启动器 "+appVersion)
		if err != nil {
			log.Warn("切换 mod 启用状态失败（%s）：%v", args.ID, err)
			return nil, err
		}
		what := "停用"
		if args.Enabled {
			what = "启用"
		}
		log.OK("已%s mod：%s —— %s", what, args.ID, res.Describe())
		return map[string]any{
			"id":           args.ID,
			"enabled":      args.Enabled,
			"scope":        plan.Scope,
			"wroteServer":  res.WroteServer,
			"wroteClient":  res.WroteClient,
			"needsRestart": res.NeedsRestart,
			"hint":         res.Describe(),
		}, nil
	})

	// ---- Lua 规则脚本：<启动器根>\mods\*.lua 的列出 / 读 / 写 / 删 / 导入 ----
	//
	// 目录口径 2026-10-06 起改为**启动器根的 mods/**（与 mod 包同级平铺，原来的
	// server/work/dfo-lan/mods/scripts 作废）。
	//
	// 这一块管的是**服务端真正读的目录**（服务端启动装配奖励管线时会一并加载），
	// 所以它是"不重新编译就能加一条规则"的正式入口；写法与判据都在 internal/modlib
	// 与引擎（internal/modkit）里，这里只做参数解析与回报。
	//
	// 不设空闲闸门：这些文件只有服务端启动时才读一次，写它们不碰正在运行的游戏/服务端
	// （真正的生效时点由界面写明"改完要重启服务端"）。
	scriptStore := func() (*modlib.ScriptStore, error) {
		root := repoRoot()
		return modlib.NewScriptStore(root, config.ClientDir(root))
	}

	app.HandleAsync("mods.scripts", func(json.RawMessage) (any, error) {
		s, err := scriptStore()
		if err != nil {
			return nil, err
		}
		return s.List()
	})

	// 打开脚本目录（业主 2026-10-06：界面上点它无事发生）。
	//
	// 为什么不让界面拿列表里的路径去调通用的「打开指定目录」：
	//   - 脚本目录在"还没装过带脚本的 mod、也没在这一页存过脚本"时**并不存在**，
	//     那条通用 RPC 会以"目录不存在"拒绝，而前端用的是安静调用 —— 点了毫无反应；
	//   - 这条路的语义是"给我看看脚本该放哪儿"，第一次点就该能用。
	// 所以先按 modlib 的同一口径把目录建出来（与 Save 同源），再开；权限范围仍照
	// 通用那条的红线：只许开发包内的目录。
	app.Handle("mods.scriptOpenDir", func(json.RawMessage) (any, error) {
		s, err := scriptStore()
		if err != nil {
			return nil, err
		}
		dir, err := s.EnsureDir()
		if err != nil {
			log.Warn("打开规则脚本目录失败：%v", err)
			return nil, err
		}
		if !underDir(repoRoot(), dir) {
			return nil, fmt.Errorf("拒绝打开整合包之外的路径：%s", dir)
		}
		if err := openInExplorer(dir); err != nil {
			log.Warn("打开规则脚本目录失败：%v", err)
			return nil, fmt.Errorf("打开脚本目录失败：%w", err)
		}
		log.OK("已打开规则脚本目录：%s", dir)
		return map[string]any{"dir": dir}, nil
	})

	app.HandleAsync("mods.scriptRead", func(raw json.RawMessage) (any, error) {
		var args struct {
			Name string `json:"name"`
		}
		if err := json.Unmarshal(raw, &args); err != nil || strings.TrimSpace(args.Name) == "" {
			return nil, fmt.Errorf("没有指定要打开的脚本")
		}
		s, err := scriptStore()
		if err != nil {
			return nil, err
		}
		body, err := s.Read(args.Name)
		if err != nil {
			return nil, err
		}
		// 连哈希一起回：保存时用它挡住"两个人同时编辑互相盖掉"。
		sha := ""
		if items, lerr := s.List(); lerr == nil {
			for _, it := range items.Items {
				if strings.EqualFold(it.Name, args.Name) {
					sha = it.SHA256
					break
				}
			}
		}
		return map[string]any{"name": args.Name, "body": body, "sha256": sha}, nil
	})

	app.HandleAsync("mods.scriptSave", func(raw json.RawMessage) (any, error) {
		var args struct {
			Name string `json:"name"`
			Body string `json:"body"`
			SHA  string `json:"sha256"`
		}
		if err := json.Unmarshal(raw, &args); err != nil || strings.TrimSpace(args.Name) == "" {
			return nil, fmt.Errorf("没有指定要保存的脚本名")
		}
		s, err := scriptStore()
		if err != nil {
			return nil, err
		}
		res, err := s.Save(args.Name, args.Body, args.SHA)
		if err != nil {
			log.Warn("保存规则脚本失败：%v", err)
			return nil, err
		}
		if res.Created {
			log.OK("已新建规则脚本：%s", res.Name)
		} else {
			log.OK("已保存规则脚本：%s", res.Name)
		}
		log.Info("规则脚本要重启服务端才生效（不需要重新编译）")
		return res, nil
	})

	app.HandleAsync("mods.scriptDelete", func(raw json.RawMessage) (any, error) {
		var args struct {
			Name string `json:"name"`
		}
		if err := json.Unmarshal(raw, &args); err != nil || strings.TrimSpace(args.Name) == "" {
			return nil, fmt.Errorf("没有指定要删除的脚本")
		}
		s, err := scriptStore()
		if err != nil {
			return nil, err
		}
		if err := s.Delete(args.Name); err != nil {
			log.Warn("删除规则脚本失败：%v", err)
			return nil, err
		}
		log.OK("已删除规则脚本：%s", args.Name)
		return map[string]any{"name": args.Name}, nil
	})

	app.HandleAsync("mods.scriptImport", func(json.RawMessage) (any, error) {
		s, err := scriptStore()
		if err != nil {
			return nil, err
		}
		list, err := s.List()
		if err != nil {
			return nil, err
		}
		startDir := list.ModuleDir
		picked, err := win32.PickFile(0, "选择要导入的规则脚本（.lua）", startDir,
			win32.FileFilter{Label: "Lua 脚本 (*.lua)", Pattern: "*.lua"},
			win32.FileFilter{Label: "所有文件 (*.*)", Pattern: "*.*"})
		if err != nil {
			log.Warn("打开规则脚本选择对话框失败：%v", err)
			return nil, err
		}
		if picked == "" {
			return map[string]any{"cancelled": true}, nil
		}
		res, err := s.Import(picked)
		if err != nil {
			log.Warn("导入规则脚本失败：%v", err)
			return nil, err
		}
		log.OK("已导入规则脚本：%s（来自 %s）", res.Name, filepath.Base(picked))
		log.Info("规则脚本要重启服务端才生效（不需要重新编译）")
		return res, nil
	})
}

// runModOp 是「批量安装 / 批量卸载」的共用路径：参数解析 → 空闲闸门 → 引擎调用 → 回报。
//
// 一条 mod 的失败**不返回 Go error**：那样界面只拿到一句字符串，看不到引擎原文
// （而原文正是操作者判断"为什么没装上"的唯一依据）。error 只留给参数/前置条件不对。
func runModOp(app *appui.App, log *logbus.Bus, guard func(string) error, raw json.RawMessage, install bool) (any, error) {
	what := "卸载 mod"
	if install {
		what = "安装 mod"
	}
	var args struct {
		Keys   []string `json:"keys"`
		DryRun bool     `json:"dryRun"`
	}
	if err := json.Unmarshal(raw, &args); err != nil || len(args.Keys) == 0 {
		return nil, fmt.Errorf("请先勾选要%s的 mod", strings.TrimSuffix(what, " mod"))
	}
	// 预演（dry-run）不写盘：游戏运行时也允许，玩家可以先看清要改什么再退游戏。
	if !args.DryRun && guard != nil {
		if err := guard(what); err != nil {
			return nil, err
		}
	}

	root := repoRoot()
	s, err := modlib.New(modlib.DefaultDir(root), config.ClientDir(root), root)
	if err != nil {
		return nil, err
	}
	opts := modlib.OpOptions{
		DryRun: args.DryRun,
		Root:   root,
		Emit: func(line string) {
			app.Emit("mods.progress", map[string]any{"action": what, "line": line})
		},
	}
	var res *modlib.OpResult
	if install {
		res, err = s.Install(args.Keys, opts)
	} else {
		res, err = s.Uninstall(args.Keys, opts)
	}
	if err != nil {
		log.Warn("%s失败：%v", what, err)
		return nil, err
	}
	for _, line := range res.Notes {
		log.Info("%s：%s", what, line)
	}
	if args.DryRun {
		log.Info("%s（预演）：%s", what, res.Summary)
	} else if len(res.Failed) > 0 {
		log.Warn("%s：%s", what, res.Summary)
	} else {
		log.OK("%s：%s", what, res.Summary)
	}
	// 安装成功 ≠ 现在在跑。把"当前服务端程序里到底有没有它"作为事实说出来：
	// 判据与 MOD 列表那一列同一份（modlib.ReportServerBinary），玩家才不会等到服务端
	// 因「声明与注册不一致」fail-closed 退出之后才回头查是哪一步没编。
	// ServerBinary 为 nil 的情形（预演、卸载、判据读不到）退回原来那句通用提醒。
	if res.ServerBinary != nil {
		needsRebuild := map[string]bool{}
		for _, step := range res.Steps {
			if step.OK && step.NeedsRebuild {
				needsRebuild[strings.ToLower(step.ID)] = true
			}
		}
		for _, check := range res.ServerBinary.Checks {
			switch check.Verdict {
			case modlib.CheckMissing:
				log.Warn("mod %s：**当前服务端程序里没有它**（含 Go 钩子，要编进二进制才在跑）。%s", check.ID, check.Note)
			case modlib.CheckUnknown:
				log.Warn("mod %s：没能确认它在不在当前服务端程序里。%s", check.ID, check.Note)
			default:
				if needsRebuild[strings.ToLower(check.ID)] {
					log.Info("mod %s 含 server 层 Go 钩子：当前服务端程序里已经有它，不用重新编译", check.ID)
				}
			}
		}
	} else {
		for _, step := range res.Steps {
			if step.OK && step.NeedsRebuild {
				log.Warn("mod %s 含 server 层 Go 钩子：**需要重新编译服务端**才会生效（MOD 列表会标出未编译状态）", step.ID)
			}
		}
	}
	return res, nil
}

// validPageSize 只接受界面给出的那几档，避免被传一个 100000 把整库一次拖出来。
func validPageSize(size int) bool {
	for _, s := range modPageSizes {
		if s == size {
			return true
		}
	}
	return false
}
