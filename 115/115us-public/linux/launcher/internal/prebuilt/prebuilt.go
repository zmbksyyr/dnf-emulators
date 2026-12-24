// Package prebuilt 负责"预编译服务端程序套件"的取回与复核 —— 全过程**绝不编译**。
//
// 2026-10-05 业主硬性要求（分发给玩家后暴露的问题）：最终的启动器 exe 在「开始游戏」时，
// 绝不能让玩家环境做任何编译。现场是：玩家那份整合包里 `server\work\dfo-lan\bin\dfolauncher.exe`
// 不存在（`server/work/dfo-lan/bin/` 在仓库里被 .gitignore 忽略，从 git 走的分发包不带它），
// 于是「开始游戏」报"缺少服务端 Go 编排 CLI"。
//
// 这里把"盘上缺程序"收敛成唯一一条路：
//
//	按发布仓库 tools/manifest.json 取预编译包 → 复核（服务端程序 + 编排 CLI + configs）→
//	仍然缺就明确报错，并给出「更新」页与手动放置路径。
//
// 为什么单独成包（而不是写在 cmd/launcher 里）：`cmd/launcher` 带一份要求提权的
// rsrc.syso，它的测试二进制在普通权限下**根本起不来**（实测 "The requested operation
// requires elevation"），于是"缺程序时不编译"这件事没法用单测守住。逻辑放这里，
// 界面/遮罩细节由调用方用 Hooks 注入。
package prebuilt

import (
	"context"
	"errors"
	"fmt"
	"io/fs"
	"net"
	"os"
	"path/filepath"
	"strings"
	"sync"
	"time"

	"dfolauncher/internal/config"
	"dfolauncher/internal/embedded"
	"dfolauncher/internal/logbus"
	"dfolauncher/internal/resources"
	"dfolauncher/internal/run"
	"dfolauncher/internal/serverbuild"
	"dfolauncher/internal/toolchain"
)

// 清单里的包名（发布仓库 tools/manifest.json 的 packages[].name）。
const (
	// ServerBinPackage 是预编译服务端程序包：服务端程序（wireprobe-pvf.exe）
	// + Go 会话编排 CLI（bin/dfolauncher.exe）+ 网络隔离探针（dfo_probe_tools/probe.exe）。
	ServerBinPackage = "server-bin"
	// ConfigsPackage 是服务端运行必需的配置包（server/work/dfo-lan/configs/**）。
	ConfigsPackage = "server-configs"
)

// RequiredConfigRel 是"服务端配置就位"的本地点验文件（相对包根）。
//
// 与发布仓库 tools/manifest.json 里 server-configs 包的 check 字段同值
// （server/work/dfo-lan/configs/pvf-default.json 就是 PVF 直读默认档，三个根启动入口都用它）。
// 清单仍是权威；这里只是"不联网也能判断缺不缺"的镜像 —— **改清单时这一行要一起改**。
//
// 2026-10-05 追加：这份配置现在**内置在启动器 exe 里**（internal/embedded，业主原话
// 「你就不能把这两个东西打包进 exe 吗？」）——缺它时先由内置内容就地释放，
// 所以「盘上没有」不再等于「必须联网下载 server-configs」。server-configs 包保留在清单里，
// 供 .cmd 脚本路线与"内置版本过旧"时使用。
const RequiredConfigRel = "server/work/dfo-lan/configs/pvf-default.json"

// configRelUnderRoot 把包根相对路径换成 embedded 的路径形式（正斜杠，相对内嵌树的根）。
//
// RequiredConfigRel 是从**包根**算起的（server/work/…），而内嵌树是
// `work/dfo-lan/{configs,cmd/wireprobe/testdata}/…`（= 发布包里两个预编译包的 target 相对形式）
// —— 这正是两个包解压的目标目录（server-bin 与 server-configs 都是 server/work/dfo-lan）。
func configRelUnderRoot(rel string) string {
	return embedded.RelFromPackPath(rel)
}

// serverRootOf 返回包根下的 server/ 目录：**内嵌内容就是往这里释放的**
// （server-bin 与 server-configs 的 target 也都是 server/ 或 server/work/dfo-lan，
// 所以 configs 与 cmd/wireprobe/testdata 的落点能对上）。
func serverRootOf(root string) string {
	return filepath.Join(root, embedded.RelUnderPackRoot)
}

