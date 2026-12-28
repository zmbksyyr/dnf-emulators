// Package pairfix 实现「服务端程序 ⇄ 启动配置」这一对的**配对修复**（谁点火：见下）。
//
// 2026-10-06 业主两条硬要求（原话）：
//
//	「我的要求是不要python，然后其他玩家更新启动器后可以正常使用」
//
// 现场（业主日志 2026-10-06 01:54 / 02:02）：
//
//	[01:54] [启动] ERROR: profile …\configs\pvf-default.json: Unknown profile key or invalid
//	                 value: DFO_ATTUNEMENT_QUANTITY_MULTIPLIER
//	        启动失败：会话编排异常退出（尚未进入会话）：exit status 1
//	[02:02] 点「强制编译服务端」：编译**成功**、程序也切过去了，紧接着「开始游戏」**仍然**报同一个键
//	        —— 因为那份 configs 比程序**和源码**都新（重编修不好它）。
//
// 守卫（internal/check 的 ProfileMismatch / PairCheck）能**证明**这一对读不通、也能指出方向；
// 但"只拒绝启动 + 给一段处置说明"对普通玩家等于**不能用**：他没有服务端源码、不该手改 JSON、
// 也不该自己去猜该下哪个包。所以这里把处置做成启动器自己会做的一件事 —— 按**发布源**把错的那一半
// （配置 / 程序）取回同一版：先备份，再复核（重新问一次程序本人），复核通过才允许启动。
//
// **谁点火**（2026-10-06 业主决策，原话）：「不需要（打开启动器时静默自愈），只需要在有问题的时候
// 提示玩家，然后给出修复或取消按钮即可」。所以本包**不再被任何"顺手修一下"的路径调用**：
// 界面上弹出「修复 / 取消」之后，只有玩家点了「修复」，cmd/launcher 的 server.pairRepair 才会调到
// 这里的 EnsureMatching。玩家点「取消」= 一个 RPC 都不调 = 本包一行代码都不会跑（零写入）。
// 本包自己也不问"要不要修"（它不知道界面长什么样）：它只负责"被叫到时把这一对修成匹配的一对"。
//
// 边界（一条都不许松，逐条都有测试）：
//
//   - 只在**被证明**不匹配时动手：一致 / 无法判定一律零网络、零写入（check.PairCheck 先短路）；
//   - 只碰受管清单里那两个包（server-bin / server-configs）声明的文件 —— 别的文件逐字节不变，
//     也**不写**受管资源账本（见 resources.RepairFromSource 的理由）；
//   - 换之前先备份：时间戳文件名、永不自动清理，路径进日志与体检行（internal/check 的体检项
//     server.profile 会把它带出来）；
//   - 单飞：另一次修复在跑时直接返回（绝不并发写同一批文件）；
//   - 调用方给的闸门（会话空闲 / 没有正在进行的编译）说不行就不动手，且一个字节都不写；
//   - 修不好就**大声失败**：把守卫那份方向准确的处置原样带出来，绝不假装成功；
//   - 全程没有 Python：判定问程序本人，取包走 internal/resources 既有的发布源链路。
package pairfix

import (
	"context"
	"errors"
	"fmt"
	"path/filepath"
	"strings"
	"sync"

	"dfolauncher/internal/check"
	"dfolauncher/internal/logbus"
	"dfolauncher/internal/resources"
)

// 发布清单 tools/manifest.json 里 packages[].name 的两个受管包名。
//
// 与 internal/prebuilt 的 ServerBinPackage / ConfigsPackage 同值；这里刻意不 import 那个包：
// 它带着整份内置资源树（internal/embedded 的 go:embed），而配对修复只需要两个包名。
const (
	// ServerBinPackage 是预编译服务端程序包（bin/wireprobe-pvf.exe + bin/dfolauncher.exe + 探针）。
	ServerBinPackage = "server-bin"
	// ConfigsPackage 是服务端配置包（server/work/dfo-lan/configs/**）。
	ConfigsPackage = "server-configs"
)

