// Command modkit 是多 mod 统一挂载引擎的命令行入口：
//
//	modkit verify    --mod <mod.zip>                          校验组织文件、包内路径与每条 source 的 size/sha256
//	modkit plan      --client <客户端目录> --mod <mod.zip>    求解挂载计划与冲突（只读）
//	modkit install   --client <客户端目录> --mod <mod.zip> [--dry-run]
//	modkit status    --client <客户端目录>
//	modkit uninstall --client <客户端目录> --id <mod-id>      [--dry-run] [--force]
//	modkit layers | migrate | mods（见 modkit help）
//
// 写盘类命令（install / uninstall）要求 --client 指向 DFO 客户端根目录，
// 并且会先检查游戏是否退出；只读的 verify 不需要 --client。
//
// 帮助文案（usageText / modsUsage）与各子命令 FlagSet 的对应关系由
// usage_flags_test.go 机械校验 —— 改一边不改另一边会红。
package main

import (
	"flag"
	"fmt"
	"os"

	"dfolauncher/internal/modkit"
)

func main() {
	if len(os.Args) < 2 {
		usage()
		os.Exit(1)
	}
	var err error
	switch os.Args[1] {
	case "verify":
		err = cmdVerify2(os.Args[2:])
	case "plan":
		err = cmdPlan2(os.Args[2:])
	case "install":
		err = cmdInstall2(os.Args[2:])
	case "status":
		err = cmdStatus(os.Args[2:])
	case "uninstall":
		err = cmdUninstall2(os.Args[2:])
	case "layers":
		err = cmdLayers(os.Args[2:])
	case "migrate":
		err = cmdMigrate(os.Args[2:])
	case "npkdiff":
		err = cmdNPKDiff(os.Args[2:])
	case "mods":
		// 管理器接口：需要自己的退出码（2 = 目标不存在/依赖不满足），
		// 所以直接返回，不走下面的统一错误处理。
		os.Exit(cmdMods(os.Args[2:]))
	case "help", "-h", "--help":
		usage()
	default:
		fmt.Fprintf(os.Stderr, "未知子命令：%s\n\n", os.Args[1])
		usage()
		os.Exit(1)
	}
	if err != nil {
		fmt.Fprintln(os.Stderr, "错误："+err.Error())
		os.Exit(1)
	}
}

func usage() { fmt.Print(usageText()) }

// usageText 是 modkit 的**总帮助文案**（也是唯一的文案真源：usage() 只是打印它）。
//
// 拆成函数是为了可测：TestUsageFlagsMatchFlagSets 会把这份文案里出现的每个 `--flag`
// 抽出来，跟各子命令 FlagSet 里**真正注册**的 flag 对照（见 usage_flags_test.go）。
// 从前文案里的 `--client`（verify）与 `--purge`（uninstall）在实现里根本不存在，
// 用户照着敲只会得到 `flag provided but not defined` —— 那次事故的根源就是
// "文案与 FlagSet 各写各的、没有任何机械对照"。
func usageText() string {
	return `modkit —— 115US 四层 mod 挂载引擎（离线改盘路线）

用法（四层，只接受带组织文件 mod.json 的 zip 包）：
  modkit verify    --mod <mod.zip> [--allow-dir] [--json]
  modkit plan      --client <客户端目录> --mod <mod.zip> --root <启动器根> [--allow-dir]
  modkit install   --client <客户端目录> --mod <mod.zip> --root <启动器根>
                   [--dry-run] [--pwsh <路径>] [--timeout <分钟>] [--skip-verify-build] [--allow-dir]
  modkit uninstall --client <客户端目录> --id <mod-id> --root <启动器根> [--dry-run] [--force]
  modkit status    --client <客户端目录>
  modkit layers    [--json]
                   打印引擎认识的层、服务端钩子点与宿主机操作
  modkit migrate   --mod <旧mod.json> --out <新mod.json>
                   把旧 schema 1 扁平清单转成 schema 2 四层清单
  modkit npkdiff   --old <旧NPK> --new <新NPK> [--out <目录>] [--archive <相对路径>] [--json]
                   算出两个 NPK 的条目级差异（哪些 img 变了），并可选导出
                   npk.entries 清单与条目载荷 —— 大容器不做整份替换的正路
  modkit mods list | enable | disable
                   服务端 mod 的启用/禁用与清单（试 modkit mods help）

mod 包的组织约定（约定即校验）：
  <mod.zip>
    mod.json        组织文件，必须在根，必须 schema 2
    server/         服务端层：Go 包（参与服务端编译）+ hooks 声明
    pvf/            PVF 层：.ps1 脚本与套件
    client/         客户端层：整文件 / EXE 字节补丁
    resource/       资源层：整 NPK 与条目级 .img 覆盖

安全规则：游戏运行时拒绝写入；同目标多 mod 冲突即拒绝；先备份后动盘；
卸载逐字节核对；server 层落地后先做一次静态验证编译，编不过就整体回滚。
详见 docs/modkit.md。
`
}

