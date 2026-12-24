// syncbuild.go —— 「服务端程序怎么弄到位」的**唯一接线点**（业主 2026-10-05 口径；2026-10-06 追加强制编译）。
//
// 两条路（都是玩家自己点下去的显式动作）：
//
//	A. 源码同步之后的**自动**决策（ensureServerProgram，更新页的「更新到最新 / 切换 / 回退」）——
//	   规则按"编译环境能不能**物化**"分成两档，判据见 buildenv.CompileEnvAvailable：
//
//	① 能物化 ⇒ 按源码**就地编译**：调 internal/buildenv 的 Ensure + Build —— 与命令行
//	     `--build-server=build` 完全同一份实现（本文件**不碰编译器**，只做决策与接线），
//	     编出 bin/wireprobe-pvf.exe 与 bin/dfolauncher.exe；成功后把
//	     server/launcher.local.json 的 server_binary 指到刚编出来的那个程序。
//	     "能物化"有两层（业主 2026-10-05 追加的口径）：
//	       · tools/go（Go 工具链）与 tools/gopath/pkg/mod（依赖模块缓存）**已经解压**在盘上 → 零下载；
//	       · 还没解压，但发布方随包放的 tools\tools-go.zip / tools\tools-gopath-mod.zip
//	         （或它的 .partNN 分片）就在整合包内、且与清单 size+sha256 一致 → 先就地解压再编译，
//	         同样零下载。业主原话：「这个在点击编译的时候检查到就应该自动解压」。
//	 ② 两件都物化不了（普通玩家：整合包里只有发布仓库的预编译程序，既没解压过、也没有随包的包文件）
//	   ⇒ 与从前完全一致：internal/prebuilt.Ensure 按发布清单取回**预编译**程序套件。
//
// 为什么只挂在**显式动作**上：调用方只有两处 —— 更新页的「更新到最新 / 切换 / 回退」
// （runServerUpdate）与「编译服务端」按钮（server.rebuild）——都是玩家自己点下去的。
// 玩家路径（「开始游戏」、打开启动器时的静默准备）仍然只走 prebuilt.Ensure，一个字都不问本判据；
// 那条路由 internal/prebuilt 与 internal/buildenv 的守门测试钉住"绝不编译"（见两包的 guard 测试）。
//
// B.「编译服务端」按钮（server.rebuild）走的是**强制编译**（forceCompileServer，业主 2026-10-06
// 原话：「我需要的是一个一个强制编译按钮」）：它**不问**判据 A 的物化结论，也**不**回落到预编译程序 ——
// 玩家点了就是要编；编不出来（盘上没有包文件、源也取不到、编译报错、目标被占用…）就大声失败，
// 盘上原来那份程序一个字节都不动。两条路共用 compileServerFromSource 这一份实现。
//
// 2026-10-06 追加（业主原话：「下载改为后台下载，不要弹窗占着，大家可以一边玩一边下」）：
// 「编译服务端」按钮这一整件事被拆成**两段**，因为"能不能与会话并行"在两步上正好相反 ——
//
//	阶段① prepareCompileEnv：取/解压编译环境（go / gopath-mod / server-src，约 141 MB）。
//	  可以与会话并行 ⇒ 后台跑、**不弹模态**（进度走日志面板 + 界面底部状态条）、
//	  **不拦**「开始游戏」/「仅启动服务端」，玩家一边玩一边下；关掉启动器就没了（不续传）。
//	阶段② forceCompileServer：编译 + 发布 + 切换 server_binary。
//	  必须会话空闲（Windows 不能覆盖运行中的 exe，边跑边换会留下半更新状态）⇒ 会话在跑时
//	  **排队**，由停止钩子（runQueuedCompile，挂在会话变成 PhaseIdle 那一个收口上，
//	  自动停服/手动停止都走它）或启动前的检查（beforeSessionStart）接着做完，绝不静默丢请求。
//
// 2026-10-06 追加（业主口径：「编译组件下载进度不要遮罩，当道这俩框中间」）：**更新之后自动触发
// 的那次编译**也走同一条**非模态**出口（background=true）—— 进度走界面底部状态条
// （server.rebuild.phase / buildenv.progress）与运行日志，整屏准备遮罩只留给"打开启动器时的
// 静默准备"（autoPrepare → prebuilt 程序）。见 ensureServerProgram 里的调用点。
//
// 2026-10-06 追加（业主日志 01:54 / 02:02，本文件所有"复核"的理由）：**编译成功 ≠ 这一对能跑**。
// 02:02 现场点了「强制编译服务端」，编译成功、程序也切过去了，紧接着「开始游戏」仍然报
// 「Unknown profile key or invalid value: DFO_ATTUNEMENT_QUANTITY_MULTIPLIER」—— 因为那份
// configs 比程序**和源码**都新，重编修不好它。所以编译/取包收尾时必须用 check.ProfileMismatch
// **复核"新程序能不能读当前配置"**，不通过就绝不打印"已启用本地服务端"这种成功结论
// （见 compileServerFromSource 的收尾与 verifyProgramPair）。
//
// 两段之间的调度状态（单飞、排队、阶段）在 internal/buildqueue（可单测）。
package main

import (
	"context"
	"fmt"
	"os"
	"path/filepath"
	"strings"
	"sync"
	"time"

	"dfolauncher/internal/appui"
	"dfolauncher/internal/buildenv"
	"dfolauncher/internal/buildqueue"
	"dfolauncher/internal/check"
	"dfolauncher/internal/config"
	"dfolauncher/internal/logbus"
	"dfolauncher/internal/pairfix"
	"dfolauncher/internal/serverbuild"
	"dfolauncher/internal/update"
)