// ErrRepairInFlight 表示另一次配对修复正在跑（单飞：同一批文件不许被两处同时写）。
var ErrRepairInFlight = errors.New("另一次「服务端程序 ⇄ 启动配置」配对修复正在进行中")

// Options 是一次配对修复的输入。
type Options struct {
	// Root 是整合包根。
	Root string
	// Log 是日志总线（可为 nil）。
	Log *logbus.Bus
	// Mismatch 是调用方已经拿到的守卫结论。为 nil 时本函数**自己问一次**（一致就返回 nil）——
	// 两种用法都对，因为 check 的结论按 (程序, 配置) 缓存，同一次点击里不会白问两遍。
	Mismatch *check.PairMismatch
	// Gate 是调用方的调度闸门（会话空闲 / 没有正在进行的编译）。为 nil = 调用方已保证环境空闲
	// （编译收尾、更新收尾都在 guardIdle 之后）。
	Gate func() error
	// Step 是**非模态**的一句进度文案（可为 nil）。调用方接界面底部/按钮旁那句提示。
	Step func(detail string)
	// Progress 是逐包字节进度（**非模态**，可为 nil）。
	Progress func(name string, done, total int64)
}

// EnsureMatching 是配对修复的唯一入口：守卫证明这一对读不通时，按发布源把它修成匹配的一对。
//
// 返回 nil 的两种含义都是"可以继续启动"：
//   - 守卫说一致（或**无法判定**）—— 一步都没做（零网络、零写入）；
//   - 守卫说不匹配，但这一轮按发布源换回来之后**复核通过**。
//
// 返回非 nil 时调用方必须大声失败（把这段文案原样展示给玩家）：盘上没有半写的文件，
// 已经不匹配的事实没有被掩盖，被换掉的文件都有时间戳备份。
func EnsureMatching(ctx context.Context, opt Options) error {
	root := opt.Root
	if root == "" {
		return nil
	}
	m := opt.Mismatch
	if m == nil {
		// 守卫自己会缓存：同一次点击里"启动前守卫"与这里只问程序一次。
		m = check.PairCheck(root)
	}
	if m == nil {
		// 一致 / 无法判定 ⇒ 零网络、零写入（绝不误拦一个本来能启动的组合）。
		return nil
	}

	if opt.Gate != nil {
		if err := opt.Gate(); err != nil {
			return failed(root, fmt.Errorf("%w（本次没有改动任何文件）", err), m, nil)
		}
	}
	if err := beginRepair(); err != nil {
		return failed(root, err, m, nil)
	}
	defer endRepair()

	names := plan(m)
	backups := make([]resources.Backup, 0, 2)
	for round := 0; ; round++ {
		logf(opt.Log, "本机配置与服务端程序不匹配：按发布源修复配对（只取回受管包 %s；换前先备份、换完复核）…",
			strings.Join(names, "、"))
		rep, err := resources.RepairFromSource(ctx, root, root, names, opt.Log,
			resources.Hooks{Step: opt.Step}, opt.Progress)
		backups = append(backups, rep.Backups...)
		if err != nil {
			return failed(root, err, m, backups)
		}

		// 复核必须**重新问过程序本人**：修复刚换完文件，结论缓存的键（mtime/size）不能当依据。
		check.ForgetProfileVerdict(root)
		if next := check.PairCheck(root); next == nil {
			return repaired(root, opt, names, backups)
		} else {
			m = next
		}

		// 还没通：把另一半也换成同一版（"一对必然匹配"那条路）。
		other := otherHalf(names)
		if round >= 1 || len(other) == 0 {
			return failed(root, fmt.Errorf("按发布源换回 %s 之后，程序仍然不认识配置里的键"+
				"（发布源给的那一份配置本身可能就带着这些键）", strings.Join(names, "、")), m, backups)
		}
		logf(opt.Log, "按发布源换回 %s 之后这一对仍不匹配：再把另一半 %s 也换成同一版（一对必然匹配）…",
			strings.Join(names, "、"), strings.Join(other, "、"))
		if opt.Step != nil {
			opt.Step("正在按发布源修复配对（换回 " + strings.Join(other, "、") + "）…")
		}
		names = other
	}
}

