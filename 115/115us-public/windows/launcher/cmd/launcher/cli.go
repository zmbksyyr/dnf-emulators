package main

// CLI mode for the launcher.
//
// The orchestration is already Go (internal/run, internal/storeboot, internal/serverbuild),
// so exposing it to scripts is what lets the repository's .cmd entry points stop needing a
// Python runtime. Kept separate from the GUI path on purpose: any flag this file does not
// recognise makes tryCLI decline, and the interface starts exactly as before.

import (
	"bytes"
	"context"
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"os"
	"os/signal"
	"path/filepath"
	"strings"
	"time"

	"dfolauncher/internal/buildenv"
	"dfolauncher/internal/check"
	"dfolauncher/internal/cli"
	"dfolauncher/internal/config"
	"dfolauncher/internal/embedded"
	"dfolauncher/internal/logbus"
	"dfolauncher/internal/modkit"
	"dfolauncher/internal/packroot"
	"dfolauncher/internal/playersim"
	"dfolauncher/internal/prebuilt"
	"dfolauncher/internal/resources"
	"dfolauncher/internal/run"
	"dfolauncher/internal/selfupdate"
	"dfolauncher/internal/serverbuild"
)

const cliUsage = `DFO 115US launcher (CLI)

  --root <路径>                显式指定整合包目录（自检、验收与脚本用；也可写 --root=<路径>）。
                               不写这条时包根 = **启动器 exe 所在目录** —— 启动器不再去找别的
                               整合包（2026-10-05 业主决策），也不会用"上次记住的目录"。
  --check                      只读自检：检查依赖与配置，不启动任何东西（含当前存储档位）
  --selfcheck                  玩家可见的逐项自检（版本 / 受管资源 vs 资源清单 / 内置资源 / 客户端三件套 /
                               存储档 / 编排 CLI / 内层 PVF / 老旧资源清理），逐项 PASS/FAIL；
                               受管资源缺失或被改坏时按源链自动修复（有 FAIL 时退出码 1）。
  --self-update                一键端内自更新：更新启动器自身 exe（下载 → sha256 → 原子替换，
                               旧 exe 备份）+ 更新受管资源 + 清理老旧资源。
  --release-embedded           把**内置在 exe 里**的服务端配置（configs/**）与网关探针文件
                               （cmd/wireprobe/testdata/**）按需释放到包根，打印明细后退出。
                               只写缺失的文件，绝不覆盖已存在的；什么都不启动（脚本/验收用）。
  --playersim[=<用例>]         「从零拉取」自检：把启动器自己当成被测对象，在当前目录上跑
                                "缺什么就从发布源补什么"那条链路并打印报告（不启动任何东西）。
                                用例：empty（缺省）| offline | no-network | bad-primary。
                                正常用法是用 cmd\playersim —— 它会先造一个干净目录（里面只放
                                启动器 exe）再让这份 exe 自己跑；直接在这里跑只适合排查。
  --source-build               开发者动作：用本机 Go 工具链把当前源码编成候选程序，再按下面的模式启动
                               （**只在这一条显式动作里会编译**；正常启动链一律用发布仓库的预编译程序）
  --build-server[=阶段]        从源码编译服务端（**显式动作，什么都不启动**）：先按发布仓库的依赖清单
                               把缺的编译环境取回来（下载约 141 MB），再编出服务端程序
                               （bin/wireprobe-pvf.exe）与会话编排 CLI（bin/dfolauncher.exe）。
                               阶段：build（缺省，取包 + 编译）| ensure（只取包，不编译）| estimate（只估算）
                               说明：不写这条开关时，启动器不会下载也不会编译任何东西。
  --server-only                只起服务端（网关），不起客户端
  --launch, --interactive      完整启动（默认）
  -h, --help                   显示本帮助

不带参数启动图形界面；无法识别的参数同样交给图形界面处理。
`

func printCLIUsage() { fmt.Print(cliUsage) }

