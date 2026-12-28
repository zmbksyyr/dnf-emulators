package buildenv

import (
	"bytes"
	"context"
	"fmt"
	"os"
	"path/filepath"
	"strings"
	"time"

	"dfolauncher/internal/cacheclean"
	"dfolauncher/internal/logbus"
	"dfolauncher/internal/proc"
	"dfolauncher/internal/serverbuild"
)

// BuildTimeout 是一次"从源码编译"的上限（两个目标：服务端程序 + 编排 CLI）。
//
// 比 serverbuild.Timeout（15 分钟）宽：从零开始编两个程序（服务端 900+ 个源文件 + 编排 CLI）
// 在机械盘上实测要几分钟，而玩家的机器可能同时在跑别的东西；超时后给的是明确的中文原因。
var BuildTimeout = 30 * time.Minute

// Result 是一次"从源码编译"的结果（日志、命令行与界面共用同一份结构）。
type Result struct {
	// ServerExe / ServerBytes：服务端程序（bin/wireprobe-pvf.exe）及字节数。
	ServerExe   string `json:"server_exe"`
	ServerBytes int64  `json:"server_bytes"`
	// CandidateExe：既有编译路径的候选版产物（bin/wireprobe-handoff-source.exe）。
	// 保留它是因为 serverbuild 的约定就是"先编候选版，再显式发布"；这里只是如实报出落点。
	CandidateExe string `json:"candidate_exe"`
	// CLIExe / CLIBytes：会话编排 CLI（bin/dfolauncher.exe）及字节数。
	CLIExe   string `json:"cli_exe"`
	CLIBytes int64  `json:"cli_bytes"`
	// ElapsedMS 是本次编译的耗时（两个目标；不含收尾的缓存清理与产物复核）。
	ElapsedMS int64 `json:"elapsed_ms"`
	// CacheFreedBytes 是收尾清理构建缓存（tools/gopath/gocache）释放的字节数。
	CacheFreedBytes int64 `json:"cache_freed_bytes"`
}

// runGo 用**包内** Go 工具链跑一次编译，是唯一的"直接调编译器"实现点。
//
// 抽成包级变量是为了让单测注入替身：测试里不可能真的起编译器（也不许起），于是用一个假
// go.exe（记录 argv、写出目标文件）替身来证明 argv 形状与产物落点 —— 见 build_test.go。
//
// sink（可为 nil）把这颗 go 的逐行输出额外收一份：编译失败之后的自修复要靠编译器的原话
// 判断失败类型（见 selfheal.go），日志总线是给人看的，不是给判据用的。
//
// 环境走 serverbuild.BuildEnv：与编服务端程序**同一份**环境定义（GOPATH/GOCACHE 落到包内、
// GOTOOLCHAIN=local、CGO_ENABLED=0），否则编排 CLI 的缓存会漏到玩家系统盘里。
var runGo = func(ctx context.Context, root string, log *logbus.Bus, sink *bytes.Buffer, args ...string) error {
	goExe := GoExePath(root)
	// 子进程必须走 proc.CommandContext：这是控制台程序，漏了它玩家会看到黑框挂满整个编译过程。
	cmd := proc.CommandContext(ctx, goExe, args...)
	cmd.Dir = ModuleDir(root)
	cmd.Env = serverbuild.BuildEnv(root)
	var lineSink *proc.LineWriter
	if log != nil || sink != nil {
		lineSink = proc.NewLineWriter(func(line string) {
			if sink != nil {
				sink.WriteString(line)
				sink.WriteByte('\n')
			}
			if log != nil {
				log.Info("[go] %s", line)
			}
		})
		cmd.Stdout, cmd.Stderr = lineSink, lineSink
	}
	runErr := cmd.Run()
	if lineSink != nil {
		lineSink.Flush()
	}
	return runErr
}

