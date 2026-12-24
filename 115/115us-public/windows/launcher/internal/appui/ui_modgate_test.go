package appui

// ui_modgate_test.go —— 「装了服务端层的 mod，但当前服务端程序里没有它」这条事实在界面上的
// 两处接法（安装回报 + 起前闸门）的守门。
//
// 业主 2026-10-12 定的形态是「安装回报 + 起前一键去编译」：安装照样成功，但必须把"这份程序里
// 没有它"说成事实并给一颗能按的「立即编译」；点「开始游戏」时若还有这种缺口，后端**不启动也不
// 偷编译**，改成弹「编译并继续 / 取消」让玩家决定。
//
// 这里最容易悄悄坏掉的四件事都不是编译错误：
//	① 界面自己判"编没编进去" ⇒ 与 MOD 列表「生效」列分叉，实机表现就是"界面说未生效、
//	   点开始游戏却直接放行"（或反过来把没问题的会话挡在门外）；
//	② 「要玩家决定」排在「已启动」分支之后 ⇒ 决定框永远不弹，玩家直接撞在服务端自带的
//	   fail-closed 退出上，只会停在连接界面；
//	③ 「编译并继续」把 RPC 名硬编在界面里 ⇒ 后端换名字，玩家只得到「未知方法」；
//	④ 用 onceEvent 等编译结果 ⇒ 后端整条预算是 60 分钟，前端先到点就把"等待结果超时"
//	   盖在后端更有信息量的原文上。
// 所以两条路上的判据一律取自后端载荷（serverBinary / compileGate），界面只排版。

import (
	"os"
	"path/filepath"
	"regexp"
	"strings"
	"testing"
)

// launcherGo 读 cmd/launcher 下的源文件，并归一换行（工作树是 CRLF，库内是 LF，
// 跨行 needle 在两种行尾下都要能匹配）。
func launcherGo(t *testing.T, name string) string {
	t.Helper()
	return readGoFile(t, filepath.Join("..", "..", "cmd", "launcher", name))
}

// modlibGo 读 internal/modlib 下的源文件（判据本体在那里）。
func modlibGo(t *testing.T, name string) string {
	t.Helper()
	return readGoFile(t, filepath.Join("..", "modlib", name))
}

func readGoFile(t *testing.T, path string) string {
	t.Helper()
	data, err := os.ReadFile(path)
	if err != nil {
		t.Fatalf("读 %s 失败（界面这里的接线守门依赖它）：%v", path, err)
	}
	return strings.ReplaceAll(string(data), "\r\n", "\n")
}

// goBlock 从锚点往后切出所属那一段：到下一个空行、或到本层 if 块的收口为止（取更靠前的那个），
// 最多 2000 字。用它是因为 game.start 里那一坨嵌在很长的 switch 里，按整份文件判会把别处的
// 字面量一起算进来（"这一段没编译"就会因为几百行外有人编译而判红）。
func goBlock(t *testing.T, text, anchor string) string {
	t.Helper()
	i := strings.Index(text, anchor)
	if i < 0 {
		t.Fatalf("cmd/launcher 的源文件里找不到锚点 %q：这段接线被摘掉了？", anchor)
	}
	rest := text[i:]
	end := len(rest)
	for _, term := range []string{"\n\n", "\n\t\t}\n"} {
		if j := strings.Index(rest, term); j >= 0 && j < end {
			end = j
		}
	}
	if end > 2000 {
		end = 2000
	}
	return rest[:end]
}

// gateDialogJS 切出一棵树的 showCompileGate（含它的 actions 数组）。
func gateDialogJS(t *testing.T, dir string) string {
	t.Helper()
	return jsSlice(t, readUI(t, dir+"/app.js"),
		"function showCompileGate(", "\n  async function runCompileThenStart(")
}