// tryCLI runs the command line form.
func tryCLI(args []string) (int, bool) {
	// 「从零拉取」自检（业主 2026-10-05：exe 要在干净机器上把服务端拉下来）。
	// 放在 cli.Parse **之前**：它不是启动动作，而是"把启动器自己当被测对象"的独立入口；
	// 且 Parse 对不认识的开关一律交回图形界面 —— 那会在自动化门禁里弹出一个永不退出的窗口。
	if code, handled := tryPlayersim(args); handled {
		return code, true
	}
	options := cli.Parse(args)
	if !options.Handled {
		return 0, false
	}
	if options.ShowHelp {
		printCLIUsage()
		return 0, true
	}
	mode := options.Mode
	checkOnly, sourceBuild := options.CheckOnly, options.SourceBuild

	root := repoRoot()
	log := logbus.New(500)
	defer log.Close()
	log.SetSink(func(line logbus.Line) {
		if line.Level == "info" {
			fmt.Println(line.Text)
			return
		}
		fmt.Printf("[%s] %s\n", line.Level, line.Text)
	})
	// 第一行就说清这次用的是哪个包根（与界面同一条口径）；随后是可写性检查 —— 不可写要当场
	// 明确报错并给可执行出路，绝不静默改用别的目录。
	log.Info("%s", chosenRoot().root.LogLine())
	if err := packroot.CheckWritable(root); err != nil {
		fmt.Fprintln(os.Stderr, err)
		return 1, true
	}
	ctx := context.Background()

	// --build-server[=estimate|ensure|build]：**显式**的"从源码编译"动作（业主 2026-10-05 要求
	// "exe 要拥有编译能力"，但默认绝不编译）。
	//
	// 与 --source-build 的关系：--source-build 保留原语义（假定包内 Go 与依赖缓存已在盘上，
	// 直接编候选版程序，编完按模式启动）；这条新动作是"先按需把编译环境备齐，再编两个目标
	// （服务端程序 + 编排 CLI），什么都不启动"。两者的实现都在 internal/buildenv / internal/serverbuild，
	// 这里只做参数到实现的薄接线与退出码。
	if options.BuildServer != "" {
		return buildenv.RunCLI(ctx, root, options.BuildServer, log, os.Stdout), true
	}

	// --release-embedded：只把内置内容铺到包根，不做别的（脚本与验收的确定性入口）。
	//
	// 放在这里（而不是更早）：包根与"可写"都已经确认过，释放失败才能给出可执行的报错。
	if options.ReleaseEmbedded {
		return releaseEmbeddedCLI(root, log), true
	}

	// --selfcheck：玩家可见的自检（与界面「更新」页同一个入口的后端），逐项 PASS/FAIL。
	if options.SelfCheck {
		return selfCheckCLI(root, log), true
	}

	// --self-update：一键端内自更新（启动器自身 exe + 受管资源 + 老旧资源清理）。
	if options.SelfUpdate {
		return selfUpdateCLI(ctx, root, log), true
	}

	if checkOnly {
		// 存档是自检结论的一部分（它是哪个库文件），先说清楚再看下面的明细。
		fmt.Println("存档：" + config.DescribeStorageRoute(root))
		result := check.Run(check.Options{RepoRoot: root}, log, func(item check.Item) {
			fmt.Printf("  %-7s %-26s %s\n", item.Level, item.Name, item.Value)
		})
		fmt.Printf("自检完成：%d 项错误，%d 项警告（共 %d 项）\n", result.Error, result.Warn, len(result.Items))
		if result.Error > 0 {
			return 1, true
		}
		return 0, true
	}

	if sourceBuild {
		binary, err := serverbuild.Build(ctx, root, log)
		if err != nil {
			fmt.Fprintf(os.Stderr, "源码构建失败：%v\n", err)
			return 1, true
		}
		if binary != "" {
			fmt.Println("已构建候选程序：", binary)
		}
	}
	if mode == "" {
		mode = "interactive"
	}

	// 启动之前先把"预编译服务端程序套件"备齐（与界面同一条链路）：
	// ① 内置的 configs/** 与 cmd/wireprobe/testdata/** 按需释放到包根；
	// ② 缺服务端程序 / 编排 CLI 就按发布清单取回（唯一源；取不到就如实报错）；
	// ③ 受管资源校验（过期就备份+替换）与老旧资源清理。
	//
	// 为什么必须有这一步（2026-10-05 现场）：`.cmd` 入口与 `--server-only` 都走这条 CLI 路径，
	// 而这条路径以前**只**在图形界面里做过补齐 —— 于是"空目录 + 一个 exe"用命令行启动时
	// 直接报"缺少服务端 Go 编排 CLI"，明明界面点一下就能自己补上。
	if ready, _, ensureErr := ensurePrebuiltServer(root, log, nil, "命令行启动前检查"); ensureErr != nil {
		fmt.Fprintf(os.Stderr, "启动失败：%v\n", ensureErr)
		return 1, true
	} else if !ready {
		fmt.Fprintln(os.Stderr, "启动失败：预编译服务端程序套件没有就位（详见上面的日志）")
		return 1, true
	}

	// 程序 ⇄ 配置守卫（2026-10-06 现场 01:54，与图形界面 game.start 同一条判据）：
	// .cmd 入口（启动游戏 / 启动服务端 / 启动游戏-奥德赛）走的就是这条 CLI 路径，会话编排程序
	// 在加载 configs/pvf-default.json 时不认识某些键就会直接退出 —— 在这里挡下并说清处置方向。
	//
	// 2026-10-06 业主决策（原话）：「不需要（打开启动器时静默自愈），只需要在有问题的时候提示玩家，
	// 然后给出修复或取消按钮即可」—— 图形界面那条路（game.start）把决定交给玩家（弹「修复 / 取消」）；
	// **命令行弹不出任何对话框**，也没有"修复"这个动作可以问，所以这一档保持"拒绝 + 把同一条处置
	// 原样打印出来"，并明确告诉玩家去图形界面点「修复」（那里才有那两个按钮）。
	// 这条路上**一个字节都不写**：修复只由界面的「修复」按钮触发（server.pairRepair）。
	if m := check.PairCheck(root); m != nil {
		fmt.Fprintln(os.Stderr, "启动失败：启动配置与服务端程序不匹配 —— 命令行不能弹「修复 / 取消」对话框，故本次不启动。"+
			"在启动器界面上点「开始游戏」会出现「修复 / 取消」两个按钮，点「修复」即可按发布源修好它（换前先备份）。")
		fmt.Fprintln(os.Stderr, "（修好之前，会话编排程序在加载这份配置时会直接退出 —— 现场就是 exit status 1。）")
		fmt.Fprintf(os.Stderr, "%v\n", m.Err)
		return 1, true
	}

	session := run.New(root, log, func(phase run.Phase, detail string) {
		fmt.Printf("[%s] %s\n", phase, detail)
	})
	// The build above produced the candidate; this makes it the program that runs.
	session.SourceBuild = sourceBuild
	// Lua 奖励规则脚本目录：与图形界面（game.start）同一口径，把权威地址注入服务端进程
	// （DFO_REWARD_SCRIPTS_DIR=<启动器根>/mods），服务端不必按相对路径猜。
	session.Env = append(session.Env, modkit.RewardScriptsEnv(root))
	if err := session.Start(mode); err != nil {
		fmt.Fprintf(os.Stderr, "启动失败：%v\n", err)
		return 1, true
	}
	fmt.Println("已启动，按 Ctrl+C 结束会话。")

	// Stay alive for as long as the session is: a .cmd entry point expects this process to BE
	// the session's lifetime, and Ctrl+C must run the same shutdown the interface's stop
	// button does.
	//
	// 启动失败（PhaseError）必须**退出**而不是继续等：它同样"不再有会话在跑"，而
	// Session.Active() 把 PhaseError 也算作"有任务"，照它等下去这条 CLI 永不返回 ——
	// .cmd 入口会挂在那里，自动化与玩家都拿不到退出码（2026-10-05 实测：
	// --server-only 起网关失败后进程一直不退出，只能手动杀掉）。
	interrupt := make(chan os.Signal, 1)
	signal.Notify(interrupt, os.Interrupt)
	ticker := time.NewTicker(500 * time.Millisecond)
	defer ticker.Stop()
	for {
		select {
		case <-interrupt:
			fmt.Println("正在结束会话…")
			session.StopBlocking()
			return 0, true
		case <-ticker.C:
			phase, detail := session.Status()
			switch phase {
			case run.PhaseError:
				fmt.Fprintf(os.Stderr, "会话未启动成功：%s\n", detail)
				return 1, true
			case run.PhaseIdle:
				fmt.Println("会话已结束。")
				return 0, true
			}
		}
	}
}