// hasEmbeddedConfig 报告"内置内容里有没有这份配置"。Probe 用它把判据从
// "盘上必须有" 放宽成 "盘上没有也能就地释放"。
func hasEmbeddedConfig(rel string) bool {
	return embedded.Has(configRelUnderRoot(rel))
}

// releaseEmbedded 把内嵌的 configs/** 与 cmd/wireprobe/testdata/** 按需释放到包根，
// 并把结论讲给日志听（真实写盘/保持现有/失败三种）。
//
// 抽成包级变量是单测注入点：验收用例要能断言"Ensure 这一步确实把内置内容铺下去了"。
var releaseEmbedded = embedded.Release

// releaseEmbeddedInto 是 releaseEmbedded 的日志外壳：只记真实发生的动作。
func releaseEmbeddedInto(root string, log *logbus.Bus) embedded.ReleaseResult {
	// 内嵌路径 = `work/dfo-lan/…` ⇒ 释放到 <包根>\server\ 下（= server-bin / server-configs
	// 的 target 那条路径），网关读的绝对路径才对得上。
	res, err := releaseEmbedded(serverRootOf(root))
	if err != nil {
		errf(log, "释放内置服务端配置失败：%v", err)
	}
	if len(res.Created) > 0 {
		okf(log, "已就地释放内置服务端配置与网关探针文件：%d 个（%.1f MB，内置共 %d 个）",
			len(res.Created), float64(embedded.TotalBytes())/(1024*1024), embedded.Count())
	}
	// 盘上已有、但与内置不同：语义是"保持现有文件"（释放只写缺失，玩家改过的配置不能被抹掉），
	// 所以这是**常态**而不是故障 —— 内置快照冻在 exe 里只有发版才动，盘上那份却跟着服务端源码一直走，
	// 两边只要还在更新就必然再分叉。逐文件打 warn 等于给每次启动装一批永远消不掉的噪音，
	// 真出事那条会被淹掉（业主 2026-10-13 定口径：只留一行汇总，明细走自检）。
	if kept := len(res.SkippedExisting); kept > 0 {
		logf(log, "内置快照与服务端配置有 %d 处不同，一律以盘上那份为准（未覆盖；内置那份抄自服务端 %s；"+
			"逐份名单看 --selfcheck 的「内置资源与本地」那一项，要追平得刷新内置快照后重发启动器）", kept, embedded.SourceBaseline)
	}
	for _, failure := range res.Failed {
		warnf(log, "释放内置文件失败（稍后仍会按清单尝试下载）：server/%s：%v", failure.Path, failure.Err)
	}
	return res
}

// fetchTimeout 是单次取包（下载 + 解压）的上限。
//
// 与 serverbuild.Timeout 同量级：国内网络下这两个包（合计约 24 MB）通常几十秒，慢网/弱网也要能走完；
// 调用方都在后台 goroutine 里，界面靠 Hooks 显示进度，不会卡住渲染。
var fetchTimeout = serverbuild.Timeout

// install 是"从发布仓库取回包"的唯一入口。
//
// 包级变量 = 单测注入点：测试里用替身记录"有没有真的走这条路、要不要强制重下"，绝不真下载。
var install = func(ctx context.Context, root string, names []string, force bool, log *logbus.Bus, progress func(name string, done, total int64)) (toolchain.Outcome, error) {
	if force {
		return toolchain.EnsurePackagesForce(ctx, root, names, log, progress)
	}
	return toolchain.EnsurePackages(ctx, root, names, log, progress)
}

// defaultProbeCLI 用既有的能力探测（`--help` 整词匹配，见 internal/run）找出盘上那份
// **确实支持 launch 子命令**的会话编排 CLI；没有则返回空串。
//
// 与启动流程、体检页同一个答案源，所以不会出现"这里说齐了、启动却说缺"这种自相矛盾。
// 抽成包级变量只为单测注入替身（测试里造不出一份能被 Windows 执行的 PE 文件）。
var defaultProbeCLI = func(root string) string {
	exe, _, supports := run.OrchestratorProbe(root, "launch")
	if supports {
		return exe
	}
	return ""
}

