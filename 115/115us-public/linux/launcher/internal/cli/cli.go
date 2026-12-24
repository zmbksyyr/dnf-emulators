// Package cli parses the launcher's command line form.
//
// It lives outside cmd/launcher on purpose: that package builds with a requireAdministrator
// manifest, which also applies to its test binary, so anything worth testing has to live
// where a test can actually run.
package cli

import "strings"

// Options is the parsed command line. Handled=false means "not a CLI invocation": the caller
// then starts the interface exactly as before.
type Options struct {
	Handled     bool
	ShowHelp    bool
	CheckOnly   bool
	SourceBuild bool
	Mode        string
	// BuildServer 是 `--build-server[=estimate|ensure|build]` 的阶段（未给时为空串）。
	//
	// 与 SourceBuild 的分工（2026-10-05 业主新增"exe 要能编译"之后）：
	//   --source-build：假定包内 Go 与依赖缓存已经在盘上，直接编候选版程序，编完接着按模式启动；
	//   --build-server：先按发布仓库的依赖清单把**缺的编译环境**取回来（go / gopath-mod / server-src），
	//                   再编服务端程序与编排 CLI，全程不启动任何东西。
	// 取值同样不在这里校验：未知阶段要由 CLI 明确报错（退出码 2），不能悄悄回落到图形界面。
	BuildServer string
	// Root 是 `--root <path>` 的取值（未给时为空串）。
	//
	// ★ 2026-10-05 业主决策之后，包根的唯一来源是**启动器 exe 所在目录**；`--root` 是唯一的
	// 显式覆盖（自检、验收与脚本要能钉死目录，那是"明确要求"，不是"发现整合包"）。
	// 它只记取值，**不**把整条命令行当成 CLI 动作：只给一个 `--root` 时照旧打开界面，
	// 免得有人以为它是个动作、无意间把游戏拉起来。
	Root string
	// ReleaseEmbedded 是 `--release-embedded`：把内置的 configs/** 与
	// cmd/wireprobe/testdata/** 按需释放到包根，打印明细后退出（什么都不启动）。
	//
	// 为什么要有这个显式入口：这两批文件是**内置在 exe 里**的（internal/embedded），
	// 正常路径由「开始游戏」/启动时的静默准备顺带释放；脚本与验收需要一条"只做这一步、
	// 不做别的"的确定性命令，才能证明"空目录 + 一个 exe"确实把配置铺到了盘上。
	ReleaseEmbedded bool
	// SelfCheck 是 `--selfcheck`：玩家可见的逐项自检（与界面「更新」页同一套结论），
	// 有 FAIL 时退出码 1；受管资源缺失/被改坏时按源链自动修。
	SelfCheck bool
	// SelfUpdate 是 `--self-update`：一键端内自更新 = 启动器自身 exe + 受管资源 + 老旧资源清理。
	SelfUpdate bool
}

// Parse turns arguments into options. Anything unrecognised that looks like a flag declines
// the whole invocation, which is what keeps interface-only flags (such as --gm-window)
// working untouched.
func Parse(args []string) Options {
	var options Options
	if len(args) == 0 {
		return options
	}
	for i := 0; i < len(args); i++ {
		arg := args[i]
		// 包根的显式覆盖最先判（`--root <path>` 与 `--root=<path>` 两种写法都认）。
		if value, width, ok := cutRoot(args, i); ok {
			options.Root = value
			i += width - 1
			continue
		}
		// `--build-server=ensure` 与裸 `--build-server`（= build）两种写法都认；
		// 不接受 "下一个参数是取值" 的写法：那会与 --server-only/--launch 这类模式开关抢参数。
		if value, ok := strings.CutPrefix(arg, "--build-server="); ok {
			if value == "" {
				return Options{}
			}
			options.BuildServer, options.Handled = value, true
			continue
		}
		switch arg {
		case "--check":
			options.CheckOnly, options.Handled = true, true
		case "--source-build":
			options.SourceBuild, options.Handled = true, true
		case "--release-embedded":
			options.ReleaseEmbedded, options.Handled = true, true
		case "--selfcheck":
			options.SelfCheck, options.Handled = true, true
		case "--self-update":
			options.SelfUpdate, options.Handled = true, true
		case "--build-server":
			options.BuildServer, options.Handled = "build", true
		case "--server-only":
			options.Mode, options.Handled = "server-only", true
		case "--launch", "--interactive":
			options.Mode, options.Handled = "interactive", true
		case "-h", "--help":
			options.ShowHelp, options.Handled = true, true
		default:
			if strings.HasPrefix(arg, "-") {
				return Options{}
			}
		}
	}
	return options
}

// RootFlag 从命令行里取出显式指定的包根（`--root <path>` / `--root=<path>`）。
//
// 为什么要单独一个入口：cmd/launcher 必须在**任何** repoRoot() 之前就把包根定下来
// （单实例锁名、启动日志第一行、可写性检查都要它）。界面路径（一条 CLI 动作都没有）同样要认它，
// 而 Parse 对认不出来的开关会整条交回界面 —— 那种情况下 options 会被丢掉，取值就没了。
func RootFlag(args []string) (string, bool) {
	for i := 0; i < len(args); i++ {
		if value, _, ok := cutRoot(args, i); ok {
			return value, true
		}
	}
	return "", false
}

// cutRoot 识别 `--root <path>` / `--root=<path>`：返回取值，以及这个开关占用的参数个数（1 或 2）。
//
// 取值缺失（`--root` 后面跟着另一个开关）时 ok=false：那是一条写错的命令行，
// 由 Parse 照旧交回图形界面（绝不吞掉下一个开关）。
func cutRoot(args []string, i int) (string, int, bool) {
	if i < 0 || i >= len(args) {
		return "", 0, false
	}
	if value, found := strings.CutPrefix(args[i], "--root="); found {
		if value == "" {
			return "", 0, false
		}
		return value, 1, true
	}
	if args[i] != "--root" {
		return "", 0, false
	}
	if i+1 >= len(args) || strings.HasPrefix(args[i+1], "-") {
		return "", 0, false
	}
	return args[i+1], 2, true
}