// selfCheckCLI 执行 `--selfcheck`：逐项列出并给 PASS/FAIL（界面「更新」页读的是同一套结论）。
//
// 覆盖面（与业主口径逐条对应）：
//
//	① 启动器版本与产物哈希（version.json 双 match）；
//	② 受管资源 vs 清单（size + sha256）—— 有缺失/被改坏就按源链**自动修**，修完复报；
//	③ 内置资源与本地是否一致（只读；不一致时说明"释放只写缺失、不改已存在"）；
//	④ 客户端三件套；⑤ 存储档；⑥ 编排 CLI 自述支持 launch；⑦ 内层 PVF 是否需生成；
//	⑧ 老旧资源清理结果。
//
// 退出码：0 = 全部 PASS；1 = 有 FAIL（可直接被脚本/CI 判读）。
func selfCheckCLI(root string, log *logbus.Bus) int {
	if root == "" {
		fmt.Fprintln(os.Stderr, "无法确定整合包目录")
		return 1
	}
	fails := 0
	line := func(ok bool, name, detail string) {
		mark := "PASS"
		if !ok {
			mark = "FAIL"
			fails++
		}
		fmt.Printf("[%s] %-28s %s\n", mark, name, detail)
	}

	fmt.Printf("启动器自检：%s\n", root)
	// ① 版本与产物哈希。版本来自 资源清单.json（打包时抄自 exe VERSIONINFO）或包内 version.json。
	ver, size, sha := selfVersion(root)
	exe, exeErr := os.Executable()
	ownSha, ownSize := "", int64(0)
	if exeErr == nil {
		if raw, readErr := os.ReadFile(exe); readErr == nil {
			sum := sha256.Sum256(raw)
			ownSha, ownSize = hex.EncodeToString(sum[:]), int64(len(raw))
		}
	}
	switch {
	case ver == "":
		line(false, "启动器版本", "包内没有可读的版本（资源清单.json 的 version 与 version.json 都缺）")
	case sha == "":
		// 纯 zip 分发包就是这样：版本由资源清单给出，包内没有 version.json ⇒ 没有可比对的哈希。
		line(true, "启动器版本", ver+"（版本取自包内资源清单 / exe VERSIONINFO；本包无 version.json，不做哈希核对）")
	case ownSha == "":
		line(false, "启动器版本", ver+"（读不到当前 exe，无法核对 size/sha256）")
	case ownSha == sha && ownSize == size:
		line(true, "启动器版本", ver+"（size/sha256 与 version.json 一致）")
	default:
		line(false, "启动器版本", fmt.Sprintf("%s：当前 exe sha %s… 与 version.json 的 %s… 不一致", ver, short(ownSha), short(sha)))
	}

	// ② 受管资源 vs 清单（有问题的自动修）。
	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Minute)
	defer cancel()
	rep, auditErr := resources.AuditAndRepair(ctx, root, log)
	if auditErr != nil {
		line(false, "受管资源 vs 清单", "核对/修复失败："+auditErr.Error())
	} else if rep.Total == 0 {
		line(true, "受管资源 vs 清单", "包内没有资源清单（非 zip 路线）；由启动时的受管资源校验负责")
	} else {
		line(rep.OK(), "受管资源 vs 清单", rep.Verdict()+"；修复 "+fmt.Sprint(len(rep.Repaired))+" 项"+
			map[bool]string{true: "，旧件已备份到 "+rep.BackupDir, false: ""}[rep.BackupDir != ""])
	}

	// ③ 内置资源与本地是否一致（只读）。
	if drift := embedded.Drift(root); len(drift) == 0 {
		line(true, "内置资源与本地一致", fmt.Sprintf("内置 %d 个文件，盘上逐字节相同", embedded.Count()))
	} else {
		// 不一致不一定是错：释放只写缺失、绝不覆盖玩家改过的文件。启动日志为这一类只打一行汇总
		// （业主 2026-10-13 定口径：内置快照冻在 exe 里，盘上那份跟着服务端源码走，逐文件刷屏永远
		// 追不平），**逐份点名与"该刷的是快照"这句就落在这条显式动作里** —— 自检才是它该待的地方。
		line(true, "内置资源与本地一致", fmt.Sprintf("内置 %d 个文件，其中 %d 个与盘上不同（释放只写缺失、不覆盖已存在；内置那份抄自服务端 %s，要以盘上为准就刷新 internal/embedded/files 与 manifest.go 的哈希后重发）：%s",
			embedded.Count(), len(drift), embedded.SourceBaseline, strings.Join(drift, "、")))
	}

	// ④⑤⑥⑦ 复用既有体检（客户端三件套 / 存储档 / 编排 CLI / 内层 PVF 都在里面）。
	res := check.Run(check.Options{RepoRoot: root}, nil, func(item check.Item) {
		fmt.Printf("       · %-7s %-24s %s\n", item.Level, item.Name, item.Value)
	})
	line(res.Error == 0, "环境体检（客户端/存储/编排 CLI/内层 PVF）",
		fmt.Sprintf("%d 正常 / %d 警告 / %d 错误", res.OK, res.Warn, res.Error))

	// ⑧ 老旧资源清理。
	clean := prebuilt.CleanupStale(root, log)
	line(true, "老旧资源清理", fmt.Sprintf("清掉 %d 项，释放 %s（保留最近一次会话与最近 3 份备份）",
		len(clean.Removed), resources.HumanMB(clean.Freed)))

	fmt.Printf("结论：%s（FAIL %d 项）\n", map[bool]string{true: "PASS", false: "FAIL"}[fails == 0], fails)
	if fails > 0 {
		return 1
	}
	return 0
}

