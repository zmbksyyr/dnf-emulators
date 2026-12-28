// Package portguard 做「启动前的端口 / 进程校验」，以及「清掉挡住环境的残留」。
//
// 起因（2026-10-05 现场）：点「停止游戏」后收尾报
//
//	[停止] PostgreSQL (25438): ACTIVE (warning)
//	[停止] Notice: some ports are still active.
//	自动停止未完全成功：以下端口仍被占用：25438（可能有残留进程，可在任务管理器结束）
//
// 玩家每次停止/重进都会看到它 —— 只是"报出来"，没有任何可点的收尾动作，只能自己去
// 任务管理器猜该结束哪个进程。
//
// 业主 2026-10-05 决策「彻底移除 pgsql 支持」之后，存储端口（旧 PostgreSQL 的 25438）
// 不再属于本项目的校验范围：唯一的端口是游戏网关 7001，本包因此只探它一个。
//
// 本包的定位：
//   - Check  ：只读。把"哪个端口被谁占着、盘上还有哪些我们自己的残留进程"说清楚 ——
//              只探测端口 + 读一次进程快照，不动任何进程；
//   - Kill   ：动手。只结束**挡住端口的那个进程**与**我们自己镜像名的残留**，
//              结束完复测端口，如实报"哪些清了、哪些还在"。
//
// 刻意**不**做"看见端口被占就强杀"：占用者可能是玩家自己的工具，
// 所以谁来杀、杀不杀由界面上的一次显式确认决定（见 cmd/launcher 的 game.forceClean 与界面弹窗）。
//
// 唯一的例外是**启动路径**上的 AutoCleanOwn（2026-10-05 业主授权）：挡路的占用者能证明是
// 本项目自己的**残留**时，启动前校验直接清掉它再复测，不再要玩家点一次「强制清理并继续」。
// 判据仍然是本包既有的分类，一字未松：出现任何一个外人 / 探测不到进程名的占用者，
// AutoCleanOwn 立刻收手，交回界面的确认流程。
package portguard

import (
	"fmt"
	"path/filepath"
	"sort"
	"strings"

	"dfolauncher/internal/ports"
	"dfolauncher/internal/proc"

	"golang.org/x/sys/windows"
)

// GatewayPort 是游戏网关端口（体检、启动、收尾三处都按它判）。
//
// 刻意在这里声明而不是 import check：check 反过来 import run，而 run 又要用本包
// 做"停止后仍被占用"的报告（见 Session.PortBlocked），一旦本包 import check 就成环。
const GatewayPort = 7001

// BlockKind 是"占着端口的是谁"。
type BlockKind string

const (
	// KindFree：端口空闲 —— 正常状态，不是阻碍项。
	KindFree BlockKind = "free"
	// KindOwnServer：我们自己的服务端程序 / probe（孤儿进程，十有八九是上次没停干净的）。
	KindOwnServer BlockKind = "own-server"
	// KindOwnOrchestrator：会话编排 CLI（自己人）。
	KindOwnOrchestrator BlockKind = "own-orchestrator"
	// KindOwnClient：游戏客户端（自己人；「仅启动服务端」档下玩家自己开的也长这样）。
	KindOwnClient BlockKind = "own-client"
	// KindUnknown：不认识的进程。**不动它**，只如实报出来让玩家自己判断。
	KindUnknown BlockKind = "unknown"
)

// Label 返回给玩家看的一行说明（界面直接拼进弹窗正文）。
func (k BlockKind) Label() string {
	switch k {
	case KindFree:
		return "空闲"
	case KindOwnServer:
		return "本项目的服务端残留"
	case KindOwnOrchestrator:
		return "本项目的会话编排残留"
	case KindOwnClient:
		return "游戏客户端"
	case KindUnknown:
		return "其它程序"
	}
	return string(k)
}

// Owner 描述一个端口当前的占用者（没有占用时 PID/Image 为空）。
type Owner struct {
	Port      int       `json:"port"`
	Listening bool      `json:"listening"`
	PID       int       `json:"pid,omitempty"`
	Image     string    `json:"image,omitempty"`
	Kind      BlockKind `json:"kind"`
	PortLabel string    `json:"port_label"`
}