// State 是"预编译服务端程序套件是否齐备"的判定结果。
//
// 为什么是**三件**而不是一件：启动一次会话需要 —— 服务端程序本身（当前配置指向的那个，
// 如 bin/wireprobe-pvf.exe）、负责会话编排的 Go CLI（bin/dfolauncher.exe，必须自述支持
// launch）、以及服务端运行必需的 configs。2026-10-05 现场正是"只有前者、没有 CLI"：
// 玩家点「开始游戏」报"缺少服务端 Go 编排 CLI"。所以复核必须逐件看，报错才能说清缺什么。
type State struct {
	ProgramPath string // 当前配置指向的服务端程序路径
	Program     bool   // 它在盘上
	CLI         string // 支持 launch 的编排 CLI；空串 = 没有
	CLIHint     string // 编排 CLI 的约定路径（缺失时用于提示"该放哪儿"）
	Configs     bool   // 服务端配置（configs/**）就位（盘上有，或内置内容里有）
	ConfigsPath string // 服务端配置目录（缺失时用于提示"该放哪儿"）
	// Testdata 是网关命令行引用的 cmd/wireprobe/testdata/** 是否**在盘上**。
	//
	// 为什么单独看它：这一批文件只在启动器 exe 里（server-bin 与 server-configs 两个包都没有），
	// 所以"配置齐了"并不代表"网关起得来"——2026-10-05 业主真机就是这样：configs 下载到位、
	// 网关命令行的 -select-probe-config / -town-entry-probe 指向不存在的 JSON，进程起来即退出。
	// 它必须看**盘上**（网关是子进程，读不到启动器里的 embed），故不能用"内置里有"来满足。
	Testdata     bool
	TestdataPath string
}

// Ready 报告套件齐备（可以启动会话）。
func (s State) Ready() bool { return s.Program && s.CLI != "" && s.Configs && s.Testdata }

// Downloadable 报告"必须靠下载才能补齐的那两件"是否已经在盘上：服务端程序与编排 CLI。
//
// 为什么与 Ready 分开：configs/** 可以由**内置内容**就地释放（internal/embedded），
// 而服务端程序与编排 CLI 只可能来自 server-bin 包 —— 于是"configs 已被内置内容满足"绝不能
// 让 Ensure 提前返回（那会漏掉下载，玩家点开始游戏才发现缺程序）。
func (s State) Downloadable() bool { return s.Program && s.CLI != "" }

// MissingText 列出还缺哪几件；报错与日志共用同一套说法，玩家据此知道该放什么。
func (s State) MissingText() string {
	var missing []string
	if !s.Program {
		missing = append(missing, "服务端程序 "+s.ProgramPath)
	}
	if s.CLI == "" {
		missing = append(missing, "会话编排 CLI "+s.CLIHint+"（不存在、或该版本不支持 launch 子命令）")
	}
	if !s.Configs {
		missing = append(missing, "服务端配置 "+s.ConfigsPath+"（至少要有 pvf-default.json）")
	}
	if !s.Testdata {
		missing = append(missing, "网关探针文件 "+s.TestdataPath+"（cmd\\wireprobe\\testdata 下的 JSON，网关命令行按绝对路径读它们）")
	}
	if len(missing) == 0 {
		return "无（套件齐备）"
	}
	return strings.Join(missing, "；")
}

// Probe 只看本机盘上的东西（**不发任何网络请求**）：够不够启动一次会话。
//
// probeCLI 为"这份 CLI 自述支持 launch 吗"的探测；传 nil 用默认实现（跑 `<exe> --help`）。
// 单测传替身 —— 测试里造不出一份能被 Windows 执行的 PE 文件。
//
// configs 的判据（2026-10-05 起）：盘上有 → 就位；盘上没有但**内置内容里有** →
// 也算就位（Ensure 会就地释放，玩家不再必须下载 server-configs）。
func Probe(root string, probeCLI func(string) string) State {
	if probeCLI == nil {
		probeCLI = defaultProbeCLI
	}
	if root == "" {
		return State{}
	}
	st := State{
		ProgramPath:  serverbuild.ServerProgramPath(root),
		Program:      serverbuild.ProgramPresent(root),
		CLI:          probeCLI(root),
		Configs:      isFile(filepath.Join(root, filepath.FromSlash(RequiredConfigRel))) || hasEmbeddedConfig(RequiredConfigRel),
		ConfigsPath:  filepath.Join(root, "server", "work", "dfo-lan", "configs"),
		Testdata:     isDir(filepath.Join(root, "server", "work", "dfo-lan", "cmd", "wireprobe", "testdata")),
		TestdataPath: filepath.Join(root, "server", "work", "dfo-lan", "cmd", "wireprobe", "testdata"),
	}
	if cs := run.OrchestratorCandidates(root); len(cs) > 0 {
		st.CLIHint = cs[0]
	}
	return st
}