// selfUpdateCLI 执行 `--self-update`：一键端内自更新 = 启动器自身 exe + 受管资源 + 老旧资源清理。
//
// 顺序刻意如此：先把自身 exe 换新（换完仍可继续跑本进程，替换在下次启动生效/由 selfupdate 决定），
// 再按新版本核对资源，最后清理。
func selfUpdateCLI(ctx context.Context, root string, log *logbus.Bus) int {
	say := func(format string, args ...any) { fmt.Printf(format+"\n", args...) }
	if err := runSelfUpdate(ctx, root, log, say); err != nil {
		fmt.Fprintf(os.Stderr, "[FAIL] %v\n", err)
		return 1
	}
	return 0
}

// runSelfUpdate 是"一键端内自更新"的实体：启动器自身 exe + 受管资源 + 老旧资源清理。
//
// 命令行（--self-update）与界面（更新页「检查并更新」）共用这一个实现 ——
// 两条路只差"话说到哪儿去"（say 回调），绝不各写一套。
func runSelfUpdate(ctx context.Context, root string, log *logbus.Bus, say func(string, ...any)) error {
	if root == "" {
		return fmt.Errorf("无法确定整合包目录")
	}
	exe, err := os.Executable()
	if err != nil {
		return fmt.Errorf("取不到当前 exe 路径：%w", err)
	}
	ver, _, _ := selfVersion(root)
	if ver == "" {
		ver = "0.0.0"
	}
	endpoint, branch, enabled := config.UpdateSource(root)
	if !enabled {
		say("启动器自更新已关闭（launcher.settings.json 的 selfupdate.enabled=false）；跳过自身更新，只核对资源")
	} else {
		say("检查启动器自身更新：%s · %s（当前 %s）…", endpoint, branch, ver)
		status, checkErr := selfupdate.Check(ctx, endpoint, branch, ver)
		if checkErr != nil {
			return fmt.Errorf("检查启动器更新：%w", checkErr)
		}
		switch {
		case !status.HasUpdate:
			say("[PASS] 启动器已是最新（当前 %s，远端 %s）", status.Current, status.Latest)
		default:
			say("发现新版本 %s（当前 %s，%.1f MB），开始下载并原子替换…", status.Latest, status.Current, float64(status.Size)/(1024*1024))
			lastPercent := -1
			if applyErr := selfupdate.Apply(ctx, endpoint, branch, status.Manifest, exe,
				func(done, total int64) {
					if total <= 0 {
						return
					}
					if percent := int(done * 100 / total); percent != lastPercent && percent%10 == 0 {
						lastPercent = percent
						say("  下载中 %d%%", percent)
					}
				}); applyErr != nil {
				return fmt.Errorf("启动器自身更新失败：%w", applyErr)
			}
			say("[PASS] 启动器已更新（旧 exe 已备份为同目录下的 .old 临时件，下次启动自动清理）")
		}
	}
	rep, repErr := prebuilt.VerifyResources(root, log)
	if repErr != nil {
		return fmt.Errorf("受管资源校验：%w", repErr)
	}
	say("[PASS] 受管资源：%s（备份目录 %s）", rep.Detail(), dashIfEmpty(rep.BackupDir))
	clean := prebuilt.CleanupStale(root, log)
	say("[PASS] 老旧资源清理：清掉 %d 项，释放 %s", len(clean.Removed), resources.HumanMB(clean.Freed))
	say("一键端内自更新完成。")
	return nil
}