// Build 把当前源码编成**两个**程序：服务端程序与 Go 会话编排 CLI，返回产物信息。
//
// 流程（每一步的落点都明说，便于与上游 server/Build-Server.ps1 对照）：
//
//  1. 服务端程序：复用既有的 serverbuild.Build 编 cmd/wireprobe（它按 server/AGENTS.md 的约定
//     先产出候选版 bin/wireprobe-handoff-source.exe），再用 serverbuild.PublishPVFDefault
//     **显式发布**成 PVF 直读默认程序 bin/wireprobe-pvf.exe —— 后者才是启动链实际会跑的那份，
//     发布时旧程序会备份成 *.previous-<时间戳>（只保留最近一份，可回滚）。
//  2. 编排 CLI：用同一套包内环境编 ./cmd/dfolauncher → bin/dfolauncher.exe。
//     必须有它：会话编排、内层 PVF 生成、存储初始化都由这个 CLI 承担（玩家机器上没有 Python）。
//  3. 收尾：只清 tools/gopath/gocache（纯构建缓存）；tools/gopath/pkg/mod 是依赖本体，
//     留着下次编译才能离线进行，绝不删。**编译失败时也清一次**（见 cleanupAfterFailure）：
//     失败的重编同样会写下几百 MB ~ 1 GB 的可再生中间产物。
//
// 动手前的两道闸（都是为了"别让玩家等几分钟才看到一句看不懂的报错"）：
//
//   - 源码里缺 cmd/wireprobe 或 cmd/dfolauncher（2026-10-05 实测：发布仓库的 server-src 包
//     就不含 cmd/dfolauncher）→ 立刻报"缺哪个目录、该重取哪个包"；
//   - 三个目标文件（候选版 / PVF 直读程序 / 编排 CLI）里有正在被占用的 → 报"先停止游戏"。
//
// 前置条件：Ensure 已经跑过（编译环境齐备）。没齐时**明确报错**，不会偷偷去下载 ——
// 这样"下载"与"编译"两件事在日志里永远是分开的两段，玩家与排查者都能看清是谁在花时间。
func Build(ctx context.Context, root string, log *logbus.Bus) (Result, error) {
	var res Result
	if root == "" {
		return res, fmt.Errorf("尚未找到整合包目录（需包含 server 与 tools 文件夹），无法从源码编译")
	}
	if ctx == nil {
		ctx = context.Background()
	}
	iv := Probe(root)
	if !iv.Ready() {
		download, _, _ := Estimate(root)
		return res, fmt.Errorf("编译环境还没备齐，不能从源码编译：%s\n"+
			"  先执行「准备编译环境」（命令行 `--build-server=ensure`；界面上的对应按钮），"+
			"它会按发布仓库的依赖清单取回缺的包（下载约 %d MB）。这一步只下载，不编译。",
			iv.MissingText(), download)
	}

	// 目标文件正在被占用时 Windows 不允许覆盖写：编译要跑几分钟，等它跑到最后才报
	// "Access is denied" 对玩家毫无帮助 —— 提前拦下来并说清该怎么办。
	for _, target := range []string{ServerExePath(root), CLIExePath(root), CandidateExePath(root)} {
		if err := writable(target); err != nil {
			return res, fmt.Errorf("目标程序正在被占用，无法覆盖：%s（%v）\n"+
				"  常见原因：游戏正在运行（服务端程序就是这份源码的产物），或该文件被设为只读。\n"+
				"  下一步：先点「停止游戏」把环境停干净，再重试。", target, err)
		}
	}

	ctx, cancel := context.WithTimeout(ctx, BuildTimeout)
	defer cancel()

	// 源码里必须先有这两个命令目录。为什么不等到 go 报错：缺目录时 go 只说一句
	// "stat …\cmd\dfolauncher: directory not found"，玩家看不出是"包太旧"还是"代码坏了"。
	// 2026-10-05 真机实测：发布仓库的 server-src 包（910 个文件）**不含 cmd/dfolauncher**，
	// 所以这条检查在真实环境里是会命中的，报错必须点明该重取哪个包。
	if err := requireCommands(root); err != nil {
		return res, err
	}

	start := time.Now()
	logf(log, "开始从源码编译服务端（服务端程序 %s + 编排 CLI %s）…",
		filepath.ToSlash(serverbuild.PVFDefaultRel), "bin/dfolauncher.exe")
	// goOut 收两颗 go 的逐行输出：失败之后的自修复（selfHealAfterFailure）靠它判断
	// "这次是哪种失败、哪份文件该退场"。日志面板另有 [go] 行，两者互不影响。
	var goOut bytes.Buffer
	buildErr := compileBoth(ctx, root, log, &res, &goOut)
	if buildErr != nil {
		// 编译失败 → 先做一次**可证明的**自修复（删掉该退场的文件），成功了就自动重编一次。
		// 为什么值得多编一次：这些都是"盘上的文件把编译绊住了"这一类失败（本地补齐件与上游
		// 重复定义、上一次跑了一半留下的半成品），删掉之后同一份源码本来就该编得过；
		// 不重编的话玩家还得自己再点一次（而多数玩家并不知道要点第二次）。
		if healed := selfHealAfterFailure(root, log, goOut.String()); healed {
			log.Warn("编译失败：已按自修复规则撤掉/清掉上面点名的文件，正在自动重编一次…")
			goOut.Reset()
			buildErr = compileBoth(ctx, root, log, &res, &goOut)
			if buildErr != nil {
				buildErr = fmt.Errorf("%w\n  已按自修复规则撤掉/清掉该退场的文件后重编一次，仍然失败；"+
					"原因见上方 [go] 开头的日志行", buildErr)
			}
		}
	}
	res.ElapsedMS = time.Since(start).Milliseconds()
	if buildErr != nil {
		// 失败也要把构建缓存收掉（见 cleanupAfterFailure）；返回给玩家的仍是编译错误本身。
		cleanupAfterFailure(root, log)
		return res, buildErr
	}

	// 两个产物都必须真的在盘上且非空 —— "命令返回 0 但没写出东西"必须当失败报。
	for _, item := range []struct {
		path string
		size *int64
		what string
	}{
		{res.ServerExe, &res.ServerBytes, "服务端程序"},
		{res.CLIExe, &res.CLIBytes, "会话编排 CLI"},
	} {
		st, statErr := os.Stat(item.path)
		if statErr != nil || st.IsDir() || st.Size() == 0 {
			cleanupAfterFailure(root, log)
			return res, fmt.Errorf("%s 编译后没有产物：%s（%v）", item.what, item.path, statErr)
		}
		*item.size = st.Size()
	}

	// 收尾：只清构建缓存。serverbuild.Build 成功时自己也清过一次（幂等），这里再清一次是为了
	// 把编译编排 CLI 那一步产生的那部分一并收掉，并给出一个可回报的释放量。
	res.CacheFreedBytes = cacheclean.CleanBuildCache(root)
	okf(log, "从源码编译完成：耗时 %.1f 秒；服务端程序 %s（%s）；编排 CLI %s（%s）",
		float64(res.ElapsedMS)/1000, filepath.Base(res.ServerExe), cacheclean.HumanMB(res.ServerBytes),
		filepath.Base(res.CLIExe), cacheclean.HumanMB(res.CLIBytes))
	if res.CacheFreedBytes > 0 {
		logf(log, "已清理本次编译的构建缓存：释放 %s（tools/gopath/pkg/mod 依赖缓存保留，下次编译可离线）",
			cacheclean.HumanMB(res.CacheFreedBytes))
	} else {
		logf(log, "本次编译没有留下构建缓存（tools/gopath/pkg/mod 依赖缓存保留，下次编译可离线）")
	}
	return res, nil
}