// Hooks 是"把进度讲给界面听"的回调集合；两处都可为 nil（后台/无界面场合）。
type Hooks struct {
	// Step 是给"准备环境"遮罩用的一句进度文案（缺件时才被调用，可能多次）。
	Step func(detail string)
	// Progress 是给进度条用的原始字节数（total<=0 表示进入没有百分比的解压阶段）。
	Progress func(name string, done, total int64)
}

func (h Hooks) step(detail string) {
	if h.Step != nil {
		h.Step(detail)
	}
}

func (h Hooks) progress(name string, done, total int64) {
	if h.Progress != nil {
		h.Progress(name, done, total)
	}
}

// init 把"是否自动替换过期资源"的开关接到启动器设置上（internal/prebuilt 不能被 internal/config
// 反向依赖，所以用注入的方式；缺设置时默认开）。
func init() {
	resources.SetAutoReplace(config.ResourcesAutoReplace)
}

// Ensure 确保"预编译服务端程序套件"在盘上就位；**任何情况下都不编译**。
//
// 第一件事是把**内置**的 configs/** 与 cmd/wireprobe/testdata/** 按需释放到包根
// （internal/embedded，业主 2026-10-05 要求"打包进 exe"）：只写缺失的文件、绝不覆盖已有文件。
// 释放完再判断——已经齐备时就只多做一次磁盘遍历与一次 `--help` 能力探测，不发网络请求。
// 返回 ready 表示本次调用之后套件齐备；installed 表示这次真的下载解压过东西
// （调用方据此决定要不要做"换了程序才需要"的收尾动作）。
//
// 失败时返回的是可直接展示给玩家的中文错误：原因（网络 / 清单 / 校验）、缺什么、该放哪儿、
// 下一步点哪里。绝不以"退回编译"收场。
func Ensure(root string, log *logbus.Bus, hooks Hooks, reason string) (ready, installed bool, err error) {
	if root == "" {
		return false, false, nil
	}
	mu.Lock()
	defer mu.Unlock()

	// ① 内置内容按需释放（幂等；已有的一律不动）。
	releaseEmbeddedInto(root, log)

	// ② 受管资源：盘上**已存在但过期/被改坏**的文件要能被换掉（业主 2026-10-05：
	// "更新的时候自动检查替换旧资源旧依赖"），但这属于**显式动作**（自检 / 更新页）的活。
	//
	// 2026-10-05 现场修正（业主原话：「为什么每次启动都要编译……除非版本ID变更否则不做编译」，
	// 玩家侧的症状是"他自己写的补丁每次都会失效"），随后再次收紧
	// （「不是每次启动都校验，而是……版本id对比，只要版本ID存在且没变，不管本地文件怎么样都不要重新
	// 下载编译」）：常规启动这一步**只做版本 ID 比对** ——
	//   · 版本 ID 已记录且没变 → 零网络、零写入，且**根本不看盘**：玩家改过 / 删过 / 改坏了受管文件
	//     都不管（要修走「自检」/「更新」页）；
	//   · 账本里还没有版本 ID（升级前的老账本）→ 完整校验一次并盖上版本 ID（过渡轮，只走一次）；
	//   · 记着版本 ID、但启动器本体被换过 → 只拉一次源上的清单指纹：一致就记下新的启动器指纹，
	//     不一致只**报告**"有新版可用"，绝不在这里下载或替换。
	//   · 账本是空的（盘上还没有受管文件的记录）→ 什么都不做；首次补齐由下面那条"缺什么补什么"
	//     的存在性链路负责（它有进度遮罩与"清单里没有这个包"的处理）。
	// 判据与处置都在 internal/resources（见 gateByVersionID 的决策表）。
	checkResources(root, log, forceVerifyResources)

	state := Probe(root, nil)
	// 注意判据是 Downloadable()（程序 + CLI 在盘上），**不是** Ready()：configs 已由内置内容
	// 满足时 Ready() 可能为真，而 server-bin 还没下载 —— 那时提前返回就会漏掉下载。
	if state.Downloadable() && state.Testdata {
		// 套件齐备：种一次受管账本（零网络）并清一次老旧资源，防干扰新版服务端。
		seedResourceLedger(root, log)
		cleanupStale(root, log, false)
		return true, false, nil
	}
	detail := "正在获取预编译服务端程序（约 23 MB）…"
	DefaultStatus.Begin(detail)
	defer DefaultStatus.End()
	hooks.step(detail)
	logf(log, "正在获取预编译服务端程序（约 23 MB；%s）…", reason)
	logf(log, "缺少：%s", state.MissingText())

	progress := progressReporter(hooks)
	// 点名的两个包：服务端程序 + 编排 CLI（server-bin）、服务端配置（server-configs）。
	names := []string{ServerBinPackage, ConfigsPackage}
	outcome, fetchErr := fetch(root, names, false, log, progress)
	installed = outcome.Installed
	state = Probe(root, nil)
	if fetchErr == nil && !state.Ready() && len(outcome.AbsentNames) == 0 {
		// 清单里的 check（服务端程序）命中、但编排 CLI 缺失或被换成旧构建时，
		// EnsurePackages 会认为"这个包已就位"而跳过下载 —— 复核必然继续失败。
		// 此时强制重下一次（两个包合计约 24 MB，比让玩家自己比对缺哪个文件省事）。
		//
		// 但"清单里根本没有这个包"时不许重试：那份清单再下一遍也还是没有（实测见
		// Outcome.AbsentNames 的注释），只会白等一轮。
		//
		// 2026-10-05 追加：网关探针文件（cmd/wireprobe/testdata/**）现在也计入"套件齐备"，
		// 而它既不在 server-bin 的旧包里、也不在 server-configs 里 —— 老包的玩家会走到这里。
		// 先看**盘上实际缺的**是不是只有探针文件：是的话内置内容已经在第 ① 步放过了，
		// 重下一遍包也没用（包里本来就没有），直接报错、把话说清楚，别让玩家白等 24 MB。
		if state.Program && state.CLI != "" && state.Configs && !state.Testdata {
			errf(log, "服务端程序与配置齐备，但网关探针文件缺失，且发布包内不含它们：%s", state.TestdataPath)
			return false, installed, fmt.Errorf("这份整合包的网关缺少探针文件：%s\n"+
				"  说明：-select-probe-config / -town-entry-probe 等参数按绝对路径读这个目录下的 JSON；\n"+
				"        缺了它网关会在写出 ready.json 之前就退出。\n"+
				"  处理：① 重启一次启动器（内置内容会自动释放到这里）；\n"+
				"        ② 若仍缺失，说明该目录被安全软件拦截或磁盘不可写，请把这段错误发给提供者。",
				state.TestdataPath)
		}
		warnf(log, "预编译包在清单里自述已就位，但套件仍不齐，改为强制重新获取一次")
		hooks.step("正在重新获取预编译服务端程序（约 24 MB）…")
		more, err2 := fetch(root, names, true, log, progress)
		installed = installed || more.Installed
		fetchErr = err2
		state = Probe(root, nil)
	}
	if state.Ready() {
		if installed {
			okf(log, "预编译服务端程序已完成（sha256 校验通过）：服务端程序 %s；编排 CLI %s；配置 %s（内置内容已就地释放）",
				state.ProgramPath, state.CLI, filepath.FromSlash(RequiredConfigRel))
		} else {
			logf(log, "预编译服务端程序已就位（无需下载）：服务端程序 %s；编排 CLI %s", state.ProgramPath, state.CLI)
		}
		// 补齐之后：这批字节就是发布版本的真值 → 种账本，然后走一次**纯本地**复核
		// （零下载：刚解压出来的东西就是发布版本本身，没必要为了"再核一遍"把 24 MB 重下一遍）。
		// 真正的"与发布源逐文件比对"由显式动作（更新页 / 自检 / 端内自更新）触发。
		seedResourceLedger(root, log)
		checkResources(root, log, false)
		cleanupStale(root, log, installed)
		return true, installed, nil
	}

	reasonText := FetchReason(fetchErr)
	if reasonText == "" && len(outcome.AbsentNames) > 0 {
		reasonText = "发布仓库的依赖清单里没有 " + strings.Join(outcome.AbsentNames, "、") + " 包（清单太旧，或更新源不对）"
	}
	if reasonText == "" {
		reasonText = "发布仓库的 " + ServerBinPackage + " 包取回来了，但里面仍然缺文件（包本身不完整）"
	}
	errf(log, "缺少预编译服务端程序，且从发布仓库获取失败：%s", reasonText)
	return false, installed, fmt.Errorf("这份整合包缺少预编译服务端程序，已尝试从发布仓库获取但失败（原因：%s）\n"+
		"  还缺什么：%s\n"+
		"  服务端程序应放在：%s\n"+
		"  会话编排 CLI 应放在：%s（必须支持 launch 子命令）\n"+
		"  服务端配置与网关探针文件应放在：%s 与 %s\n"+
		"  下一步：① 打开启动器「更新」页更新服务端程序；② 或从发布仓库的 %s 预编译包\n"+
		"           （tools-server-bin.zip，约 23 MB）解压后按上面的路径手动放置，再点「开始游戏」。\n"+
		"  说明：启动器不会在本机编译服务端程序 —— 玩家机器不需要 Go 工具链，也不需要任何编译器。\n"+
		"        服务端配置（configs/**）与网关探针文件（cmd/wireprobe/testdata/**）已经内置在启动器\n"+
		"        exe 里，正常情况下不需要下载；上面这两个路径缺失说明就地释放也失败了（磁盘满/只读）。",
		reasonText, state.MissingText(), state.ProgramPath, state.CLIHint,
		state.ConfigsPath, state.TestdataPath, ServerBinPackage)
}

