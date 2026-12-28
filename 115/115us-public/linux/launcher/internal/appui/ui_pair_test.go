package appui

// ui_pair_test.go —— 「服务端程序 ⇄ 启动配置」读不通时那颗「修复 / 取消」确认框的界面侧守门。
//
// 为什么放在这个包：cmd/launcher 带一份要求提权的 rsrc.syso，它的测试二进制在普通权限下起不来
// （本仓该包没有测试文件），而界面与后端的接线正是"容易悄悄走回去"的地方 —— 业主 2026-10-06
// 的决策（原话）是：「不需要（打开启动器时静默自愈），只需要在有问题的时候提示玩家，然后给出
// 修复或取消按钮即可」。所以这里逐条钉住：
//
//	① 确认框**只有两颗按钮**：修复（主按钮）/ 取消；
//	② 「取消」一个 RPC 都不调、也不启动（后端在这条路上本来就一个字节都没写）；
//	③ 「修复」只调后端给的那个 RPC（server.pairRepair），成功之后才继续那次「开始游戏」；
//	   失败只展示后端那份响亮的失败文案（换了哪些文件、备份在哪），**不启动**；
//	④ 这套流程不许借用编译那套事件/文案（buildenv.progress / server.rebuild.*）——
//	   那些说的是"后台准备编译环境"/"强制编译完成"，这次根本没编译，用了就是骗玩家；
//	⑤ app.js 里每一个 $('id') 都能在 index.html 里找到（少一个就是点了没反应的死按钮）。

import (
	"regexp"
	"sort"
	"strings"
	"testing"
)

// jsSlice 从界面脚本里切一段（归一换行后再匹配；UI 资源在 CRLF 检出下是 CRLF）。
func jsSlice(t *testing.T, text, anchor, term string) string {
	t.Helper()
	text = strings.ReplaceAll(text, "\r\n", "\n")
	i := strings.Index(text, anchor)
	if i < 0 {
		t.Fatalf("app.js 里找不到锚点 %q：这段接线被摘掉了？", anchor)
	}
	rest := text[i:]
	if j := strings.Index(rest, term); j >= 0 {
		return rest[:j]
	}
	return rest
}

// pairDialogJS 切出 showPairDecision（含它的 actions 数组）。
func pairDialogJS(t *testing.T) string {
	t.Helper()
	return jsSlice(t, readUI(t, "ui/app.js"), "function showPairDecision(", "\n  // repairPairDecision")
}

// repairJS 切出 repairPairDecision（含成功/失败两条分支）。
func repairJS(t *testing.T) string {
	t.Helper()
	return jsSlice(t, readUI(t, "ui/app.js"), "async function repairPairDecision(",
		"\n  // 更新 / 编译收尾推来的同一条决定")
}

// TestUIPairDialogHasExactlyTheTwoButtons：「修复」（主按钮）/「取消」，一颗不多一颗不少。
func TestUIPairDialogHasExactlyTheTwoButtons(t *testing.T) {
	dialog := pairDialogJS(t)
	// 动作项形如 `text: '…',`（末尾带逗号）；正文里那种 `text: '…' });` 不算动作项。
	if n := len(regexp.MustCompile(`text: '[^']*',`).FindAllString(dialog, -1)); n != 2 {
		t.Errorf("确认框只许有两颗按钮（修复 / 取消），实际 %d 颗：\n%s", n, dialog)
	}
	for _, want := range []string{"text: '修复'", "style: 'btn-primary'", "text: '取消'"} {
		if !strings.Contains(dialog, want) {
			t.Errorf("确认框里缺少 %q：\n%s", want, dialog)
		}
	}
	// 正文必须来自后端那份结构化结论（键 / 路径 / 处置 / 后果），而不是前端自己编一段。
	if !strings.Contains(dialog, "pairDecisionText(d)") {
		t.Errorf("确认框正文必须由 pairDecisionText 从后端载荷拼出来：\n%s", dialog)
	}
	// 这套流程不许借用编译那套事件名。
	for _, bad := range []string{"buildenv.progress", "server.rebuild"} {
		if strings.Contains(dialog, bad) {
			t.Errorf("「修复 / 取消」这条路上出现了 %q：那是编译那套措辞（「后台准备编译环境」/「强制编译完成」），"+
				"这次根本没编译 —— 用了就是骗玩家", bad)
		}
	}
}