// requiredCommands 是从源码编译必须存在的两个命令目录（相对服务端模块根）。
//
// 两者都不可省：服务端程序是这份源码的产物本体，会话编排 CLI 负责起停环境、
// 生成内层 PVF、初始化存储（玩家机器上没有 Python，全靠它）。
var requiredCommands = []struct{ dir, what string }{
	{"cmd/wireprobe", "服务端程序"},
	{"cmd/dfolauncher", "会话编排 CLI"},
}

// requireCommands 在动手前确认两个命令的源码都在盘上，缺则给出可执行的报错。
func requireCommands(root string) error {
	var missing []string
	for _, cmd := range requiredCommands {
		if !isDir(filepath.Join(ModuleDir(root), filepath.FromSlash(cmd.dir))) {
			missing = append(missing, cmd.dir+"（"+cmd.what+"）")
		}
	}
	if len(missing) == 0 {
		return nil
	}
	return fmt.Errorf("服务端源码里缺少必须的源码目录：%s\n"+
		"  从源码编译要同时产出服务端程序与会话编排 CLI，缺一个都编不出完整启动链。\n"+
		"  原因多半是盘上的 server-src 包不完整或太旧（2026-10-05 实测：发布仓库的 server-src 包不含 cmd/dfolauncher）。\n"+
		"  下一步：① 先执行 `--build-server=ensure` 按发布仓库的依赖清单重取服务端源码；"+
		"② 或把完整源码放到 %s 后重试。", strings.Join(missing, "、"), ModuleDir(root))
}