// plan 决定"这一轮该按发布源换回哪一半"。纯函数，可单测。
//
// 判据全部来自守卫给的数据（方向 + 受管资源账本旁证），**不猜**：
//
//	① 账本说盘上这份配置与发布通道记的版本不一致 ⇒ 它是被发布通道之外的东西改过的那一半
//	   （2026-10-06 业主现场：账本期望 87c95923…/1709 B，盘上 9c778427…/1960 B）⇒ 只换配置；
//	② 盘上的服务端源码认识这些键、程序不认识 ⇒ 程序旧、源码新 ⇒ 只换程序；
//	③ 连源码都不认这些键（配置比程序与源码都新）⇒ 发布方的**程序**应当与那份配置同版 ⇒ 先换程序，
//	   仍不通再把配置也换回来（"一对必然匹配"）；
//	④ 方向不明（盘上没有服务端源码可以对照，普通玩家的机器就是这样）⇒ 一次把两份都换成同一版
//	   —— 这正是守卫文案里推荐的那条「一对必然匹配」的路，也只发一轮清单请求。
func plan(m *check.PairMismatch) []string {
	switch {
	case m == nil:
		return nil
	case m.LedgerKnown && !m.LedgerSame:
		return []string{ConfigsPackage}
	case m.ProgramStale:
		return []string{ServerBinPackage}
	case m.ConfigAhead:
		return []string{ServerBinPackage}
	default:
		return []string{ServerBinPackage, ConfigsPackage}
	}
}

// otherHalf 返回"这一轮没换的那一半"；已经两份都换过时返回 nil（不再扩大范围）。
func otherHalf(names []string) []string {
	has := func(name string) bool {
		for _, n := range names {
			if n == name {
				return true
			}
		}
		return false
	}
	switch {
	case has(ServerBinPackage) && has(ConfigsPackage):
		return nil
	case has(ServerBinPackage):
		return []string{ConfigsPackage}
	case has(ConfigsPackage):
		return []string{ServerBinPackage}
	default:
		return nil
	}
}

// repaired 是复核通过之后的收尾：日志 + 体检行的说明（含备份路径）。
func repaired(root string, opt Options, names []string, backups []resources.Backup) error {
	logOK(opt.Log, "已按发布源修复「服务端程序 ⇄ 启动配置」这一对：换回 %s；复核通过（程序现在读得懂这份配置）",
		strings.Join(names, "、"))
	for _, b := range backups {
		logWarn(opt.Log, "被换掉的旧文件已备份到 %s（带时间戳，启动器不会自动删除）", relTo(root, b.Path))
	}
	recordNote(root, repairNoteText(root, names, backups))
	return nil
}

// repairNoteText 是体检行（check 的 server.profile 项）在"这一对刚被修过"时展示的说明。
//
// 为什么体检行也要说：玩家点完「开始游戏」之后去看自检，只看到一句"与服务端程序匹配"是**不诚实**的
// —— 启动器刚刚按发布源换掉过他的配置（那份配置可能是他自己调的），他有权知道换过什么、旧文件在哪。
//
// 措辞刻意**不写"自动修复"**（2026-10-06 业主决策之后）：这一对是玩家在提示里点了「修复」才被换的，
// 不是启动器自己动的手 —— 体检行说成"自动"会把"谁改了我的文件"这件事说反。
func repairNoteText(root string, names []string, backups []resources.Backup) string {
	var b strings.Builder
	fmt.Fprintf(&b, "本项由启动器**按发布源修复过**（2026-10-06 起启动器不会自动动手：是你在「服务端程序 ⇄ 启动配置」"+
		"提示里点了「修复」）：本机那份配置与盘上的服务端程序不是同一版，"+
		"程序读不懂配置里的键（现场原话：Unknown profile key or invalid value）；"+
		"启动器从发布源的受管资源里换回了 %s，然后重新问过程序本人 —— 现在读得通，所以这一对算匹配。\n", strings.Join(names, "、"))
	if len(backups) == 0 {
		b.WriteString("过程说明：换回来的文件与盘上那份逐字节一致，没有替换任何文件（发布源那一份才是权威版本）。")
		return b.String()
	}
	b.WriteString("被换掉的旧文件（**不会自动删除**，要拿回自己那份就从这里取）：\n")
	for _, bk := range backups {
		fmt.Fprintf(&b, "  · %s → %s\n", bk.Rel, relTo(root, bk.Path))
	}
	b.WriteString("全程没有 Python：判定是直接问程序本人（check --repair-profile），取包走发布源的受管资源链路。")
	return b.String()
}