// TestUIPairCancelCallsNothing：「取消」= 一个 RPC 都不调、不启动、不碰任何文件。
func TestUIPairCancelCallsNothing(t *testing.T) {
	dialog := pairDialogJS(t)
	cancel := jsSlice(t, dialog, "text: '取消'", "\n        },")
	for _, bad := range []string{"api.call(", "startGame(", "repairPairDecision(", "server.pairRepair"} {
		if strings.Contains(cancel, bad) {
			t.Errorf("「取消」分支里出现了 %q：取消必须什么都不做（不调 RPC、不启动）——\n%s", bad, cancel)
		}
	}
	if !strings.Contains(cancel, "appendLog(") {
		t.Errorf("「取消」至少要在日志里留一句（玩家事后能看出那次取消）：\n%s", cancel)
	}
}

// TestUIPairRepairGoesThroughTheRPCAndContinuesTheStart：修复只走后端给的那个 RPC；
// 成功之后才继续那次「开始游戏」；失败只展示后端文案、绝不启动。
func TestUIPairRepairGoesThroughTheRPCAndContinuesTheStart(t *testing.T) {
	repair := repairJS(t)
	if !strings.Contains(repair, "api.call((d && d.repair) || 'server.pairRepair')") {
		t.Errorf("「修复」必须调后端载荷里给的那个 RPC（默认 server.pairRepair）：\n%s", repair)
	}
	// 体检行要立刻跟上（后端已丢掉旧结论、重新问过程序本人）。
	if !strings.Contains(repair, "await runCheck(false, true)") {
		t.Errorf("修复成功之后必须刷新体检行（否则「启动配置兼容性」还显示着旧结论）：\n%s", repair)
	}
	// 失败分支：展示后端那份失败文案 + 直接返回（不启动）。
	catch := jsSlice(t, repair, "} catch (e) {", "\n    }")
	if !strings.Contains(catch, "修复失败，本次不启动") {
		t.Errorf("修复失败必须大声说清这次不启动：\n%s", catch)
	}
	if !strings.Contains(catch, "return;") {
		t.Errorf("修复失败必须直接返回（不许接着启动）：\n%s", catch)
	}
	if strings.Contains(catch, "startGame(") {
		t.Errorf("修复失败却启动了会话：这一对现在读不通，启动必然白等一场：\n%s", catch)
	}
	// 成功之后：继续玩家本来那次「开始游戏」（只对 where=start 那次有意义）。
	if !strings.Contains(repair, "await startGame(mode)") {
		t.Errorf("修复成功之后要把玩家本来那次「开始游戏」接着做完（他点开始游戏是要玩）：\n%s", repair)
	}
	if i, j := strings.Index(repair, "} catch (e) {"), strings.Index(repair, "await startGame(mode)"); i < 0 || j < i {
		t.Errorf("「继续启动」必须出现在失败分支之后（只有修复成功才继续）：\n%s", repair)
	}
	if !strings.Contains(repair, "where === 'start'") {
		t.Errorf("只有启动那条路（where=start）才继续启动；更新/编译收尾那条路只提示：\n%s", repair)
	}
	for _, bad := range []string{"buildenv.progress", "server.rebuild"} {
		if strings.Contains(repair, bad) {
			t.Errorf("修复流程里出现了 %q：不许借用编译那套事件（这次根本没编译）", bad)
		}
	}
}