// 编译的四个触发点（只影响给玩家看的措辞：日志行与界面状态条文案据此选词）。
//
// 业主 2026-10-06 点名要能看出"这次是谁触发的"：「停止后自动编译…」/「启动前应用已编好的候选…」。
const (
	triggerButton = "button" // 玩家点了「强制编译服务端」
	triggerStop   = "stop"   // 会话停止之后自动接着做（自动停服与手动「停止游戏」都走这个收口）
	triggerStart  = "start"  // 启动会话之前发现还有排队的编译
	triggerUpdate = "update" // 源码同步成功之后的**自动**编译（2026-10-06：与手动编译同一条非模态出口）
)

// 「本机能不能把编译环境**物化**」这条判据本身在 internal/buildenv（CompileEnvAvailable）：
// 那个包能被单测覆盖，而 cmd/launcher 带一份要求提权的 rsrc.syso、测试二进制在普通权限下起不来。
//
// 业主 2026-10-05 原话：「按规则，这种情况下点「更新到最新」仍会取预编译程序。请先跑一次：
// **这个在点击编译的时候检查到就应该自动解压**」—— 「检查到」就是 buildenv.DecideProgramRoute：
// 包在盘上（且校验一致）就算检查到了，这一轮该编译，而不是去网上取预编译程序。
// 路由决策（编译 / 取预编译）也一并收进了那个包（DecideProgramRoute），见它的注释。

// ensureServerProgram 是"源码刚同步完，把服务端程序弄到位"的自动决策点。
//
// 返回：
//
//	ready    ：这次之后服务端程序是否就位**且能读当前配置**（可以启动会话）；
//	compiled ：这次走的是**编译**这条路（false = 走了发布清单的预编译程序那条路）；
//	err      ：失败原因（可直接展示给玩家/日志）。其中有一档是"程序就位了、但这一对读不通、
//	           已经把「修复 / 取消」推给玩家"（2026-10-06 业主决策之后不再自动修）——
//	           它同样返回非 nil（ready=false），调用方据此打出"下次启动可能不匹配"的警告。
//
// 失败绝不让启动器指向半成品：编译失败时**不改** server_binary，盘上原来那份程序原样保留
// （buildenv.Build 只在编译成功后才发布 bin/wireprobe-pvf.exe，发布前会先备份旧程序），
// 玩家仍然起得来 —— 只是这一轮的新源码还没变成程序。
//
// 2026-10-06 01:54/02:02 现场追加：这一步做完**必须复核程序⇄配置这一对**（verifyProgramPair）。
// 02:02 那次强制编译"成功"了、程序也切过去了，可配置比程序与源码都新，紧接着启动仍报同一个
// 「Unknown profile key or invalid value: …」。所以走完任何一条路都复核一遍；不一致时
// （2026-10-06 业主决策：「不需要（打开启动器时静默自愈），只需要在有问题的时候提示玩家，
// 然后给出修复或取消按钮即可」）**不再自动换文件**，而是把「修复 / 取消」推给玩家
// （promptPairRepair），并如实把 ready 置 false —— 这次之后这一对仍然读不通，除非玩家点「修复」。
func ensureServerProgram(root string, log *logbus.Bus, app *appui.App, reason string) (ready, compiled bool, err error) {
	if root == "" {
		return false, false, nil
	}
	// 判据收敛在 internal/buildenv（可单测）：能物化就编译，不能就取预编译程序。
	switch buildenv.DecideProgramRoute(root) {
	case buildenv.RoutePrebuilt:
		// 普通玩家这条路：与从前一字不差（只按发布清单取回，绝不编译）。
		log.Info("本机没有可用的编译环境（%s 与 %s 都不在，整合包内也没有随包的 go/gopath-mod 包文件）：按发布清单取回预编译程序（本机不编译）",
			buildenv.GoExePath(root), buildenv.ModCacheDir(root))
		ready, _, err = ensurePrebuiltServer(root, log, app, reason)
		if err == nil {
			if m := verifyProgramPair(root); m != nil {
				// 2026-10-06 业主决策：程序取回来了、这一对却仍读不通**不再自动修** ——
				// 把同一条「修复 / 取消」推给界面（那一刻没有对话框开着，见 promptPairRepair），
				// 并把"这一对读不通"如实交回调用方：applyStaged 会打出既有那句
				// "服务端程序没有就位（下次启动可能因源码与程序不匹配失败）"的警告。
				promptPairRepair(root, log, app, m, "update")
				return false, false, fmt.Errorf("按发布清单取回的程序与当前启动配置读不通（%d 个键）："+
					"已经把「修复 / 取消」交给玩家（界面上的「修复」按钮）；不修复的话，"+
					"下次「开始游戏」会再问一次（本次没有替换任何文件）", len(m.Keys))
			}
		}
		return ready && err == nil, false, err
	}

	// 已经在盘上解压好了 / 随包的包文件校验一致（这一轮就地解压，零下载）—— 两种情况都按源码编译。
	if buildenv.CompileEnvPresent(root) {
		log.Info("检测到本机已备齐编译环境（tools/go + tools/gopath/pkg/mod）：本次同步后按源码编译服务端")
	} else {
		log.Info("检测到整合包内随包的编译环境包文件（与清单 size+sha256 一致）：先就地解压（零下载），再按源码编译服务端")
	}
	// background=true（业主 2026-10-06 口径：「编译组件下载进度不要遮罩，当道这俩框中间」）：
	// 更新之后的自动编译与手动「强制编译服务端」走**同一条非模态出口** ——
	// 进度走界面底部状态条（server.rebuild.phase / buildenv.progress）与运行日志，绝不弹
	// "打开启动器时准备环境"那块整屏遮罩（那块只留给 autoPrepare 的静默准备）。
	if app != nil {
		app.Emit("server.rebuild.phase", map[string]any{
			"phase": "build", "trigger": triggerUpdate,
			"detail": "更新后自动编译：正在按源码编译本地服务端为 exe（首次可能几分钟，可继续停留在界面里）…",
		})
	}
	_, compileErr := compileServerFromSource(root, log, app, "按源码编译", true)
	if app != nil {
		// 与「强制编译服务端」同一套收尾事件：界面据此收起底部状态条并复检（措辞由界面按
		// trigger 选词；这里带上 trigger=update，日志/排查能看出这次是谁触发的）。
		payload := map[string]any{"ok": compileErr == nil, "trigger": triggerUpdate,
			"binary": serverbuild.ServerProgramPath(root)}
		if compileErr != nil {
			payload["error"] = compileErr.Error()
		}
		app.Emit("server.rebuild.done", payload)
	}
	if compileErr != nil {
		return false, true, compileErr
	}
	// 编出来了 ≠ 这一对能跑：compileServerFromSource 的收尾已经复核过、也把同一条
	// 「修复 / 取消」推给了玩家（这一句读的是同一次点击里缓存的结论，不会再起一个进程）。
	// 读不通 ⇒ ready=false + 一句警告交回调用方，让 applyStaged 打出既有那句
	// "服务端程序没有就位（下次启动可能因源码与程序不匹配失败）"—— 绝不报成"这次更新万事大吉"。
	if m := verifyProgramPair(root); m != nil {
		return false, true, fmt.Errorf("「服务端程序 ⇄ 启动配置」读不通（%d 个键）：已经把「修复 / 取消」交给玩家"+
			"（界面上的「修复」按钮）；不修复的话，下次「开始游戏」会先问一次（本次编译没有替换任何文件）", len(m.Keys))
	}
	return true, true, nil
}