// compileBoth 依次编出两个目标，把结果写进 res；任一步失败立即返回。
//
// goOut（可为 nil）收两颗 go 的逐行输出：调用方在失败之后要用它做自修复判定。
//
// 服务端程序走既有的 serverbuild（先编候选版，再显式发布成 PVF 直读默认程序）；
// 编排 CLI 用同一套包内环境编，落点与启动链实际会去取的那份（bin/dfolauncher.exe）一致。
func compileBoth(ctx context.Context, root string, log *logbus.Bus, res *Result, goOut *bytes.Buffer) error {
	candidate, err := serverbuild.Build(ctx, root, log, goOut)
	if err != nil {
		errf(log, "编译服务端程序失败：%v", err)
		return fmt.Errorf("编译服务端程序失败：%w%s", err, compileHint(err))
	}
	if err := serverbuild.PublishPVFDefault(root, log); err != nil {
		errf(log, "服务端程序已编出（%s），但发布成 %s 失败：%v",
			candidate, filepath.ToSlash(serverbuild.PVFDefaultRel), err)
		return fmt.Errorf("服务端程序已编出（%s），但发布成 %s 失败：%w",
			candidate, filepath.ToSlash(serverbuild.PVFDefaultRel), err)
	}
	res.CandidateExe = candidate
	res.ServerExe = ServerExePath(root)
	// 先把已完成的这一步的产物大小记下来：后一步失败时，报错能如实说"服务端程序已经编好并发布了"。
	if st, statErr := os.Stat(res.ServerExe); statErr == nil && !st.IsDir() {
		res.ServerBytes = st.Size()
	}

	logf(log, "正在编译服务端编排 CLI（./cmd/dfolauncher → bin/dfolauncher.exe）…")
	res.CLIExe = CLIExePath(root)
	if err := runGo(ctx, root, log, goOut, "build", "-trimpath", "-o", res.CLIExe, "./cmd/dfolauncher"); err != nil {
		errf(log, "编译服务端编排 CLI 失败：%v", err)
		if res.ServerBytes > 0 {
			return fmt.Errorf("服务端程序已编出并发布：%s（%s）；编译服务端编排 CLI 失败：%w%s",
				res.ServerExe, cacheclean.HumanMB(res.ServerBytes), err, compileHint(err))
		}
		return fmt.Errorf("编译服务端编排 CLI 失败：%w%s", err, compileHint(err))
	}
	return nil
}

// cleanupAfterFailure 在编译失败时也把构建缓存收掉。
//
// 为什么失败也要清（与"编译成功后清理"不冲突，是它的加强）：构建缓存是纯可再生的中间产物
// （用户规则 2026-10-04"用后即清"），一次失败的重编可能已经写下几百 MB ~ 1 GB；留在玩家整合包里
// 只会白占空间，而清掉不影响任何可复现的东西（依赖模块缓存 tools/gopath/pkg/mod 一律保留）。
// 清理本身失败不改变返回给玩家的原始错误。
func cleanupAfterFailure(root string, log *logbus.Bus) {
	if freed := cacheclean.CleanBuildCache(root); freed > 0 {
		warnf(log, "编译未完成，已清理本次产生的构建缓存：释放 %s（依赖缓存保留）", cacheclean.HumanMB(freed))
	}
}

// compileHint 给编译失败补一句"去哪儿看原因"。
//
// go 的报错本身在日志里是 [go] 开头的多行输出（类型错误、缺依赖等），而返回给界面/命令行的
// 只有最后一行的 exit status；不点明这一点，玩家会以为"日志里什么都没说"。
func compileHint(err error) string {
	if err == nil {
		return ""
	}
	return "\n  编译器输出的具体原因在上方 [go] 开头的日志行里（类型错误 / 缺依赖 / 语法错误）。"
}

// writable 报告这个路径现在能不能被覆盖写：不存在 = 能；打不开 = 不能（被占用或只读）。
//
// 判据是"以读写方式打开"：运行中的 exe 的映像节不允许写入，打开必然失败；而**不存在的文件**
// 恰恰是可以创建的，所以不能把"打开失败"一律当问题。返回的 error 直接进玩家的报错文案。
func writable(p string) error {
	f, err := os.OpenFile(p, os.O_RDWR, 0)
	if err == nil {
		return f.Close()
	}
	if os.IsNotExist(err) {
		return nil
	}
	return err
}