// gateRunJS 切出一棵树的 runCompileThenStart 与它的收尾监听（含 server.rebuild.done 那段）。
func gateRunJS(t *testing.T, dir string) string {
	t.Helper()
	return jsSlice(t, readUI(t, dir+"/app.js"),
		"async function runCompileThenStart(", "\n  // 导出诊断包")
}

// TestUIInstallReportQuotesBackendVerdicts：安装回报里那句"到底编没编进当前服务端程序"
// 必须逐字取自后端 serverBinary 的逐项结论，界面不得第二套判定。
func TestUIInstallReportQuotesBackendVerdicts(t *testing.T) {
	ops := modlibGo(t, "ops.go")
	if !strings.Contains(ops, "`json:\"serverBinary,omitempty\"`") {
		t.Error("internal/modlib/ops.go 的 OpResult 没有 serverBinary 这个字段：安装回报就带不出结论")
	}
	if !strings.Contains(ops, "s.attachCompileGaps(res)") {
		t.Error("internal/modlib/ops.go 的 Install 尾部没有 attachCompileGaps：结论没有写进安装回报")
	}

	rep := modlibGo(t, "compilegap.go")
	// verdict 的三种取值在 Go 侧是常量、在 JS 侧是字符串比较，两边必须一字不差。
	verdicts := map[string]string{}
	for _, m := range regexp.MustCompile(`(Check[A-Za-z]+)\s*=\s*"([a-z]+)"`).FindAllStringSubmatch(rep, -1) {
		verdicts[m[1]] = m[2]
	}
	for _, name := range []string{"CheckPresent", "CheckMissing", "CheckUnknown"} {
		if verdicts[name] == "" {
			t.Errorf("internal/modlib/compilegap.go 里取不到 %s 的字面值：界面无从对照", name)
		}
	}

	for _, tree := range uiTrees {
		tree := tree
		t.Run(tree.variant, func(t *testing.T) {
			js := readUI(t, tree.dir+"/app.js")

			// 载荷的读取面：只能读后端那几个键。
			for _, want := range []string{"r.serverBinary", "rep.checks", "rep.gaps", "c.verdict", "c.note"} {
				if !strings.Contains(js, want) {
					t.Errorf("%s/app.js 缺少 %q：安装回报里的结论必须来自后端载荷，界面不自己判", tree.dir, want)
				}
			}
			// 三种判据各有各的措辞，且逐条对得上后端的常量值（把"没判成"写成"已经在程序里"是假绿灯）。
			for _, want := range []string{"verdict === 'present'", "verdict === 'missing'", "verdict === 'unknown'"} {
				if !strings.Contains(js, want) {
					t.Errorf("%s/app.js 缺少分支 %q：present / missing / unknown 必须分开说", tree.dir, want)
				}
			}
			for _, name := range []string{"CheckPresent", "CheckMissing", "CheckUnknown"} {
				needle := "verdict === '" + verdicts[name] + "'"
				if verdicts[name] != "" && !strings.Contains(js, needle) {
					t.Errorf("%s/app.js 里没有 %s（后端 %s = %q）：两边的判据值分叉了",
						tree.dir, needle, name, verdicts[name])
				}
			}
			// 「这一条没判成」不许被写成"要重编"或"已经有了"：兜底那句必须含糊并指向列表那一列。
			fallback := jsSlice(t, js, "verdict === 'unknown'", "\n  }\n")
			if !strings.Contains(fallback, "MOD 列表那一列") {
				t.Errorf("%s/app.js 里 unknown 之后的兜底那句没指向 MOD 列表：判不成时不许装作知道", tree.dir)
			}

			// 缺口那块必须挂在安装回报的步骤面板里，并给一颗真的能编译的按钮。
			box := jsSlice(t, js, "function modGapBox(", "\n  function modRenderSteps(")
			if !strings.Contains(box, "rebuildServer()") {
				t.Errorf("%s/app.js 的缺口块里没有「立即编译」的实际动作（rebuildServer）：那颗按钮是死的", tree.dir)
			}
			for _, want := range []string{"g.note", "g.name", "g.id"} {
				if !strings.Contains(box, want) {
					t.Errorf("%s/app.js 的缺口块缺少 %q：后端给的逐项说明必须原样列出来", tree.dir, want)
				}
			}
			render := jsSlice(t, js, "function modRenderSteps(", "\n  async function modRunOp(")
			if !strings.Contains(render, "modGapBox(gaps)") || !strings.Contains(render, "modServerLine(verdicts, s.id)") {
				t.Errorf("%s/app.js 的 modRenderSteps 没有把后端结论排进步骤面板", tree.dir)
			}
			// 旧那句"下次点开始游戏会就地编译"必须已经不在了：后端不偷编译。
			if strings.Contains(js, "下次点「开始游戏」会就地编译") {
				t.Errorf("%s/app.js 还在说「下次点开始游戏会就地编译」：后端在启动这条路上根本不编译，这句是骗玩家", tree.dir)
			}
		})
	}
}