// verifyProgramPair 复核"服务端程序 ⇄ 启动配置"这一对；仍不匹配时返回守卫那份**结构化结论**
// （nil = 这一对读得通，可以启动）。
//
// 这是 2026-10-06 01:54 / 02:02 现场的直接补丁：更新换了 configs/** 而盘上的程序还是旧的
// （bin/*.exe 不在更新范围内），编排程序加载 profile 时直接退出；02:02 那次"强制编译成功"
// 也没能修好它（配置比源码新）。判据只此一处（check.PairCheck，直接问程序本人）。
//
// 2026-10-06 业主决策（原话）：「不需要（打开启动器时静默自愈），只需要在有问题的时候提示玩家，
// 然后给出修复或取消按钮即可」—— 所以调用方拿到这份结论之后**不再自动修**，只把它推给玩家
// （见 promptPairRepair）；修复只在玩家点「修复」之后由 server.pairRepair 做。
func verifyProgramPair(root string) *check.PairMismatch {
	return check.PairCheck(root)
}

// pairRepairRPC 是「修复」按钮调的那一个 RPC 方法名（界面与后端共用同一个字面量）。
const pairRepairRPC = "server.pairRepair"

// pairDecisionEvent 是"这一对读不通、要玩家决定"的**推送**事件名。
//
// 为什么更新/编译收尾只能用推送（业主问的"那一刻没有对话框开着怎么办"）：那两个动作是玩家
// 几秒~几分钟前点下的，它们的 RPC 结论早就回给界面了，收尾时才发生的"这一对读不通"没有任何
// 可以挂靠的返回值 —— 只能推事件，由界面弹同一条「修复 / 取消」确认框（业主认可：对话框出现在
// 更新/编译结束的那一刻）。玩家点「取消」或直接关掉它 = 一个字节都不写，下次「开始游戏」还会再问一次。
const pairDecisionEvent = "server.pairDecision"

// pairDecisionPayload 把守卫那份结论变成"要玩家决定"的载荷（界面据此弹「修复 / 取消」）。
//
// 字段一个都不许少（业主口径：提示玩家"哪儿有问题"，然后给出修复或取消按钮）：
//
//	keys / profile / program —— 哪儿读不通（键 + 盘上位置，包根相对路径）；
//	advice                   —— 方向准确的处置（守卫原话：该重编还是该换资源、为什么）；
//	consequence              —— 一句后果（不修复就无法启动）；
//	repair                   —— 点「修复」要调的那个 RPC（界面不自己拼方法名）；
//	where                    —— 这次是谁问的：start（点「开始游戏」）/ update / compile（两条收尾）。
//
// 纯取值：不读盘、不联网、不写文件 —— "拿到这份载荷"本身对整合包零影响。
func pairDecisionPayload(root string, m *check.PairMismatch, where string) map[string]any {
	d := m.Decision()
	return map[string]any{
		"needsDecision": true,
		"kind":          "profile-pair",
		"title":         "启动配置与服务端程序不匹配",
		"keys":          d.Keys,
		"profile":       d.ProfileRel,
		"program":       d.ProgramRel,
		"advice":        d.Advice,
		"consequence":   d.Consequence,
		"repair":        pairRepairRPC,
		"where":         where,
	}
}