// Ours 报告"这是我们自己人的进程"（服务端 / 编排 / probe / 客户端）。
func (o Owner) Ours() bool {
	switch o.Kind {
	case KindOwnServer, KindOwnOrchestrator, KindOwnClient:
		return true
	}
	return false
}

// ForceKillable 报告"强制清理会动这个进程吗"。
//
// 只清自己人：Kill 的实现里，KindUnknown 一律只报不杀 —— 玩家机器上那个端口
// 也可能是他自己的 PostgreSQL、另一个私服、或某个开发工具。
func (o Owner) ForceKillable() bool { return o.Ours() }

// Report 是一次启动前校验 / 强制清理的完整结论。
type Report struct {
	// Ports 是网关端口的现状（当前只有它一个）。
	Ports []Owner `json:"ports"`
	// Leftovers 是盘上还在跑的"我们自己镜像名"的进程（不一定是端口的占用者，但同样挡启动）。
	Leftovers []Leftover `json:"leftovers"`
	// Blocked 是"挡住启动"的端口名（中文，直接进文案）。
	Blocked []string `json:"blocked"`
	// BlockedInfo 与 Blocked 一一对应的占用者。
	BlockedInfo []Owner `json:"blocked_info"`
	// Killable 是强制清理**会**结束的 PID（去重、已排序）。
	Killable []int `json:"killable"`
	// Protected 是"占着端口但不属于本项目、不会被清理"的进程（PID=0 / 空名表示探测不到）。
	Protected []Owner `json:"protected"`
	// Elevated 报告当前启动器是否管理员（非管理员时结束别人的进程会 Access denied）。
	Elevated bool `json:"elevated"`
	// Killed / Failed 只在 Kill 的结论里有值：清掉了哪些 PID、哪几个没清掉（带原因）。
	Killed []int    `json:"killed,omitempty"`
	Failed []string `json:"failed,omitempty"`
	// Rechecked 报告"这是清理之后复测的结论"（界面对它不再弹第二次确认）。
	Rechecked bool `json:"rechecked,omitempty"`
	// Summary 一句话结论（界面的 toast 与日志都用它）。
	Summary string `json:"summary"`
}

// BlockedNow 报告"现在还能不能启动"（有端口被占就不能）。
func (r Report) BlockedNow() bool { return len(r.Blocked) > 0 }

// Check 做一次只读的启动前校验。root 为空时只探默认端口（界面加载时可能还没定包根）。
func Check(root string) Report {
	return checkWith(root, probeHook)
}

// probeHook 是探测的注入点（单测用替身，避免依赖真实端口占用）。
var probeHook = func(list ...int) map[int]ports.Status { return ports.ProbeAll(list...) }

// elevatedHook 是"是否管理员"的注入点（同样为了可测）。
var elevatedHook = func() bool { return windows.GetCurrentProcessToken().IsElevated() }

// findByNameHook 是"按镜像名找进程"的注入点（默认走真实的进程快照）。
var findByNameHook = func(name string) []int { return proc.FindByName(name) }

// killTreeHook / killByNameHook 是"结束进程"的注入点：单测用它证明"只清自己人"，
// 绝不在测试里真的去杀进程。
var (
	killTreeHook   = func(pid int) error { return proc.KillTree(pid) }
	killByNameHook = func(names ...string) []string { return proc.KillByNames(names...) }
)

func checkWith(root string, probe func(...int) map[int]ports.Status) Report {
	// 唯一要探的端口是游戏网关。存储端口（旧 PostgreSQL 的 25438）随 PG 支持一起下线：
	// 内置 SQLite 没有进程、也就没有端口可占。
	//
	// root 仍留在签名里：调用方按包根调用（Check / Kill），而"要不要按包根分档"这件
	// 事已经没有第二档了。
	_ = root
	list := []int{GatewayPort}
	sts := probe(list...)

	rep := Report{Ports: make([]Owner, 0, len(list)), Elevated: elevatedHook()}
	for _, p := range list {
		o := ownerOf(p, sts[p])
		rep.Ports = append(rep.Ports, o)
	}

	// 网关端口被占 = 一定起不来（老网关会立刻退出，报"gateway 未在 90 秒内就绪"）。
	for _, o := range rep.Ports {
		if !o.Listening {
			continue
		}
		if o.Port == GatewayPort {
			rep.Blocked = append(rep.Blocked, fmt.Sprintf("%s（%d）", o.PortLabel, o.Port))
			rep.BlockedInfo = append(rep.BlockedInfo, o)
		}
	}

	rep.Leftovers = leftoverProcesses()
	for _, o := range rep.Ports {
		if o.Listening && !o.Ours() {
			rep.Protected = append(rep.Protected, o)
		}
	}
	rep.Killable = killablePIDs(rep)

	rep.Summary = summarize(rep)
	return rep
}