// TestUICompileGateDialog：起前闸门那颗框 = 「编译并继续」（主按钮）/「取消」，一颗不多不少，
// 正文全部由后端载荷排出来。
func TestUICompileGateDialog(t *testing.T) {
	for _, tree := range uiTrees {
		tree := tree
		t.Run(tree.variant, func(t *testing.T) {
			js := readUI(t, tree.dir+"/app.js")
			dialog := gateDialogJS(t, tree.dir)
			text := jsSlice(t, js, "function compileGateText(", "\n  function showCompileGate(")

			// 正文只排后端原话：判据（summary）、逐项（mods）、后果（consequence）。
			for _, want := range []string{"g.summary", "g.mods", "g.consequence"} {
				if !strings.Contains(text, want) {
					t.Errorf("%s/app.js 的 compileGateText 缺少 %q：这句话必须由后端说", tree.dir, want)
				}
			}
			for _, want := range []string{"text: '编译并继续'", "style: 'btn-primary'", "text: '取消'"} {
				if !strings.Contains(dialog, want) {
					t.Errorf("%s/app.js 的闸门框缺少 %q：\n%s", tree.dir, want, dialog)
				}
			}
			if n := len(regexp.MustCompile(`text: '[^']*',`).FindAllString(dialog, -1)); n != 2 {
				t.Errorf("起前闸门只许有两颗按钮（编译并继续 / 取消），实际 %d 颗：\n%s", n, dialog)
			}

			// 「取消」= 一个 RPC 都不调、不启动。
			cancel := jsSlice(t, dialog, "text: '取消'", "\n        },")
			for _, bad := range []string{"api.call(", "startGame(", "runCompileThenStart(", "server.rebuild"} {
				if strings.Contains(cancel, bad) {
					t.Errorf("%s/app.js 的「取消」分支里出现了 %q：取消必须什么都不做（不编译、不启动）——\n%s",
						tree.dir, bad, cancel)
				}
			}
			if !strings.Contains(cancel, "appendLog(") {
				t.Errorf("%s/app.js 的「取消」没在日志里留一句：玩家事后要能看出那次取消", tree.dir)
			}
		})
	}
}