// checkResources 走一遍"受管资源校验（常规启动只做版本 ID 比对）"。
//
// 语义（与 internal/resources 的分工）：这里只负责"什么时候跑、跑完怎么说话"，
// 版本 ID 判据、逐文件比对/备份/替换的实体逻辑都在 internal/resources（见 gateByVersionID）。
//
// force=false 时是**版本 ID 闸门**：版本 ID 已记录且没变就什么都不做 —— 不是"核对后没发现问题"，
// 而是**根本不核、也不看盘**，于是玩家自己改过的受管文件（configs/** 里的补丁）不会被当成"过期"
// 换掉，删掉的文件也不会被补回来（那是显式动作的事）；账本里还没有版本 ID 时才完整校验一次并盖章；
// 记着版本 ID 但启动器换过时只拉一次清单指纹，发现新版**只报告**（要应用走下面的 force=true）。
// force=true（显式动作：更新页 / 自检 / 端内自更新）总是真比对、该替换就替换。
//
// 失败绝不阻断启动：网络不通 / 清单拿不到时只记一条日志，缺什么仍由主路兜。
func checkResources(root string, log *logbus.Bus, force bool) {
	ctx, cancel := context.WithTimeout(context.Background(), resourcesTimeout)
	defer cancel()
	hooks := resources.Hooks{Step: func(detail string) { logf(log, "%s", detail) }}
	var (
		rep resources.Report
		ran bool
		err error
	)
	if force {
		rep, ran, err = resources.SyncForced(ctx, root, root, log, hooks, nil)
	} else {
		rep, ran, err = resources.SyncIfNeeded(ctx, root, root, false, log, hooks, nil)
	}
	if err != nil {
		warnf(log, "受管资源校验未完成（不影响启动，缺什么会照常补）：%v", err)
		return
	}
	if !ran {
		return
	}
	if rep.Changed() {
		okf(log, "资源检查：%s", rep.Detail())
		if rep.BackupDir != "" {
			logf(log, "被替换的旧文件已备份到：%s", rep.BackupDir)
		}
		return
	}
	logf(log, "资源检查：%s（全部一致）", rep.Detail())
}