// ownerOf 把一个端口的探测结果收敛成 Owner（含"是谁"的判定）。
func ownerOf(port int, st ports.Status) Owner {
	o := Owner{Port: port, PortLabel: portLabel(port), Listening: st.Listening}
	if !st.Listening {
		o.Kind = KindFree
		return o
	}
	o.PID = st.PID
	o.Image = st.Process
	name := strings.ToLower(strings.TrimSpace(st.Process))
	switch {
	case name == "":
		// 探测不到占用者：可能是权限不足，也可能是刚退出。
		// 不能当"自己人"处理 —— 那会让"强制清理"去杀一个未知 PID。
		o.Kind = KindUnknown
	case isOrchestratorName(name):
		o.Kind = KindOwnOrchestrator
	case isServerName(name):
		o.Kind = KindOwnServer
	case isClientName(name):
		o.Kind = KindOwnClient
	default:
		o.Kind = KindUnknown
	}
	return o
}

func isOrchestratorName(name string) bool {
	return strings.HasPrefix(name, "dfolauncher")
}

func isServerName(name string) bool {
	if strings.HasPrefix(name, "wireprobe") || strings.HasPrefix(name, "probe") {
		return true
	}
	for _, n := range serverImageNames {
		if strings.HasPrefix(name, n) {
			return true
		}
	}
	return false
}

func isClientName(name string) bool { return strings.HasPrefix(name, "dfo") }

// portLabel 返回端口的显示名。只有游戏网关端口会进本包的探测列表。
func portLabel(port int) string {
	if port == GatewayPort {
		return "游戏网关端口"
	}
	return "端口"
}

// serverImageNames 是"我们自己的服务端/探针"镜像名前缀（与 internal/run 同一口径：
// 那边的 serverImageNames 是停服时要清的名字，这里只用来判"这个端口占用者是不是自己人"）。
var serverImageNames = []string{
	"wireprobe",
	"probe",
}

// Leftover 是一个"还在跑的自己人进程"。
type Leftover struct {
	PID   int    `json:"pid"`
	Image string `json:"image"`
	Kind  string `json:"kind"`
}

// leftoverProcesses 找出还在跑的服务端 / 编排 / 探针进程（不按端口，按镜像名）。
//
// 为什么端口探测不够：残留进程可能已经退出了监听、或还没绑上端口（例如卡在加载 PVF 的
// 那 40 秒里），但它照样会占着载荷与文件锁，下一次启动照样是"网关写出 ready.json 之前就退出"。
func leftoverProcesses() []Leftover {
	names := []string{
		"wireprobe.exe", "wireprobe-pvf.exe", "wireprobe-dungeon39.exe",
		"wireprobe-handoff-source.exe", "wireprobe-channel-identity-candidate.exe",
		"dfolauncher.exe", "probe.exe", "probe-rebuilt.exe",
	}
	out := []Leftover{}
	seen := map[int]bool{}
	for _, n := range names {
		for _, pid := range findByNameHook(n) {
			if seen[pid] || pid <= 0 {
				continue
			}
			seen[pid] = true
			kind := "server"
			switch {
			case isOrchestratorName(strings.ToLower(n)):
				kind = "orchestrator"
			case strings.HasPrefix(n, "probe"):
				kind = "probe"
			}
			out = append(out, Leftover{PID: pid, Image: n, Kind: kind})
		}
	}
	sort.Slice(out, func(i, j int) bool { return out[i].Image < out[j].Image })
	return out
}