// selfVersion 读"这份包自述的启动器版本"与产物 size/sha256。
//
// 真源优先级（业主 2026-10-05 口径：**别依赖 115 仓库里的 version.json**）：
//  1. 包内 `资源清单.json` 的 version —— 打包时从**启动器 exe 自己的 VERSIONINFO** 抄下来
//     （见 build-publish.ps1 第 5.5 步），所以纯 zip 包解出来也有版本；
//  2. 包根 `version.json` —— 自更新路线（启动器仓库那份清单）与老包用；
//  3. 都没有 → 空串，调用方按"无法核对"处理。
func selfVersion(root string) (version string, size int64, sha string) {
	if m, ok, err := resources.LoadManifest(root); err == nil && ok {
		version = strings.TrimSpace(m.Version)
	}
	raw, err := os.ReadFile(filepath.Join(root, "version.json"))
	if err != nil {
		return version, 0, ""
	}
	var doc struct {
		Version   string `json:"version"`
		ExeSize   int64  `json:"exe_size"`
		ExeSHA256 string `json:"exe_sha256"`
	}
	if err := json.Unmarshal(bytes.TrimPrefix(raw, []byte{0xEF, 0xBB, 0xBF}), &doc); err != nil {
		return version, 0, ""
	}
	if strings.TrimSpace(doc.Version) != "" {
		version = doc.Version
	}
	return version, doc.ExeSize, strings.ToLower(doc.ExeSHA256)
}