func emitToStdout(line string) { fmt.Println(line) }

// newFlagSets 是各子命令 FlagSet 的构造器表 —— 与 usageText() 里的文案是**同一份契约的两半**。
//
// 用途有两个：
//  1. 各命令从这张表取自己的 FlagSet（flag 只在这里注册，不再各写一份）；
//  2. usage_flags_test.go 用它把"文案里写了什么"与"flag 真的注册了什么"对齐。
//
// 新增 flag 的正确做法：先在对应构造函数里注册，再同步 usageText() —— 忘了第二步，
// TestUsageFlagsMatchFlagSets 会红。
var newFlagSets = map[string]func() *flag.FlagSet{
	"verify":    newVerifyFlags,
	"plan":      newPlanFlags,
	"install":   newInstallFlags,
	"uninstall": newUninstallFlags,
	"status":    newStatusFlags,
	"layers":    newLayersFlags,
	"migrate":   newMigrateFlags,
	"npkdiff":   newNPKDiffFlags,
}

// 各子命令的 flag 变量。
//
// # 为什么放在包级（而不是命令体里 `fs.String(...)` 现取）
//
// 因为"flag 只注册一次"这条不变量必须**在结构上**成立：构造函数是唯一注册点，
// 命令体只读这些变量。若命令体里再 `fs.String("mod", …)` 一次，flag 包会在运行时
// 直接 panic（`verify flag redefined: mod`）—— 2026-10-07 修 usage/flag 时真实踩到：
// 单测只调构造函数（不经过命令体）所以全绿，手工跑 `modkit verify -h` 才炸。
// 现在这类重复注册在编译期就不可能出现（命令体里没有注册调用），
// 另有 TestSubcommandsUsageSmoke 把"每个子命令真能跑起来"钉住。
var (
	// verify
	verifyMod      *string
	verifyAllowDir *bool
	verifyJSON     *bool
	// plan
	planClient   *string
	planMod      *string
	planRoot     *string
	planAllowDir *bool
	// install
	installClient   *string
	installMod      *string
	installRoot     *string
	installDryRun   *bool
	installPwsh     *string
	installTimeout  *int
	installSkipVfy  *bool
	installAllowDir *bool
	// uninstall
	uninstallClient *string
	uninstallID     *string
	uninstallRoot   *string
	uninstallDryRun *bool
	uninstallForce  *bool
	// status
	statusClient *string
	// layers
	layersJSON *bool
	// migrate
	migrateIn  *string
	migrateOut *string
	// npkdiff
	npkDiffOld     *string
	npkDiffNew     *string
	npkDiffOut     *string
	npkDiffArchive *string
	npkDiffJSON    *bool
)

// newVerifyFlags 是 verify 的 FlagSet。
//
// **没有 `--client`**：四层 verify 只校验包自身的组织文件、包内路径与每条 source 的
// size/sha256，不需要读客户端现场（要连客户端现场一起核的是 plan）。历史上 v1 的
// verify 需要 `--client`，那段实现早已不接线，但文案一直没跟着改。
func newVerifyFlags() *flag.FlagSet {
	fs := flag.NewFlagSet("verify", flag.ExitOnError)
	verifyMod = fs.String("mod", "", "mod 包（.zip，根目录含 mod.json）")
	verifyAllowDir = fs.Bool("allow-dir", false, "允许目录形态的包（开发自测）")
	verifyJSON = fs.Bool("json", false, "以 JSON 输出结果")
	return fs
}

// newPlanFlags 是 plan 的 FlagSet（只读求解挂载计划，不写盘）。
func newPlanFlags() *flag.FlagSet {
	fs := flag.NewFlagSet("plan", flag.ExitOnError)
	planClient = fs.String("client", "", "DFO 客户端根目录（必填）")
	planMod = fs.String("mod", "", "mod 包（.zip，根目录含 mod.json）")
	planRoot = fs.String("root", "", "启动器根或服务端模块根（server 层要用）")
	planAllowDir = fs.Bool("allow-dir", false, "允许目录形态的包（开发自测）")
	return fs
}