// failed 把"这一次没修好"变成一段可直接展示给玩家的报错。
//
// 三件事必须都在里面：为什么失败、盘上现在是什么状态（动过哪些文件、备份在哪 / 一个字节都没动）、
// 以及守卫那份**方向准确**的处置（重编还是换资源 —— 02:02 现场就是方向说错了让玩家白等一次编译）。
func failed(root string, reason error, m *check.PairMismatch, backups []resources.Backup) error {
	var b strings.Builder
	fmt.Fprintf(&b, "按发布源修复「服务端程序 ⇄ 启动配置」失败：%v\n", reason)
	if len(backups) == 0 {
		b.WriteString("盘上没有任何文件被改动（没有半写的文件，也没有留下半份备份）。\n")
	} else {
		b.WriteString("已经被替换掉的文件（每个都是**整份**写入的，旧文件都有时间戳备份）：\n")
		for _, bk := range backups {
			fmt.Fprintf(&b, "  · %s → 备份 %s\n", bk.Rel, relTo(root, bk.Path))
		}
	}
	if m != nil && m.Err != nil {
		b.WriteString("\n为什么这一对读不通（守卫原话，含该重编还是该换资源）：\n")
		b.WriteString(m.Err.Error())
	}
	return errors.New(b.String())
}

// relTo 把绝对路径说成包根相对路径（日志与报错里都给相对路径，玩家好找）。
func relTo(root, path string) string {
	if root == "" || path == "" {
		return path
	}
	rel, err := filepath.Rel(root, path)
	if err != nil {
		return path
	}
	return filepath.ToSlash(rel)
}

// ---- 单飞：同一批文件不许被两处同时写 ----

var (
	inflightMu sync.Mutex
	inflight   bool
)

// beginRepair 抢占"配对修复"的单飞位。
func beginRepair() error {
	inflightMu.Lock()
	defer inflightMu.Unlock()
	if inflight {
		return ErrRepairInFlight
	}
	inflight = true
	return nil
}

func endRepair() {
	inflightMu.Lock()
	inflight = false
	inflightMu.Unlock()
}

// ---- 体检行的"最近一次修复"说明（注入给 internal/check，避免 check 反向依赖本包）----

var (
	noteMu sync.Mutex
	notes  = map[string]string{}
)

// init 把"最近一次配对修复"的说明交给体检项（cmd/launcher 会 import 本包，所以这条注入一定生效）。
func init() { check.SetRepairNote(noteFor) }

// noteFor 是体检行读的那份说明（没有修过 = 空串，体检行照旧显示"与服务端程序匹配"）。
func noteFor(root string) string {
	noteMu.Lock()
	defer noteMu.Unlock()
	return notes[root]
}

func recordNote(root, note string) {
	noteMu.Lock()
	notes[root] = note
	noteMu.Unlock()
}

// LastRepairNote 返回某个包根最近一次配对修复的说明（空串 = 本进程里没修过）。
// 给界面/排查用；体检行通过 check.SetRepairNote 读的是同一份内容。
func LastRepairNote(root string) string { return noteFor(root) }

func logf(log *logbus.Bus, format string, args ...any) {
	if log != nil {
		log.Info(format, args...)
	}
}

func logOK(log *logbus.Bus, format string, args ...any) {
	if log != nil {
		log.OK(format, args...)
	}
}

func logWarn(log *logbus.Bus, format string, args ...any) {
	if log != nil {
		log.Warn(format, args...)
	}
}