// seedResourceLedger 在"套件刚落地/刚补齐"之后把当前字节记进受管账本（零网络）。
//
// 为什么需要：server-bin 刚解压出来的字节、以及内置释放出来的 configs/** 就是发布版本的真值；
// 把它们记下来之后，以后每次启动只用本地哈希就能发现"玩家盘上被换成旧版/改坏了"
// （见 internal/resources）。没有这一步，常规启动就没有比对基准，只能等显式动作触发。
func seedResourceLedger(root string, log *logbus.Bus) {
	rels := []string{
		"server/work/dfo-lan/bin/wireprobe-pvf.exe",
		"server/work/dfo-lan/bin/dfolauncher.exe",
		"server/work/dfo_probe_tools/probe.exe",
	}
	// 内置内容覆盖到的文件（configs/** 与 cmd/wireprobe/testdata/**）按同一份清单记上。
	_ = fs.WalkDir(embedded.FS(), ".", func(rel string, d fs.DirEntry, err error) error {
		if err != nil || d.IsDir() {
			return nil
		}
		rels = append(rels, embedded.RelUnderPackRoot+"/"+rel)
		return nil
	})
	resources.Seed(root, root, rels, log)
}

// cleanupStale 清一次包根内的老旧资源（旧版本二进制 / 旧会话目录 / 过期备份）。
//
// announce 为真时才说"释放了多少"（补齐那一路会顺带清理；套件本来就齐备时静默一点，
// 免得每次启动都刷一行"清理了 0 MB"）。
func cleanupStale(root string, log *logbus.Bus, announce bool) {
	res := resources.Cleanup(resources.CleanupOptions{Root: root, Log: log})
	if len(res.Removed) == 0 {
		return
	}
	if announce {
		okf(log, "已清理老旧资源 %d 项，释放 %s", len(res.Removed), resources.HumanMB(res.Freed))
	}
}