func short(sum string) string {
	if len(sum) > 12 {
		return sum[:12]
	}
	return sum
}

func dashIfEmpty(s string) string {
	if strings.TrimSpace(s) == "" {
		return "（本次无替换，未产生备份）"
	}
	return s
}

// releaseEmbeddedCLI 执行 `--release-embedded`：把内置的服务端配置与网关探针文件按需释放到包根。
//
// 退出码：0 成功（含"全部已存在、一个字节都没写"）；1 有文件释放失败（磁盘满 / 被安全软件拦）。
//
// 打印的是**明细**而不是一句话：验收要能逐条核对"释放了哪些、哪些因为已存在而保持原样"。
func releaseEmbeddedCLI(root string, log *logbus.Bus) int {
	if root == "" {
		fmt.Fprintln(os.Stderr, "无法确定整合包目录，无法释放内置内容")
		return 1
	}
	res, err := embedded.Release(filepath.Join(root, embedded.RelUnderPackRoot))
	if err != nil {
		fmt.Fprintf(os.Stderr, "释放内置内容失败：%v\n", err)
		return 1
	}
	fmt.Printf("内置内容（%d 个文件，%.1f MB）→ %s\n",
		embedded.Count(), float64(embedded.TotalBytes())/(1024*1024),
		filepath.Join(root, embedded.RelUnderPackRoot))
	fmt.Printf("本次新写：%d 个；已存在且一致：%d 个；已存在且不同（保持现有文件）：%d 个；失败：%d 个\n",
		len(res.Created), len(res.Identical), len(res.SkippedExisting), len(res.Failed))
	for _, rel := range res.Created {
		fmt.Printf("  [写入]     server/%s\n", rel)
	}
	for _, rel := range res.SkippedExisting {
		// 这里是**显式动作**，逐文件明细就是它存在的理由（启动路径只打一行汇总，见
		// internal/prebuilt.releaseEmbeddedInto）；两处说法一致靠同一个 SkippedExistingNote。
		note := embedded.SkippedExistingNote()
		fmt.Printf("  [保持原样] server/%s（与内置版本不同，未覆盖；%s）\n", rel, note)
		log.Warn("已存在且与内置版本不同，保持现有文件：server/%s（%s）", rel, note)
	}
	for _, failure := range res.Failed {
		fmt.Fprintf(os.Stderr, "  [失败]     server/%s：%v\n", failure.Path, failure.Err)
	}
	if len(res.Failed) > 0 {
		return 1
	}
	return 0
}