// TestUIStartShowsCompileGateBeforeStarted：game.start 返回 compileGate 时必须变成那颗框，
// 而且排在「已启动」分支之前（决定没做完就报"正在启动…"是假象）。
func TestUIStartShowsCompileGateBeforeStarted(t *testing.T) {
	for _, tree := range uiTrees {
		tree := tree
		t.Run(tree.variant, func(t *testing.T) {
			js := readUI(t, tree.dir+"/app.js")
			start := jsSlice(t, js, "async function startGame(", "\n  async function stopGame(")

			if !strings.Contains(start, "r.compileGate") || !strings.Contains(start, "showCompileGate(r.compileGate, mode)") {
				t.Errorf("%s/app.js 的 startGame 没有把 compileGate 变成那颗框（不是 toast、也不是让后端偷编译）：\n%s",
					tree.dir, start)
			}
			i := strings.Index(start, "showCompileGate(r.compileGate, mode)")
			j := strings.Index(start, "if (r && r.started)")
			if i < 0 || j < 0 || i > j {
				t.Errorf("%s/app.js 里「要玩家决定」没有排在「已启动」分支之前（决定框 %d / 已启动分支 %d）", tree.dir, i, j)
			}
			// 「修复 / 取消」那条框也要仍在：两件事各自决定，后一条不许把前一条顶掉。
			if !strings.Contains(start, "showPairDecision(r.decision, mode)") {
				t.Errorf("%s/app.js 的 startGame 丢了「修复 / 取消」那条分支", tree.dir)
			}
			k := strings.Index(start, "showPairDecision(r.decision, mode)")
			if k < 0 || k > i {
				t.Errorf("%s/app.js 里两条决定框的先后不对（配对框 %d / 闸门 %d）", tree.dir, k, i)
			}
		})
	}
}

// TestUICompileGateRunsBackendRPCAndResumesOnDone：「编译并继续」只调载荷给的那个 RPC，
// 并且**只在这次真的是为启动而发起**之后，才认领 server.rebuild.done 去续那次启动。
func TestUICompileGateRunsBackendRPCAndResumesOnDone(t *testing.T) {
	main := launcherGo(t, "main.go")
	if !strings.Contains(main, `app.Handle("server.rebuild"`) {
		t.Error(`cmd/launcher/main.go 没有注册 server.rebuild：那颗「立即编译」点下去只会得到「未知方法」`)
	}

	for _, tree := range uiTrees {
		tree := tree
		t.Run(tree.variant, func(t *testing.T) {
			run := gateRunJS(t, tree.dir)

			// RPC 名取自载荷（后端给什么就调什么）。
			if !strings.Contains(run, "api.call((g && g.rebuild) || 'server.rebuild')") {
				t.Errorf("%s/app.js 的「编译并继续」没有走载荷里的 RPC 名：\n%s", tree.dir, run)
			}
			// 后端"没真正开始"的两种答复（已在跑 / 已排队）不能认领别人的收尾事件。
			bail := jsSlice(t, run, "if (r && r.started === false)", "\n    }")
			if !strings.Contains(bail, "return;") || !strings.Contains(bail, "r.detail") {
				t.Errorf("%s/app.js 里编译没开始时必须直接返回并展示后端那句 detail：\n%s", tree.dir, bail)
			}
			if strings.Contains(bail, "compileGateResume =") {
				t.Errorf("%s/app.js 在编译没开始的情况下登记了续启动标记：会去认领一次不属于它的收尾事件", tree.dir)
			}
			if i, j := strings.Index(run, "return;"), strings.Index(run, "compileGateResume = { mode: mode }"); i < 0 || j < i {
				t.Errorf("%s/app.js 里登记续启动标记必须晚于「没开始就返回」那道门", tree.dir)
			}

			// 只在 server.rebuild.done 上续，且只在编译成功时启动。
			done := jsSlice(t, run, "api.on('server.rebuild.done'", "\n  // 导出诊断包")
			if !strings.Contains(done, "if (!resume) return;") {
				t.Errorf("%s/app.js 的编译收尾没有判「这次是不是为启动发起的」：玩家自己在更新页点的编译也会被抢去续启动", tree.dir)
			}
			okAt := strings.Index(done, "if (p && p.ok)")
			if okAt < 0 {
				t.Fatalf("%s/app.js 的编译收尾没有成功分支（if p.ok）：\n%s", tree.dir, done)
			}
			tail := done[okAt:]
			cut := strings.Index(tail, "\n      return;\n    }")
			if cut < 0 {
				t.Fatalf("%s/app.js 的成功分支没有收口，本用例的切法需要跟着改", tree.dir)
			}
			okBranch, badBranch := tail[:cut], tail[cut:]
			if !strings.Contains(okBranch, "await startGame(resume.mode)") {
				t.Errorf("%s/app.js 编译成功后没有接着把那次启动做完（玩家点开始游戏是要玩）：\n%s", tree.dir, okBranch)
			}
			if !strings.Contains(badBranch, "编译没成功，本次不启动") {
				t.Errorf("%s/app.js 编译失败时没有大声说清这次不启动：\n%s", tree.dir, badBranch)
			}
			if n := strings.Count(badBranch, "startGame("); n != 0 {
				t.Errorf("%s/app.js 编译失败却启动了会话（badBranch 里 startGame 出现 %d 次）：那份程序里还是没有这些 mod，启动只会撞在 fail-closed 守卫上", tree.dir, n)
			}
			// 不用 onceEvent 抢后端原文（预算 60 分钟在编译那两段上）。
			if strings.Contains(done, "onceEvent") {
				t.Errorf("%s/app.js 用 onceEvent 等编译结果：前端到点会把后端更有信息量的原文盖掉", tree.dir)
			}

			// 更新页那颗既有的 server.rebuild.done 监听不能替这一次说话：同一秒弹两颗框，
			// 玩家分不清哪颗说的是自己刚按的那一下。
			js := readUI(t, tree.dir+"/app.js")
			for _, want := range []string{"if (!compileGateResume) toast('服务端程序已更新完成')",
				"if (!compileGateResume) showModal({"} {
				if !strings.Contains(js, want) {
					t.Errorf("%s/app.js 缺少 %q：为启动而跑的那次编译，结论必须由闸门那一路说", tree.dir, want)
				}
			}

			// 编译被排进队列 ⇒ done 不会来。续启动标记必须当场撤掉，否则几十分钟后队列里那次
			// 编译收尾会**自动把玩家拉起会话**（他没在那个时刻同意过这件事）。
			const queued = "api.on('server.rebuild.queued'"
			last := strings.LastIndex(js, queued)
			if last < 0 {
				t.Fatalf("%s/app.js 没有 server.rebuild.queued 监听", tree.dir)
			}
			window := js[last:]
			if len(window) > 500 {
				window = window[:500]
			}
			if !strings.Contains(window, "if (!compileGateResume) return;") ||
				!strings.Contains(window, "compileGateResume = null;") {
				t.Errorf("%s/app.js 的排队分支没有撤掉续启动标记：那次编译的收尾会把会话自动拉起来\n%s", tree.dir, window)
			}
		})
	}
}