// resourcesTimeout 是单次受管资源校验（拉清单 + 可能下载 24 MB）的上限。
var resourcesTimeout = 3 * time.Minute

// forceVerifyResources 让"显式复核"路径（体检 / 更新页）真比对一次受管资源。
//
// 默认 false ⇒ 版本 ID 没变时零网络、零写入（玩家改过的受管文件保持原样）；
// 显式动作（server.rebuild、自检）把本变量置 true 并调用 Ensure，就能拿到"逐文件真比对"的结论。
var forceVerifyResources = false

// VerifyResources 是给"显式复核"用的入口：强制真比对一次受管资源并返回报告。
func VerifyResources(root string, log *logbus.Bus) (resources.Report, error) {
	ctx, cancel := context.WithTimeout(context.Background(), resourcesTimeout)
	defer cancel()
	rep, _, err := resources.SyncForced(ctx, root, root, log, resources.Hooks{
		Step: func(detail string) { logf(log, "%s", detail) },
	}, nil)
	return rep, err
}

// CleanupStale 是给"显式清理"用的入口（更新页 / 自检）。
func CleanupStale(root string, log *logbus.Bus) resources.CleanupResult {
	return resources.Cleanup(resources.CleanupOptions{Root: root, Log: log})
}

// fetch 按清单取回点名的预编译包（下载 + sha256 校验 + 解压），带超时。
func fetch(root string, names []string, force bool, log *logbus.Bus, progress func(name string, done, total int64)) (toolchain.Outcome, error) {
	ctx, cancel := context.WithTimeout(context.Background(), fetchTimeout)
	defer cancel()
	return install(ctx, root, names, force, log, progress)
}

// progressReporter 造出下载进度回调：遮罩里显示百分比，按钮旁显示同一句话。
//
// 节流：只在百分比跨过 2% 时才推事件（23 MB 的下载会回调上千次，每次都推会把 WebView 刷爆）；
// total<=0 是"进入解压阶段"的信号（见 toolchain.install），只推一次。
func progressReporter(hooks Hooks) func(name string, done, total int64) {
	lastPercent := -1
	lastUnbounded := false
	return func(name string, done, total int64) {
		hooks.progress(name, done, total)
		if total <= 0 {
			if lastUnbounded {
				return
			}
			lastUnbounded = true
			detail := "正在解压预编译服务端程序…"
			DefaultStatus.Update(detail)
			hooks.step(detail)
			return
		}
		percent := int(done * 100 / total)
		// 第一次必推（让界面立刻显示 0%），之后每跨过 2% 推一次，100% 必推。
		if lastPercent >= 0 && percent-lastPercent < 2 && percent != 100 {
			return
		}
		lastPercent = percent
		detail := fmt.Sprintf("正在获取预编译服务端程序（约 23 MB）：%d%%", percent)
		DefaultStatus.Update(detail)
		hooks.step(detail)
	}
}

// FetchReason 把"取预编译包"的失败翻译成玩家能据以行动的原因。
//
// 三大类（网络 / 清单 / 校验）的下一步不一样，报错里必须区分开：网络问题换网络或重试；
// 清单太旧说明发布仓库还没上传这个包（先更新启动器）；校验失败通常是没下完整，重试即可。
func FetchReason(err error) string {
	switch {
	case err == nil:
		return ""
	case errors.Is(err, toolchain.ErrPackageNotInManifest):
		return "发布仓库的依赖清单里没有 " + ServerBinPackage + "/" + ConfigsPackage +
			" 包（清单太旧，或更新源不对）"
	case errors.Is(err, context.DeadlineExceeded), errors.Is(err, context.Canceled):
		return "下载超时或连接被中断（网络不可达 / 太慢）"
	}
	var ne net.Error
	if errors.As(err, &ne) && ne.Timeout() {
		return "网络超时：" + err.Error()
	}
	if strings.Contains(err.Error(), "校验失败") {
		return "sha256 校验失败（下载内容与清单不符，多半是没下完整）：" + err.Error()
	}
	return err.Error()
}