// newInstallFlags 是 install 的 FlagSet。
func newInstallFlags() *flag.FlagSet {
	fs := flag.NewFlagSet("install", flag.ExitOnError)
	installClient = fs.String("client", "", "DFO 客户端根目录（必填）")
	installMod = fs.String("mod", "", "mod 包（.zip，根目录含 mod.json）")
	installRoot = fs.String("root", "", "启动器根或服务端模块根（server 层要用）")
	installDryRun = fs.Bool("dry-run", false, "只求解与报告，不改任何文件")
	installPwsh = fs.String("pwsh", "", "pwsh 7 路径（默认自动探测）")
	installTimeout = fs.Int("timeout", 120, "单个脚本步骤超时（分钟）")
	installSkipVfy = fs.Bool("skip-verify-build", false, "跳过 server 层落地后的静态验证编译（不推荐）")
	installAllowDir = fs.Bool("allow-dir", false, "允许目录形态的包（开发自测）")
	return fs
}

// newUninstallFlags 是 uninstall 的 FlagSet。
//
// `--force` 对应的是"现场被第三方改动时也强行还原"，也就是历史上被写作 `--purge`
// 的那个意图 —— 实现里从来没有名为 `--purge` 的 flag，所以文案已改为 `--force`。
func newUninstallFlags() *flag.FlagSet {
	fs := flag.NewFlagSet("uninstall", flag.ExitOnError)
	uninstallClient = fs.String("client", "", "DFO 客户端根目录（必填）")
	uninstallID = fs.String("id", "", "要卸载的 mod id（必填）")
	uninstallRoot = fs.String("root", "", "启动器根或服务端模块根")
	uninstallDryRun = fs.Bool("dry-run", false, "只报告会做什么，不改任何文件")
	uninstallForce = fs.Bool("force", false, "现场被第三方改动时也强行还原（默认保留现场并拒绝）")
	return fs
}

// newStatusFlags 是 status 的 FlagSet（读注册表并打印现状）。
func newStatusFlags() *flag.FlagSet {
	fs := flag.NewFlagSet("status", flag.ExitOnError)
	statusClient = fs.String("client", "", "DFO 客户端根目录（必填）")
	return fs
}

// cmdStatus 打印某个客户端下 modkit 的挂载/注册现状（只读）。
//
// 它是**活的**命令（main 的 "status" 分支直接调它）。同文件里曾经的
// cmdVerify / cmdPlan / cmdInstall / cmdUninstall 是 v1 残留、早已不接线 ——
// 2026-10-07 修 usage/flag 不一致时一并删除：它们正是帮助文案里
// `--client`（verify）与 `--pack-manifest` 这些"实现里其实没有"的 flag 的唯一来源。
func cmdStatus(args []string) error {
	fs := newStatusFlags()
	if err := fs.Parse(args); err != nil {
		return err
	}
	if *statusClient == "" {
		return fmt.Errorf("status 需要 --client")
	}
	lines, err := modkit.Status(*statusClient)
	if err != nil {
		return err
	}
	for _, l := range lines {
		fmt.Println(l)
	}
	return nil
}

// newLayersFlags 是 layers 的 FlagSet。
func newLayersFlags() *flag.FlagSet {
	fs := flag.NewFlagSet("layers", flag.ExitOnError)
	layersJSON = fs.Bool("json", false, "以 JSON 输出")
	return fs
}

// newMigrateFlags 是 migrate 的 FlagSet。
func newMigrateFlags() *flag.FlagSet {
	fs := flag.NewFlagSet("migrate", flag.ExitOnError)
	migrateIn = fs.String("mod", "", "旧的 mod.json（schema 1）")
	migrateOut = fs.String("out", "", "输出的新 mod.json（schema 2）")
	return fs
}

// newNPKDiffFlags 是 npkdiff 的 FlagSet（只读算差异；给了 out 才写条目载荷）。
func newNPKDiffFlags() *flag.FlagSet {
	fs := flag.NewFlagSet("npkdiff", flag.ExitOnError)
	npkDiffOld = fs.String("old", "", "旧的 NPK（客户端现状）")
	npkDiffNew = fs.String("new", "", "新的 NPK（更新包里那份）")
	npkDiffOut = fs.String("out", "", "把变化的条目载荷与 entries.json 写到这个目录")
	npkDiffArchive = fs.String("archive", "", "客户端根相对路径（写进 entries.json 的 archive 字段）")
	npkDiffJSON = fs.Bool("json", false, "以 JSON 输出差分结果")
	return fs
}