// killablePIDs 汇总"强制清理会结束的 PID"：挡住端口的自己人 + 所有自己人的残留。
//
// 去重 + 排序，且**绝不**包含 KindUnknown / 探测不到占用者的端口。
func killablePIDs(rep Report) []int {
	set := map[int]bool{}
	for _, o := range rep.Ports {
		if o.Listening && o.ForceKillable() && o.PID > 0 {
			set[o.PID] = true
		}
	}
	for _, l := range rep.Leftovers {
		if l.PID > 0 {
			set[l.PID] = true
		}
	}
	pids := make([]int, 0, len(set))
	for pid := range set {
		pids = append(pids, pid)
	}
	sort.Ints(pids)
	return pids
}

// summarize 生成一句话结论（界面 toast / 日志面板都用它）。
func summarize(rep Report) string {
	if rep.BlockedNow() {
		detail := describeOwners(rep.BlockedInfo)
		more := ""
		if len(rep.Protected) > 0 {
			more = "；另有不属于本项目、不会被自动清理的占用：" + describeOwners(rep.Protected)
		}
		return fmt.Sprintf("端口被占用：%s（%s）%s（残留 %d 个进程）",
			strings.Join(rep.Blocked, "、"), detail, more, len(rep.Leftovers))
	}
	// 没挡住启动、但有别的占用者（例如网关端口上挂着别的程序）也要如实报出来。
	if len(rep.Protected) > 0 {
		return "不会挡住启动、但端口上还有别的程序：" + describeOwners(rep.Protected) +
			fmt.Sprintf("（本项目残留 %d 个进程）", len(rep.Leftovers))
	}
	if len(rep.Leftovers) > 0 {
		return fmt.Sprintf("端口空闲，但还有 %d 个残留进程在跑：%s", len(rep.Leftovers), describeLeftovers(rep.Leftovers))
	}
	return "端口空闲、没有残留进程"
}

// describeOwners 把占用者拼成"名称(PID, 谁)"的形式。
func describeOwners(list []Owner) string {
	parts := make([]string, 0, len(list))
	for _, o := range list {
		who := o.Image
		if who == "" {
			who = "占用进程未知（可能权限不足）"
		}
		parts = append(parts, fmt.Sprintf("%s（%s · PID %d · %s）", o.PortLabel, who, o.PID, o.Kind.Label()))
	}
	return strings.Join(parts, "；")
}

func describeLeftovers(list []Leftover) string {
	parts := make([]string, 0, len(list))
	for _, l := range list {
		parts = append(parts, fmt.Sprintf("%s（PID %d）", l.Image, l.PID))
	}
	return strings.Join(parts, "、")
}

// Kill 结束"挡住环境的自己人"：挡住端口的占用者 + 自己人的残留进程，
// 然后复测端口，返回新的结论（ForceCleaned / Failed 都是如实报告，不抛错）。
//
// 为什么不抛错：清理是"尽力而为"的最后手段。清不掉也要让界面能继续说清
// "还剩谁占着"，而不是给玩家一句 error 就结束。
func Kill(root string) Report {
	before := Check(root)

	killed := []int{}
	failed := []string{}
	for _, pid := range before.Killable {
		if err := killTreeHook(pid); err != nil {
			failed = append(failed, fmt.Sprintf("PID %d（%v）", pid, err))
			continue
		}
		killed = append(killed, pid)
	}
	// 端口占用者是别的镜像名（例如某次编译产物改了名）时的兜底：
	// 只按"自己人的镜像名"强杀，绝不按端口 PID 盲杀未知进程。
	killByNameHook("wireprobe.exe", "wireprobe-pvf.exe", "wireprobe-dungeon39.exe",
		"wireprobe-handoff-source.exe", "dfolauncher.exe", "probe.exe", "probe-rebuilt.exe")

	after := Check(root)
	after.Killed = killed
	after.Failed = failed
	after.Rechecked = true
	if len(killed) == 0 && len(failed) == 0 {
		after.Summary = "没有需要清理的残留进程；" + after.Summary
	} else {
		after.Summary = fmt.Sprintf("已结束 %d 个残留进程%s；%s", len(killed),
			func() string {
				if len(failed) == 0 {
					return ""
				}
				return fmt.Sprintf("（%d 个没能结束：%s）", len(failed), strings.Join(failed, "、"))
			}(), after.Summary)
	}
	return after
}