// promptPairRepair 把同一条「修复 / 取消」推给界面（**更新 / 编译收尾**那条路；启动路径直接在
// game.start 的返回值里带上同一份载荷，不需要走事件）。
//
// 三种情形逐条说清（这也是"那一刻没有对话框开着"的处置）：
//
//	app != nil 且界面上没有别的对话框 —— 界面收到 pairDecisionEvent 立刻弹确认框；
//	app != nil 但界面上正开着别的对话框（例如关闭确认）—— 界面把这条决定**排队**，
//	  等那个对话框关掉再弹（见 app.js 的 showPairDecision），绝不互相顶掉；
//	app == nil（命令行 / 没有界面）—— 没有对话框可弹，如实退化为"日志里给同一条处置"，
//	  等于玩家点了「取消」：**一个字节都不写**，下次在图形界面上「开始游戏」时会再问一次。
//
// 无论哪种情形，这里都不修、不写：取包与替换只在 internal/pairfix（pairfix.EnsureMatching），
// 而它只由 server.pairRepair 调用 —— 也就是只有玩家点了「修复」才会发生（业主决策：不许静默自愈）。
func promptPairRepair(root string, log *logbus.Bus, app *appui.App, m *check.PairMismatch, where string) {
	if m == nil {
		return
	}
	if app == nil {
		log.Warn("「服务端程序 ⇄ 启动配置」读不通（%d 个键），而这次没有界面可以提示：不会静默改动任何文件。"+
			"在启动器界面上点「开始游戏」会出现「修复 / 取消」两个按钮，点「修复」即按发布源修好它（换前先备份）。\n%v",
			len(m.Keys), m.Err)
		return
	}
	app.Emit(pairDecisionEvent, pairDecisionPayload(root, m, where))
}

// pairRepairTimeout 是一次"配对修复"的预算（拉清单 + 取回 1~2 个受管包）。
//
// 与 internal/prebuilt 的 resourcesTimeout 同量级：离线 / 源不可用时绝不能把「开始游戏」
// 挂在这儿 —— 到点即"修不好"，报错里会说清是超时，玩家可以重试或换网络。
const pairRepairTimeout = 3 * time.Minute

// pairRepairGate 是"配对修复之前的调度闸门"（main.go 里赋值，与 guardIdle 同一手法）。
//
// 两条硬约束（业主 2026-10-06 追加口径的必然推论）：
//   - 会话正在跑（运行中/启动中/停止中）**不修**：Windows 不允许覆盖正在运行的程序，
//     硬换只会留下半更新状态；
//   - 阶段②（编译 + 发布 + 切换 server_binary）正在跑**不修**：它也在写 bin/*.exe，
//     两处同时写同一批文件必然互相踩。
//
// 默认实现放行：server.pairRepair 那条路在起会话之前调用（进程里还没有会话）；
// 其余调用点若将来出现，都必须显式传自己的闸门。
var pairRepairGate = func() error { return nil }

// repairMismatchedPair 是「服务端程序 ⇄ 启动配置」**配对修复**在 cmd/launcher 侧的接线点。
//
// 2026-10-06 业主两条硬要求（原话）：「我的要求是不要python，然后其他玩家更新启动器后可以正常使用」。
// 现场（业主日志 01:54 / 02:02）是：程序不认识 configs/pvf-default.json 里的键，会话编排程序
// 直接 exit status 1，玩家只看到一句「启动失败」；而"只拒绝 + 给处置"对普通玩家等于**不能用**
// —— 他没有服务端源码、不该手改 JSON。所以修复这件事必须由启动器自己做：守卫证明这一对读不通时，
// 按**发布源**把错的那一半（配置 / 程序）取回同一版，换前备份、换完复核（见 internal/pairfix）。
//
// **调用点只有一处**（2026-10-06 业主决策之后，这是刻意的）：
//
//	server.pairRepair（main.go，界面上的「修复」按钮）—— gate=pairRepairGate。
//
// 曾经另外三处调用点（game.start 的启动前守卫、cli.go 的启动前守卫、两条更新/编译收尾）已经全部
// 改成"只提示、不修"：业主 2026-10-06 原话「不需要（打开启动器时静默自愈），只需要在有问题的时候
// 提示玩家，然后给出修复或取消按钮即可」。所以这个函数现在**只有玩家点了「修复」才会被调用**
// —— 没有任何"顺手修一下"的调用者，也就没有静默改动玩家文件的可能。
//
// 非模态（业主 2026-10-06：「不要弹窗占着，大家可以一边玩一边下」）：进度走日志面板与按钮旁那句
// 既有提示（prebuilt.progress），**不弹**整屏准备遮罩（setup.begin / setup.step / emitSetupStep），
// 也**不碰** prebuilt.DefaultStatus 那个会把「开始游戏」置灰的忙标志 —— 这次修复是"让这次启动能
// 成功"的一部分，把它算成"没准备好"只会让玩家看到按钮灰着却不知道为什么。
// 也**不碰**编译那套事件（buildenv.progress / server.rebuild.*）：那些的措辞是"后台准备编译环境"
// /"强制编译完成"，用在这里就是骗玩家（这次根本没编译）。
//
// 返回 nil = 这一对现在读得通（可以继续启动）；非 nil = 修不好，调用方必须把这段文案大声展示出来
// （里面写清了换了哪些文件、备份在哪、下一步做什么）。
func repairMismatchedPair(ctx context.Context, root string, log *logbus.Bus, app *appui.App, gate func() error) error {
	if root == "" {
		return nil
	}
	m := check.PairCheck(root)
	if m == nil {
		// 一致 / 无法判定 ⇒ 零网络、零写入（调用方可能只是"顺手复核"）。
		return nil
	}
	ctx, cancel := context.WithTimeout(ctx, pairRepairTimeout)
	defer cancel()
	// 非模态的两条出口：按钮旁那句提示（既有事件）+ 日志面板（internal/resources 逐文件写）。
	hint := func(detail string) {
		if app != nil {
			app.Emit("prebuilt.progress", map[string]any{"detail": detail})
		}
	}
	progress := func(name string, done, total int64) {
		if total > 0 {
			hint(fmt.Sprintf("正在按发布源修复启动配对（%s：%d%%）…", name, done*100/total))
		}
	}
	return pairfix.EnsureMatching(ctx, pairfix.Options{
		Root: root, Log: log, Mismatch: m,
		Gate: gate, Step: hint, Progress: progress,
	})
}