// TestUICompileGateQueuesBehindOtherDialog：已经开着别的框时排队，关掉再弹（绝不互相顶掉）。
func TestUICompileGateQueuesBehindOtherDialog(t *testing.T) {
	for _, tree := range uiTrees {
		tree := tree
		t.Run(tree.variant, func(t *testing.T) {
			js := readUI(t, tree.dir+"/app.js")
			dialog := gateDialogJS(t, tree.dir)
			if !strings.Contains(dialog, "modalMask") || !strings.Contains(dialog, "pendingCompileGate = { gate: g, mode: mode }") {
				t.Errorf("%s/app.js 的闸门在别的框开着时没有排队", tree.dir)
			}
			hide := jsSlice(t, js, "function hideModal()", "\n  function showModal(")
			if !strings.Contains(hide, "pendingCompileGate") || !strings.Contains(hide, "showCompileGate(next.gate, next.mode)") {
				t.Errorf("%s/app.js 的 hideModal 没有续弹排队中的闸门（那条决定就被吞了）：\n%s", tree.dir, hide)
			}
		})
	}
}

// TestModGatePayloadKeysMatchUI：后端载荷的键 ⇄ 界面读取的属性逐条对照（与 mods.* 那条 RPC
// 对照同一思路 —— 两边在编译期谁也看不见谁，少一个键就是一片空白）。
func TestModGatePayloadKeysMatchUI(t *testing.T) {
	gate := launcherGo(t, "modgate.go")

	// 起前闸门**不编译、不写盘**：这条路上出现编译调用就是替玩家做了他没同意的决定。
	for _, bad := range []string{"forceCompileServer", "syncbuild.", "go func"} {
		if strings.Contains(gate, bad) {
			t.Errorf("cmd/launcher/modgate.go 里出现了 %q：闸门只负责把缺口变成载荷，编译要等玩家点下去", bad)
		}
	}

	for _, tree := range uiTrees {
		tree := tree
		t.Run(tree.variant, func(t *testing.T) {
			js := readUI(t, tree.dir+"/app.js")
			for _, key := range []string{"title", "mods", "summary", "consequence", "rebuild"} {
				if !strings.Contains(gate, `"`+key+`":`) {
					t.Errorf("cmd/launcher/modgate.go 的载荷里没有 %q 这个键", key)
				}
				if !strings.Contains(js, "g."+key) {
					t.Errorf("%s/app.js 没有读载荷里的 g.%s：后端给了也没人排版", tree.dir, key)
				}
			}
		})
	}
}