// tryPlayersim 处理 `--playersim[=<用例>]`：在**当前包根**上跑一个「从零拉取」用例。
//
// 为什么要有这一个入口（业主 2026-10-05："分享后大家就不行，我怎么可以测试"）：
// 正常用法是 `cmd\playersim`（业主的门禁命令）—— 它先造一个干净目录、里面只放一个启动器 exe，
// 再让**这份 exe 自己**跑（--runner=exe）。这时 exe 是被测对象，必须能理解这个开关。
//
// 与 cmd\playersim 里那条的关系：跑的是同一个 internal/playersim 用例逻辑；区别只在"谁来造环境"。
// 直接在这里输入 --playersim 时环境就是当前包根 —— 已经有服务端的包根上跑 empty 用例会被
// 明确判为"目录不干净"，那不是缺陷，而是这条用例**只能**在干净目录里说明问题。
//
// 环境变量（Gate 与 exe 之间的契约）：
//
//	DFO_ROOT                   被测根目录（Gate 钉死它，避免 exe 找到别的包根）
//	DFO_PLAYERSIM_ALLOW_SETUP=1 允许用例改写被测目录里的发布源设置
//	DFO_PLAYERSIM_OFFLINE_PACK  offline 用例要解的离线包
//	DFO_PLAYERSIM_REPORT       额外把报告写一份到该文件（GUI 子系统下 stdout 可能没人接）
func tryPlayersim(args []string) (int, bool) {
	caseName, handled := playersimArg(args)
	if !handled {
		return 0, false
	}
	value, ok := playersim.ParseCase(caseName)
	if !ok {
		fmt.Fprintf(os.Stderr, "未知用例 %q：只认 %s\n", caseName, strings.Join(playersim.CaseNames(), " / "))
		return 2, true
	}
	root := repoRoot()
	// 与界面/其它 CLI 动作同一条口径：先把"这次用的是哪个包根"打出来（自检报告自己也会印被测目录，
	// 这一行是给"只放一个 exe"那种现场对照用的 —— 它必须是被测目录本身）。
	fmt.Println(chosenRoot().root.LogLine())
	result := playersim.RunScenario(root, playersim.Options{
		Case: value,
		// 只读的铁律：直接在这里跑时，只有自检自己造的目录（df-playersim-*）才允许改写设置。
		AllowSetup:  strings.TrimSpace(os.Getenv("DFO_PLAYERSIM_ALLOW_SETUP")) == "1",
		OfflinePack: strings.TrimSpace(os.Getenv("DFO_PLAYERSIM_OFFLINE_PACK")),
		// 补齐用 prebuilt.Ensure：它正是启动器"打开时静默准备"那一节（startupPrepared →
		// ensurePrebuiltServer）内部调的函数 —— 同一条链路，只是进度回调接到报告上而不是界面遮罩上。
		Ensure: prebuilt.Ensure,
	})
	fmt.Print(result.Text)
	if path := strings.TrimSpace(os.Getenv("DFO_PLAYERSIM_REPORT")); path != "" {
		if err := os.WriteFile(path, []byte(result.Text), 0o644); err != nil {
			fmt.Fprintf(os.Stderr, "报告写盘失败（%s）：%v\n", path, err)
		}
	}
	return result.ExitCode(), true
}

// playersimArg 从参数里认出 `--playersim` / `--playersim=<用例>`；没有这个开关时 handled=false。
func playersimArg(args []string) (string, bool) {
	for _, a := range args {
		if a == "--playersim" {
			return "", true
		}
		if v, found := strings.CutPrefix(a, "--playersim="); found {
			return v, true
		}
	}
	return "", false
}