// prepareCompileEnv 是「强制编译服务端」的**阶段①**：只把编译环境备齐（go / gopath-mod /
// server-src：优先用整合包里随包的包文件就地解压，真缺的才按发布清单取回），
// **不编译、不发布、不动 server_binary**。
//
// 为什么单独一段（业主 2026-10-06：「下载改为后台下载，不要弹窗占着，大家可以一边玩一边下」）：
// 这一步只写 tools/ 与 server/work/dfo-lan/（源码），与正在跑的会话互不干扰，所以它可以
// 在后台与游戏并行；而"编译 + 切换"不行（见 forceCompileServer）。
//
// 调用方负责调度（单飞、以及做完之后排队还是立刻编译）：见 main.go 的 server.rebuild 与
// internal/buildqueue 的 DecideAfterFetch。
func prepareCompileEnv(root string, log *logbus.Bus, app *appui.App) error {
	if root == "" {
		return fmt.Errorf("没有找到整合包根目录（需要包含 server 与 tools 文件夹），无法准备编译环境")
	}
	// 预算与从前的"取环境 + 编译"里那一段相同：慢网 + 机械盘要有余量（见 buildenv.EnsureTimeout）。
	ctx, cancel := context.WithTimeout(context.Background(), buildenv.EnsureTimeout)
	defer cancel()
	// 非模态进度：日志面板（按包给 MB 与百分比）+ 界面底部状态条。
	if _, _, err := buildenv.Ensure(ctx, root, log, compileEnvProgress(app, log)); err != nil {
		return fmt.Errorf("编译环境没备齐：%w", err)
	}
	return nil
}

// forceCompileServer 是「编译服务端」按钮的**强制编译**入口（业主 2026-10-06 原话：
// 「我需要的是一个一个强制编译按钮」），现在只负责**阶段②**：编译 + 发布 + 切换 server_binary。
//
// 与 ensureServerProgram 的分工（两条语义不同的路，刻意不合并成一个决策）：
//   - ensureServerProgram 是"源码同步之后把程序弄到位"的**自动**决策：先问编译环境能不能物化，
//     不能就按发布清单取预编译程序 —— 普通玩家的更新/开始游戏那条路，行为与从前一字不差；
//   - 本函数**不问那个判据**、也不回落预编译：玩家点了「编译服务端」就是要编译。编译环境由
//     阶段①（prepareCompileEnv）负责，这里只做编译；真到这一步环境还没齐（理论上不会：
//     排队/编译的前提就是阶段①成功），compileServerFromSource 里那次 Ensure 会补上。
//
// 2026-10-06 现场（业主日志 00:13）：这个按钮点下去什么都没有 —— 判据判否 → 落到
// ensurePrebuiltServer → 受管资源的版本 ID 闸门又判"未变" → 零网络零写入，静默无操作。
// 强制编译这条路不可能再出现这种"点一下什么都没发生"：要么编出程序并切过去，要么大声失败。
//
// 会话必须空闲（这是阶段②的硬约束）：调用方要么已经确认空闲（DecideAfterFetch 的 NextNow、
// 停止钩子、启动前检查），要么会把它排队 —— 本函数自己不再拦（拦在调度那一层，见
// internal/buildqueue），因为"运行中"的正确处置是**排队**而不是报错（业主 2026-10-06：
// 「将在停止后自动开始编译」，不许静默丢掉这次请求）。
//
// 返回 (ok, err)：ok = 这一次真的编出了新程序并把 server_binary 切过去了。失败时盘上原来那份
// 程序原样可用（绝不半切换）：编译失败不发布产物，发布前旧程序也会先备份成 *.previous-<时间戳>。
func forceCompileServer(root string, log *logbus.Bus, app *appui.App, trigger string) (bool, error) {
	if root == "" {
		return false, fmt.Errorf("没有找到整合包根目录（需要包含 server 与 tools 文件夹），无法编译服务端")
	}
	log.Info("强制编译服务端：不做「能编就编、不能编就取」的自我评估，直接按源码编译（编译环境优先用整合包内随包的包文件，零下载）")
	// 阶段②的进度走**非模态**出口：界面底部状态条（跨页面可见）+ 日志面板。
	// 刻意不用 setup.step/setupMask —— 那是"打开启动器时准备环境"的整屏遮罩，
	// 玩家点了编译按钮时不该被它挡住（业主 2026-10-06：「不要弹窗占着」）。
	if app != nil {
		app.Emit("server.rebuild.phase", map[string]any{
			"phase": "build", "trigger": trigger,
			"detail": "正在编译本地服务端为 exe（首次可能几分钟，可继续停留在界面里）…",
		})
	}
	if _, err := compileServerFromSource(root, log, app, "强制编译", true); err != nil {
		return false, err
	}
	return true, nil
}