// UpdateSourceHint 返回"套件不齐"时给玩家的一句可执行提示（界面按钮旁用）。
func UpdateSourceHint() string {
	return "请检查网络后点「更新」页重试，或按日志里的路径手动放置 " + ServerBinPackage + " 预编译包"
}

// Status 记录"现在正在补下载吗、进行到哪一步"。
//
// 用途：界面在「开始游戏」按钮旁显示"正在获取服务端程序 42%"，并把按钮**置灰** ——
// 玩家不必点下去才知道缺东西（2026-10-05 业主追加要求）。
type Status struct {
	mu     sync.Mutex
	busy   bool
	detail string
}

// DefaultStatus 是进程内唯一的那份状态（补下载是串行的，见 mu）。
var DefaultStatus = &Status{}

// Begin 标记"开始补下载"。
func (s *Status) Begin(detail string) {
	s.mu.Lock()
	s.busy, s.detail = true, detail
	s.mu.Unlock()
}

// Update 只改文案（仍在补下载中）。
func (s *Status) Update(detail string) {
	s.mu.Lock()
	s.detail = detail
	s.mu.Unlock()
}

// End 标记"补下载结束"。
func (s *Status) End() {
	s.mu.Lock()
	s.busy, s.detail = false, ""
	s.mu.Unlock()
}

// Snapshot 返回 (是否在补下载, 进度文案)。
func (s *Status) Snapshot() (bool, string) {
	s.mu.Lock()
	defer s.mu.Unlock()
	return s.busy, s.detail
}

// mu 串行化"取预编译服务端程序"这一件事。
//
// 为什么会并发：打开启动器后的静默准备与玩家点「开始游戏」几乎同时发生；两次 24 MB 下载
// 没有意义，两次解压写同一批文件还会互相踩。
var mu sync.Mutex

// ClientMissing 返回客户端目录里缺的那几件（客户端三件套）。
//
// 与"选 DFO.exe"那个选择器的校验口径完全一致（同一份清单），界面与后端不会各说一套。
func ClientMissing(dir string) []string {
	if dir == "" {
		return []string{"DFO.exe", "Script.pvf", "sk.dat"}
	}
	var missing []string
	for _, name := range []string{"DFO.exe", "Script.pvf", "sk.dat"} {
		if !isFile(filepath.Join(dir, name)) {
			missing = append(missing, name)
		}
	}
	return missing
}

// NeedsClientPrompt 报告"要不要请玩家选一次 DFO.exe"，返回提示文案（空 = 不用）。
//
// 判据就是既有配置：client_dir 为空 = 从没配过；配了但目录不在了也算没配好。
// 不另立"是否首次运行"的标记 —— 玩家自己清掉配置后应当再被引导一次，那才是他要的。
func NeedsClientPrompt(root string) string {
	if root == "" {
		return ""
	}
	dir := config.ClientDir(root)
	if dir == "" {
		return "首次使用：请选择游戏目录里的 DFO.exe（它旁边应有 Script.pvf / sk.dat）"
	}
	if !isDir(dir) {
		return "上次选的游戏目录不在了：请重新选择游戏目录里的 DFO.exe"
	}
	return ""
}

func isFile(p string) bool {
	st, err := os.Stat(p)
	return err == nil && st.Mode().IsRegular()
}

func isDir(p string) bool {
	st, err := os.Stat(p)
	return err == nil && st.IsDir()
}

func logf(log *logbus.Bus, format string, args ...any) {
	if log != nil {
		log.Info(format, args...)
	}
}

func okf(log *logbus.Bus, format string, args ...any) {
	if log != nil {
		log.OK(format, args...)
	}
}

func warnf(log *logbus.Bus, format string, args ...any) {
	if log != nil {
		log.Warn(format, args...)
	}
}

func errf(log *logbus.Bus, format string, args ...any) {
	if log != nil {
		log.Error(format, args...)
	}
}