// TestUIStartShowsThePairDecision：点「开始游戏」拿到的结构化决定必须变成那颗确认框
// （既不是一句 toast，也不是后端偷偷修完）。
func TestUIStartShowsThePairDecision(t *testing.T) {
	js := readUI(t, "ui/app.js")
	start := jsSlice(t, js, "async function startGame(", "\n  async function stopGame(")
	if !strings.Contains(start, "r.decision") || !strings.Contains(start, "showPairDecision(r.decision, mode)") {
		t.Errorf("game.start 返回 decision 时必须弹同一条「修复 / 取消」确认框（不是 toast、也不是让后端偷修）：\n%s", start)
	}
	if i, j := strings.Index(start, "showPairDecision(r.decision, mode)"), strings.Index(start, "if (r && r.started)"); i < 0 || j < 0 || i > j {
		t.Errorf("「要玩家决定」必须排在「已启动」分支之前（决定没做完就不该报「正在启动…」）：\n%s", start)
	}
	// 更新 / 编译收尾只能**推**事件（那次 RPC 早就回去了）：界面必须听这条事件。
	if !strings.Contains(js, "api.on('server.pairDecision'") {
		t.Error("界面必须监听 server.pairDecision：更新/编译收尾那一刻没有待返回的 RPC，只能推事件")
	}
	// 已经开着别的对话框时排队，等它关掉再弹（绝不互相顶掉）。
	if !strings.Contains(js, "pendingPairDecision") || !strings.Contains(js, "function hideModal()") {
		t.Error("界面上已经开着别的对话框时，这条决定必须排队（pendingPairDecision + hideModal 里续弹）")
	}
}

// TestUIElementIDsExistInIndexHTML：每棵界面树里 app.js 的每一个 $('id') 都要能在同一棵树的
// index.html 里找到。
//
// 为什么值得单一条：拼错一个 id 不会报错，只是**静默失效**（按钮点了没反应、状态永远不更新），
// 实机上很难被注意到。这里按字面量逐一对照（`$('x')` 之外的动态用法不在本用例范围内）。
//
// 为什么逐棵树跑（第四十四批「两套界面并存」）：直观版是另一棵目录树（ui/intuitive/），
// 有自己的 index.html 与 app.js —— 只在简洁版上查，另一棵树里新加的行/按钮拼错 id 就查不到。
func TestUIElementIDsExistInIndexHTML(t *testing.T) {
	for _, tree := range uiTrees {
		tree := tree
		t.Run(tree.variant, func(t *testing.T) {
			js := readUI(t, tree.dir+"/app.js")
			html := readUI(t, tree.dir+"/index.html")

			defined := map[string]bool{}
			for _, m := range regexp.MustCompile(`id="([^"]+)"`).FindAllStringSubmatch(html, -1) {
				defined[m[1]] = true
			}
			if len(defined) == 0 {
				t.Fatalf("%s/index.html 里一个 id 都没有：界面文件读错了？", tree.dir)
			}

			used := map[string]bool{}
			for _, m := range regexp.MustCompile(`\$\('([^']+)'\)`).FindAllStringSubmatch(js, -1) {
				used[m[1]] = true
			}
			if len(used) == 0 {
				t.Fatalf("%s/app.js 里一个 $('id') 都没有：取元素的写法变了？本用例需要跟着改", tree.dir)
			}

			var missing []string
			for id := range used {
				if !defined[id] {
					missing = append(missing, id)
				}
			}
			sort.Strings(missing)
			if len(missing) > 0 {
				t.Fatalf("%s/app.js 引用了本树 index.html 里不存在的元素 id：%s（共 %d 个引用）",
					tree.dir, strings.Join(missing, ", "), len(used))
			}
		})
	}
}