// runQueuedCompile 执行"排队中的编译"：会话空闲之后（停止钩子或启动前检查）的唯一执行体。
//
// 业主 2026-10-06 追加口径：「…仍必须在环境空闲时可以在启动前检查是否存在候选，**或者停止游戏
// 监听到之后进行**」。两个触发点共用这一份实现，日志里点名是谁触发的（trigger）：
//
//	triggerStop  —— 会话停止（手动「停止游戏」或「退出游戏后自动停服」）之后的收口；
//	triggerStart —— 启动会话之前发现还有排队的编译。
//
// 没有排队时什么都不做（返回 false）—— 停止是高频动作，不能每次都在日志里写一行。
func runQueuedCompile(root string, log *logbus.Bus, app *appui.App, q *buildqueue.Queue, trigger string) bool {
	if q == nil || !q.TakePending() {
		return false
	}
	label := "停止后自动编译"
	if trigger == triggerStart {
		label = "启动前完成排队的编译"
	}
	log.Info("%s：编译环境已备齐（阶段①已完成），开始编译服务端并切换 server_binary（不会重复下载）", label)
	go func() {
		defer q.End()
		ok, err := forceCompileServer(root, log, app, trigger)
		reportRebuildDone(app, log, root, ok, err)
	}()
	return true
}

// beforeSessionStart 是"启动会话之前"的那一步（业主 2026-10-06 追加口径，次要触发点）。
//
// 三件事，顺序与理由都在这里钉住：
//
//  1. 阶段②**正在跑**（编译 + 发布 + 切换中）⇒ **不启动**，把原因如实说清楚。
//     这不是拦玩家玩：编译是他自己刚点的，而且"编译/切换"与"会话运行"这两件事在 Windows 上
//     天然互斥（不能覆盖运行中的 exe）。让他晚几秒点，比让这次会话跑在一个半更新的
//     程序/源码组合上强。
//  2. 有**排队的编译**（环境已备齐，只是当时会话在跑）⇒ 立刻在后台把它跑起来，本次启动不继续，
//     并说明"编完再点即可"。为什么不在 RPC 里等它编完：这个处理函数跑在 WebView2 的 UI 线程上
//     （见 appui.bindRPC），等一次几分钟的编译会把窗口冻住 —— 那正是业主这次要消除的东西。
//  3. 盘上有"已经编好、却还没启用"的**候选程序**（上一次编译发布了候选却没切成 server_binary，
//     或阶段②被打断）⇒ 先发布并切过去，让本次会话用上最新构建。
//
// 重要边界（业主硬性要求）：这一步**只做本地动作**。编译环境没物化时它一个字都不做
// （不下载、不编译）—— 「开始游戏」绝不会被它拖住或挡住；守卫测试钉住这条路不编译。
//
// 返回非 nil = 这次不能启动（error 文案可直接展示给玩家）。
func beforeSessionStart(root string, log *logbus.Bus, app *appui.App, q *buildqueue.Queue) error {
	if root == "" {
		return nil
	}
	if q != nil && q.Stage() == buildqueue.StageBuild {
		return fmt.Errorf("服务端正在编译（编译环境已备齐，不会重复下载）：编完再点「开始游戏」，本次点击不会打断它")
	}
	if runQueuedCompile(root, log, app, q, triggerStart) {
		return fmt.Errorf("发现一次排队的服务端编译（编译环境已备齐）：已开始编译，编完再点「开始游戏」即可")
	}
	// 候选程序的启用（纯粹的文件发布 + 配置切换，毫秒级，不是编译）。
	activateBuiltCandidate(root, log, app)
	return nil
}

// activateBuiltCandidate 在会话启动**之前**把"已经编好、却还没启用"的候选程序发布并切过去。
//
// 复用的是既有的候选/发布约定（serverbuild.CandidatePath / PublishPVFDefault / PVFDefaultRel），
// 不新造一套"候选"的概念：编译这条路本来就先产出候选版 bin/wireprobe-handoff-source.exe，
// 再显式发布成 PVF 直读默认程序 bin/wireprobe-pvf.exe，最后把 server_binary 切过去
// （见 buildenv.Build 与 compileServerFromSource）。中间任何一步没做完/被打断（关掉启动器、
// 编译发布后切换前崩掉），盘上就会留下一份"比正在用的程序新的候选"。
//
// 判据：候选比当前正在用的程序**新**（mtime），而且内容确实不一样。这样：
//   - 正常完成的编译（候选已被发布成当前程序，内容一致）→ 什么都不做；
//   - 更新通道刚换上来的新版预编译程序（比旧候选新）→ 什么都不做，绝不拿旧候选顶掉新版；
//   - 阶段②被打断（候选比当前程序新、内容也不同）→ 发布并切过去。
//
// 为什么还要比内容：从没改过的源码重编出来的 exe 是逐字节相同的，而复制/解压的顺序会让
// mtime 看起来"候选更新" —— 只看时间就会在启动时白发布一次、还弹一句"已启用候选"的提示。
//
// 绝不半切换：发布失败（例如当前程序被占用）只记一条警告，本次仍用盘上原来那份程序启动。
func activateBuiltCandidate(root string, log *logbus.Bus, app *appui.App) bool {
	cand := serverbuild.CandidatePath(root)
	cst, err := os.Stat(cand)
	if err != nil || cst.IsDir() || cst.Size() == 0 {
		return false
	}
	active := serverbuild.PVFDefaultPath(root)
	if ast, aerr := os.Stat(active); aerr == nil && !ast.IsDir() {
		if !cst.ModTime().After(ast.ModTime()) {
			return false
		}
		if ast.Size() == cst.Size() {
			// 同样大小再比一次内容：一致就不是"没启用的新构建"，无视之。
			candSum, cerr1 := update.FileSHA256(cand)
			activeSum, cerr2 := update.FileSHA256(active)
			if cerr1 == nil && cerr2 == nil && strings.EqualFold(candSum, activeSum) {
				return false
			}
		}
	}
	log.Info("启动前应用已编好的候选：%s 比当前程序新，发布并启用它（上一次编译没有启用，或启用被打断）",
		filepath.Base(cand))
	if err := serverbuild.PublishPVFDefault(root, log); err != nil {
		log.Warn("启动前发布候选程序失败（本次仍用盘上原来那份程序启动）：%v", err)
		return false
	}
	fix, err := config.SetServerBinary(root, serverbuild.PVFDefaultRel)
	if err != nil {
		log.Warn("启动前把 server_binary 切到候选产物失败（本次仍按原来的程序启动）：%v", err)
		return false
	}
	if fix != nil {
		log.OK("已把服务端程序切到启动前发布的候选产物：%s（原：%s）", fix.New, fix.Old)
	}
	if app != nil {
		app.Emit("server.rebuild.phase", map[string]any{
			"phase":  "activated",
			"detail": "已启用本机编译好的服务端候选程序（" + filepath.Base(cand) + "）",
		})
	}
	return true
}