// TestModGateBackendWiring：起前闸门在 game.start 上的接法 —— 判据复用同一条、
// 判不成时放行、缺口才拦。顺带钉住「配对决定必须包在 decision 这一层里」这条修复
// （此前载荷是平铺返回的，界面读的是 r.decision，所以那颗「修复 / 取消」在点开始游戏
// 这条路上一次都没弹过）。
func TestModGateBackendWiring(t *testing.T) {
	main := launcherGo(t, "main.go")

	if !strings.Contains(main, "modCompileGaps(repoRoot())") {
		t.Error(`cmd/launcher/main.go 的 game.start 没有调用 modCompileGaps：起前闸门整条没接上`)
	}
	if !strings.Contains(main, `"compileGate": modGatePayload(&rep)`) {
		t.Error(`cmd/launcher/main.go 没有把缺口包成 compileGate 载荷返回`)
	}
	if !strings.Contains(main, `"decision": payload`) {
		t.Error(`cmd/launcher/main.go 的配对决定必须包在 decision 这一层里（界面读的是 r.decision，平铺返回那颗框永远不弹）`)
	}

	// 判不成 ⇒ 放行（不能把"这次没判成"变成"玩家不能启动"）。
	gate := goBlock(t, main, "modCompileGaps(repoRoot())")
	if !strings.Contains(gate, "gapErr != nil") || !strings.Contains(gate, "这一条没判成，本次不拦截") {
		t.Error("cmd/launcher/main.go：判据跑不起来时必须放行并如实记一句，不能锁死玩家")
	}
	if !strings.Contains(gate, "len(rep.Gaps) > 0") {
		t.Error("cmd/launcher/main.go：只有真的有缺口才拦（len(rep.Gaps) > 0）")
	}
	if strings.Contains(gate, "forceCompileServer") || strings.Contains(gate, "server.rebuild") {
		t.Error("cmd/launcher/main.go 的闸门这一段不许自己发起编译：编译只在玩家点「编译并继续」之后发生")
	}

	// 判据本体只有一份：闸门读的是 List() 那条「生效」列的同一判据，不发明第二套。
	rep := modlibGo(t, "compilegap.go")
	if !strings.Contains(rep, "s.List(") {
		t.Error("internal/modlib/compilegap.go 的 ReportServerBinary 必须复用 List()（与 MOD 列表「生效」列同一条判据）")
	}
	if !strings.Contains(rep, "item.Installed") || !strings.Contains(rep, "item.ServerHooks") {
		t.Error("internal/modlib/compilegap.go：判据必须只看「已装 + 含服务端 Go 钩子」这两件事")
	}
	store := modlibGo(t, "store.go")
	if !strings.Contains(store, "item.ServerHooks = true") {
		t.Error("internal/modlib/store.go 没有把 compiled 落成 ServerHooks：就需要另判一次")
	}
}