// TestGMFormControlsExistInIndexHTML：gm.js 在**加载期**给静态表单控件挂监听时，
// 那个控件必须真的在 index.html 的同一个 <form> 里；顺带把 gm.js 的 $('id') 也逐个对照。
//
// 为什么单列一条（2026-10-06 实机，业主两次报「GM 读不到数据库 / GM 还是没好」）：
// 装备发送弹窗加了「锻造等级」（gm.js 里 `$('gmEquipmentForm').elements.refine_level…`
// 已经写在加载期），而 index.html 那份表单没补这个 input。那一行在加载期抛
//
//	Uncaught TypeError: Cannot set properties of undefined (setting 'oninput')
//
// **整个 gm.js 的 IIFE 就此中断**：`void run(prepareConnection)` 根本没执行，GM 窗口只剩
// 静态壳子 —— 账号/角色永远空、没有任何提示、后端一次都没有被调用（连 GM 组件都不释放）。
// 现场看起来像"读不到数据库"，实际和存档无关：换哪个整合包都一样死。
//
// 编译期看不见、app.js 那条用例也扫不到（它只看 app.js 的 id），只有真开窗才看得见。
func TestGMFormControlsExistInIndexHTML(t *testing.T) {
	for _, tree := range uiTrees {
		tree := tree
		t.Run(tree.variant, func(t *testing.T) { checkGMTreeWiring(t, tree.dir) })
	}
}

func checkGMTreeWiring(t *testing.T, dir string) {
	t.Helper()
	js := readUI(t, dir+"/gm.js")
	html := readUI(t, dir+"/index.html")

	// ① index.html 里每个 <form id="X"> 定义了哪些控件名。
	forms := map[string]map[string]bool{}
	for _, m := range regexp.MustCompile(`(?s)<form id="([^"]+)"[^>]*>(.*?)</form>`).FindAllStringSubmatch(html, -1) {
		names := map[string]bool{}
		for _, n := range regexp.MustCompile(`name="([^"]+)"`).FindAllStringSubmatch(m[2], -1) {
			names[n[1]] = true
		}
		forms[m[1]] = names
	}
	if len(forms) == 0 {
		t.Fatal("index.html 里一个 <form id=\"…\"> 都没有：界面结构变了，本用例需要跟着改")
	}

	// ② gm.js 加载期挂的监听：$('<表单 id>').elements.<控件名>.oninput / .onchange = …
	bind := regexp.MustCompile(`\$\(\s*'([^']+)'\s*\)\.elements\.([A-Za-z_][A-Za-z0-9_]*)\.(?:oninput|onchange)\s*=`)
	matches := bind.FindAllStringSubmatch(js, -1)
	if len(matches) == 0 {
		t.Fatal("gm.js 里一条加载期表单绑定都没找到：写法变了？本用例需要跟着改")
	}
	var missing []string
	for _, m := range matches {
		formID, name := m[1], m[2]
		names, ok := forms[formID]
		if !ok {
			missing = append(missing, formID+"（这个 <form> 不存在）")
			continue
		}
		if !names[name] {
			missing = append(missing, formID+"."+name)
		}
	}
	if len(missing) > 0 {
		sort.Strings(missing)
		t.Fatalf("%s/gm.js 在加载期绑定了本树 index.html 里不存在的表单控件：%s\n"+
			"（这一行会在加载期抛 TypeError，整个 GM 页面直接失联 —— 必须两边一起改）",
			dir, strings.Join(missing, ", "))
	}

	// ③ 顺带：gm.js 的 $('id') 也都要在 index.html 里能找到（同 app.js 那条的判据）。
	defined := map[string]bool{}
	for _, m := range regexp.MustCompile(`id="([^"]+)"`).FindAllStringSubmatch(html, -1) {
		defined[m[1]] = true
	}
	var badIDs []string
	for _, m := range regexp.MustCompile(`\$\('([^']+)'\)`).FindAllStringSubmatch(js, -1) {
		if !defined[m[1]] {
			badIDs = append(badIDs, m[1])
		}
	}
	if len(badIDs) > 0 {
		sort.Strings(badIDs)
		t.Fatalf("%s/gm.js 引用了本树 index.html 里不存在的元素 id：%s", dir, strings.Join(badIDs, ", "))
	}
}