// autoCleanable 报告"启动路径上允许**不经玩家确认**就清掉的占用者"。
//
// 它比 Owner.ForceKillable() 更窄，这是刻意的：
//   - 只认**残留类**的自己人（服务端 / 探针 / 会话编排）—— 这些镜像名是本项目自己的程序名，
//     "名字就是我们的"是判定它属于本项目的全部依据；
//   - KindOwnClient 虽然也被本包认作自己人（玩家自己开客户端时也长这样），但"dfo" 这个前缀
//     在玩家机器上未必只匹配我们的客户端。启动路径是玩家点一下「开始游戏」就自动跑完的，
//     不能凭一个前缀去结束一个正在监听的进程 —— 它仍旧只能走界面上的「强制清理并继续」
//     确认流程（Owner.ForceKillable 依旧为 true，Kill/Killable 口径未变，只是自动档不动它）。
func autoCleanable(o Owner) bool {
	switch o.Kind {
	case KindOwnServer, KindOwnOrchestrator:
		return true
	}
	return false
}

// AutoCleanOwn 在**启动路径**上自动清掉"能证明是本项目自己的"挡路残留，返回清理后复测的结论
// 与"是否真的动过手"（acted=false 表示什么都没做，调用方按原流程处理）。
//
// 为什么允许自动清（2026-10-05 现场日志 21:08:55~21:08:58）：上一轮停止留下的
// wireprobe-listenfix.exe（PID 26048）还占着网关端口，玩家点「开始游戏」被"启动前校验未通过"
// 挡住，必须再点一次「强制清理并继续」才进得去 —— 挡路的明明是我们自己的残留，
// 却让玩家替我们做决定。业主授权：**只在这条路径上**免掉那次确认（v1.6.7 的规则不被推翻，
// 停止页与外人占用者的确认流程原样保留）。
//
// 边界（绝不放松，尤其是"绝不杀外人"这一条）：
//   - 挡路的占用者里只要有一个不是 autoCleanable 的残留（外人、或探测不到进程名、或玩家自己
//     开着的客户端），立刻原样返回、什么都不做 —— 绝不"清一部分再试"，那会让外人的进程
//     和我们的进程在同一轮里被一起结束；
//   - 动手时只结束 portguard 自己算出来的 Killable（本项目的服务端 / 探针 / 编排镜像名残留），
//     不按端口 PID 盲杀任何东西；
//   - 只做**一次** reconcile：清完复测，还挡着就把复测结论如实交回去，绝不反复杀。
func AutoCleanOwn(root string) (Report, bool) {
	before := Check(root)
	if !before.BlockedNow() || len(before.BlockedInfo) == 0 {
		return before, false
	}
	for _, o := range before.BlockedInfo {
		if !autoCleanable(o) {
			return before, false
		}
	}
	if len(before.Killable) == 0 {
		// 挡路的自己人连 PID 都没拿到：没法证明接下来清掉的就是它，交回确认流程。
		return before, false
	}
	// Kill 内部会重新 Check 一次并复测端口，这就是"清完立刻复测"。
	return Kill(root), true
}

// CleanupHint 返回"清不掉时该做什么"的一句指引（界面弹窗与日志共用）。
func CleanupHint(root string, rep Report) string {
	if !rep.BlockedNow() {
		return ""
	}
	hint := "处理：点「强制清理并继续」会结束上面列出的**本项目**残留进程（服务端 / 编排 / 探针）。"
	if len(rep.Protected) > 0 {
		names := []string{}
		for _, o := range rep.Protected {
			if o.Image != "" {
				names = append(names, filepath.Base(o.Image))
			}
		}
		if len(names) > 0 {
			hint += "\n注意：这些不属于本项目，不会被自动结束，需要你自己处理：" + strings.Join(names, "、")
		} else {
			hint += "\n注意：有一个占用者探测不到进程名（多半是权限不足）——请用管理员身份重开启动器，" +
				"或在任务管理器里按 PID 找它。"
		}
	}
	if !rep.Elevated {
		hint += "\n当前启动器不是管理员：结束别的进程可能被拒绝（Access denied）。"
	}
	return hint
}