// reportRebuildDone 把一次"强制编译"的结论推给界面与日志（三个触发点共用同一套措辞）。
//
// 失败必须大声（业主口径不变）：日志一行 error，界面 toast 一行（含原因首行）。
func reportRebuildDone(app *appui.App, log *logbus.Bus, root string, ok bool, err error) {
	if err != nil {
		log.Error("强制编译服务端失败：%v", err)
		if app != nil {
			app.Emit("server.rebuild.done", map[string]any{"ok": false, "error": err.Error()})
		}
		return
	}
	if app != nil {
		app.Emit("server.rebuild.done", map[string]any{
			"ok": ok, "binary": serverbuild.ServerProgramPath(root)})
	}
}

// compileServerFromSource 是"备齐编译环境 → 按源码编译 → 把 server_binary 切到刚编出来的程序"
// 这一整套动作的**唯一实现**，被两条路共用：ensureServerProgram 的编译分支（判据说"能物化"时）
// 与 forceCompileServer（强制编译，判据一个字都不问）。
//
// label 只影响给玩家看的动作名（"按源码编译" / "强制编译"），不改变任何行为；这样两条路的日志
// 与报错都还是既有那份措辞（"按源码编译服务端失败（编译环境没备齐）：…"）。
//
// background 决定进度走哪个出口（业主 2026-10-06）：
//
//	false（更新页那条自动路径）—— 沿用既有的整屏准备遮罩（setup.step + tools.progress）：
//	  玩家那时正盯着更新页，遮罩是"这次更新的一部分"；
//	true（「强制编译服务端」按钮 / 停止后自动编译 / 启动前检查）—— **非模态**：
//	  进度走日志面板与界面底部状态条，绝不弹遮罩（业主原话：「不要弹窗占着」）。
//	  这一路上环境已经由阶段①备齐，本函数里那次 Ensure 通常只是复核（零下载）。
func compileServerFromSource(root string, log *logbus.Bus, app *appui.App, label string, background bool) (buildenv.Result, error) {
	var res buildenv.Result
	// 编译这条路的预算单独算：更新本身（检查 + 打补丁）可能已经用掉一部分时间，那段时间与
	// "编两个程序"无关；共用一个截止时间会让编译被无缘无故掐断。
	ctx, cancel := context.WithTimeout(context.Background(), buildenv.EnsureTimeout+buildenv.BuildTimeout)
	defer cancel()

	// ① 编译环境本身先按需备齐：已解压时零下载；只有随包包文件时就地解压（同样零下载）；
	// 真缺的（例如 server-src）才按发布清单取回 —— 与 --build-server=build 同一份实现。
	if !background {
		// 先铺一句遮罩文案，万一真要取包，下载进度条才有地方显示。
		emitSetupStep(app, "正在检查编译环境（盘上已有的就地解压/使用，真缺的按发布清单取回，随后按源码编译）…")
	}
	if _, _, envErr := buildenv.Ensure(ctx, root, log, compileProgress(app, background)); envErr != nil {
		log.Error("编译环境没有备齐，无法%s服务端：%v", label, envErr)
		if !background {
			hideSetupIfIdle(app)
		}
		return res, fmt.Errorf("%s服务端失败（编译环境没备齐）：%w", label, envErr)
	}

	// ② 编译两个目标：服务端程序（bin/wireprobe-pvf.exe）与会话编排 CLI（bin/dfolauncher.exe）。
	// 编译输出逐行进日志面板（[go] 开头），所以这里不必自己攒输出；失败原因也都在那里。
	if !background {
		emitSetupStep(app, "正在"+label+"本地服务端为 exe（服务端程序 + 编排 CLI，首次可能几分钟，请勿关闭启动器）…")
		if app != nil {
			app.Emit("tools.stage", map[string]any{"stage": "build"})
		}
	}
	log.Info("正在%s本地服务端为 exe（源码 → %s 与 bin/dfolauncher.exe）…",
		label, filepath.ToSlash(serverbuild.PVFDefaultRel))
	res, buildErr := buildenv.Build(ctx, root, log)
	if buildErr != nil {
		// 关键：失败时一个字节都不切换。盘上原来那份程序仍然是启动链会用的那份。
		log.Error("%s本地服务端失败（盘上原有程序保持不变，仍可启动）：%v", label, buildErr)
		// 同步链已经把"两边都改"的冲突文件自动对齐上游（见 localguard.go / update-preserved.json
		// 的 aligned 段），但仍可能因保留的本地改动与上游不兼容、或盘上源码本身缺依赖而失败。
		// 给玩家一条明确的出路，而不是只甩一句"编译失败"。
		log.Warn("若刚同步过服务端源码且仍有编译错误：可设置环境变量 DFO_UPDATE_FORCE=1 后再同步一次，强制把全部本地改动对齐上游后重编（本地改动会被覆盖，逐文件备份仍保留）")
		if !background {
			hideSetupIfIdle(app)
		}
		return res, buildErr
	}
	if !background {
		hideSetupIfIdle(app)
	}

	// ③ 指向刚编出来的程序：PVF 直读默认档就是 buildenv.Build 发布的那一个。
	if fix, fixErr := config.SetServerBinary(root, serverbuild.PVFDefaultRel); fixErr != nil {
		log.Warn("编译已完成，但把 server_binary 切到新程序失败（下次启动会按默认档取用）：%v", fixErr)
	} else if fix != nil {
		log.OK("已把服务端程序切到本次编译的产物：%s（原：%s）", fix.New, fix.Old)
	}

	// ④ 编出来了 ≠ 这一对能跑（2026-10-06 02:02 现场）：业主点了「强制编译服务端」，编译成功、
	// 程序也切过去了，紧接着「开始游戏」仍然报「Unknown profile key or invalid value:
	// DFO_ATTUNEMENT_QUANTITY_MULTIPLIER」—— 因为那份 configs 比程序**和源码**都新，重编修不好它。
	// 所以这条收尾**必须**复核"新程序能不能读当前配置"，并且：
	//   - 读得通 ⇒ 照旧打印"已启用本地服务端"的成功结论；
	//   - 读不通 ⇒ **不再自动换文件**（业主 2026-10-06 决策：不许静默自愈），而是把同一条
	//     「修复 / 取消」推给玩家（对话框出现在编译结束的这一刻，业主认可），并在日志里留下
	//     "下次「开始游戏」会再问一次"的警告。这次编译本身是成功的（它确实编出来了、也切过去了），
	//     所以不把它报成"编译失败"——那才是骗玩家（他重编一次也修不好这种情况）。
	if m := verifyProgramPair(root); m != nil {
		promptPairRepair(root, log, app, m, "compile")
		log.Warn("%s已完成并已切换 server_binary，但新编出的程序仍不认识当前启动配置（%d 个键）："+
			"已经把「修复 / 取消」交给玩家；不修复的话，下次「开始游戏」会先问一次（本次没有替换任何文件）",
			label, len(m.Keys))
	}
	log.OK("已%s并启用本地服务端：%s（%.1f MB）；编排 CLI %s（%.1f MB）",
		label, res.ServerExe, float64(res.ServerBytes)/(1024*1024),
		res.CLIExe, float64(res.CLIBytes)/(1024*1024))
	return res, nil
}

// compileProgress 是编译路径里"取编译环境"那一段的进度出口，按调用场景分流：
//
//	background=false → tools.progress（既有的整屏准备遮罩，与补齐预编译程序同一套事件，行为不变）；
//	background=true  → buildenv.progress（**非模态**：界面底部状态条；日志面板另有逐包行）。
//
// 为什么要分开：tools.progress 的界面出口是遮罩里的进度条（#setupProgress），
// 不弹遮罩它就等于没有出口 —— 后台下载必须换一条不占界面的通道（业主 2026-10-06）。
func compileProgress(app *appui.App, background bool) func(name string, done, total int64) {
	if background {
		return compileEnvProgress(app, nil)
	}
	return func(name string, done, total int64) {
		if app == nil {
			return
		}
		app.Emit("tools.progress", map[string]any{"name": name, "done": done, "total": total})
	}
}

// compileEnvProgress 是"后台准备编译环境"的进度出口（业主 2026-10-06：「不要弹窗占着」）。
//
// 两个界面全都不用模态：
//   - 事件 buildenv.progress（按包名 + 整包字节口径的 done/total）→ 界面底部状态条：非模态、
//     跨页面可见（玩家切到哪一页都看得到"还在后台下、可以照常玩"）；
//   - 日志面板逐包一行（限流：每推进 8 MB 一行，100% 必写一行），给的是 MB 与百分比 ——
//     与"补齐预编译程序"那条路的日志口径一致，排查时能看出卡在哪个包。
//
// 传 nil 的 log 表示只要事件（compileProgress 走这条）。
func compileEnvProgress(app *appui.App, log *logbus.Bus) func(name string, done, total int64) {
	var mu sync.Mutex
	last := map[string]int64{}
	return func(name string, done, total int64) {
		if app != nil {
			app.Emit("buildenv.progress", map[string]any{"name": name, "done": done, "total": total})
		}
		// total<=0 是"解压"这种没有百分比的阶段（toolchain 用 0/0 表示）：toolchain 自己会记
		// "正在补下载 / 已就位"，这里不重复刷屏。
		if log == nil || total <= 0 {
			return
		}
		mu.Lock()
		prev, seen := last[name]
		last[name] = done
		mu.Unlock()
		const stepBytes = 8 << 20
		if seen && done < total && done-prev < stepBytes {
			return
		}
		pct := int(float64(done) / float64(total) * 100)
		if pct > 100 {
			pct = 100
		}
		log.Info("正在下载 %s：%.1f MB / %.1f MB（%d%%；后台进行，可照常开始游戏）",
			name, float64(done)/(1024*1024), float64(total)/(1024*1024), pct)
	}
}
