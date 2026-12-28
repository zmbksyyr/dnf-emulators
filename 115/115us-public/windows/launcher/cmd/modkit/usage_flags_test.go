package main

// usage_flags_test.go —— modkit 帮助文案（usage）与各子命令 FlagSet 的**机械对照**。
//
// 事故（2026-10-07 实测）：`modkit help` 写着
//
//	modkit verify --client <客户端目录> --mod <mod.zip> [--allow-dir]
//	modkit uninstall --client <客户端目录> --id <mod-id> --root <启动器根> [--dry-run] [--purge]
//
// 但四层实现里 verify **没有** `--client`（照着敲 ⇒ `flag provided but not defined: -client`、
// 退出码 2），uninstall 也**没有** `--purge`（有 `--force`）。文案与实现各写各的、没有任何对照，
// 于是帮助文本长期在骗人 —— 而且 `--client` 那个字样只在 main.go 里**早就不接线**的 v1
// 命令（cmdVerify/cmdPlan/cmdInstall）里存在，看代码的人只会更加困惑。
//
// 本文件把"文案里出现的每个 --flag 都必须在 FlagSet 里注册"变成机械判据，两个方向都查：
//
//	正向：usage 段落里的 `--flag` ⊆ 该子命令 FlagSet 的 flag 集（防"文案写了不存在的 flag"）；
//	反向：FlagSet 里的 flag ⊆ 该子命令 usage 段落（防"实现了却没写进文案"——`--force` 就是这样漏的）。
//
// 反向检查对 verify 刻意放宽：它的 `--allow-dir`/`--json` 在**总帮助**里没逐字列出，
// 而在子命令自己的 `-h` 输出（flag 包自动生成）里。放宽是白名单式的，不是"跳过整条检查"。

import (
	"flag"
	"os"
	"os/exec"
	"path/filepath"
	"regexp"
	"strings"
	"testing"
)

// usageFlagRe 抽 `--flag` 记号；只认小写字母/数字/连字符，避免把 `-- <占位>` 之类算进来。
var usageFlagRe = regexp.MustCompile(`--[a-z][a-z0-9-]*`)

// usageFlagViolation 是一条"文案与实现不符"的证据。
type usageFlagViolation struct {
	sub  string // 子命令
	flag string // 涉及的 --flag
	kind string // "文案里有、FlagSet 里没有" / "FlagSet 里有、文案里没写"
}

func (v usageFlagViolation) String() string {
	return v.sub + " " + v.flag + "：" + v.kind
}

// flagNamesOfFlagSet 列出 FlagSet 里**真正注册**的 flag（VisitAll 是权威来源）。
func flagNamesOfFlagSet(fs *flag.FlagSet) map[string]bool {
	out := map[string]bool{}
	fs.VisitAll(func(f *flag.Flag) { out["--"+f.Name] = true })
	return out
}

// flagsOnModkitLine 取一行文案里、位于 `modkit <sub>` 之后的 `--flag`。
//
// 为什么要截断：usage 的说明文字里会出现别的选项名（例如 layers 那行后面写
// `试 modkit mods help`），不截断就会把别处的 flag 算到这条子命令头上。
func flagsOnModkitLine(line, sub string) []string {
	i := strings.Index(line, "modkit "+sub)
	if i < 0 {
		return nil
	}
	return usageFlagRe.FindAllString(line[i+len("modkit "+sub):], -1)
}

// continuationFlagRe 匹配"深缩进的续行"，例如 install 的选项就折在下一行：
//
//	modkit install   --client <客户端目录> --mod <mod.zip> --root <启动器根>
//	                 [--dry-run] [--pwsh <路径>] [--timeout <分钟>] …
//
// 判据是"≥17 个空格 + `[`"：段落的说明文字（`                   服务端 mod 的启用…`）
// 缩进一样深但**不以 `[` 开头**，所以不会被误当成续行。
var continuationFlagRe = regexp.MustCompile(`(?m)^ {17,}\[`)

// collectSubFlags 汇总文案里"属于某个子命令"的全部 `--flag`：命令行本身 + 紧随其后的
// 深缩进续行（遇到空行或非续行即停）。
func collectSubFlags(usageText, sub string) map[string]bool {
	out := map[string]bool{}
	lines := strings.Split(usageText, "\n")
	for i, line := range lines {
		for _, f := range flagsOnModkitLine(line, sub) {
			out[f] = true
		}
		if !strings.Contains(line, "modkit "+sub) {
			continue
		}
		for j := i + 1; j < len(lines); j++ {
			if !continuationFlagRe.MatchString(lines[j]) {
				break
			}
			for _, f := range usageFlagRe.FindAllString(lines[j], -1) {
				out[f] = true
			}
		}
	}
	return out
}

// checkUsageFlags 是护栏本体：把"文案段落"与"FlagSet 集合"对照，返回全部违规。
//
// 参数化成 (usageText, sets, fwdSkip) 是为了让反向证据可以**注入一份坏文案**来跑
// （见 TestUsageFlagGuardCatchesPhantomFlag），从而证明这条护栏不是恒真。
// 真实调用方传 usageText() 与 newFlagSets（见 nextUsageFlagViolations）。
func checkUsageFlags(usageText string, sets map[string]func() *flag.FlagSet,
	fwdSkip map[string]bool) []usageFlagViolation {

	var out []usageFlagViolation
	for _, line := range strings.Split(usageText, "\n") {
		for sub, build := range sets {
			if sub == "mods" {
				continue // mods 的选项不注册在 FlagSet 上，正向检查在 TestUsageFlagsMatchFlagSets 里单独做
			}
			flags := flagsOnModkitLine(line, sub)
			if len(flags) == 0 {
				continue
			}
			real := flagNamesOfFlagSet(build())
			for _, f := range flags {
				if !real[f] {
					out = append(out, usageFlagViolation{sub: sub, flag: f,
						kind: "文案里有、FlagSet 里没有"})
				}
			}
		}
	}
	// 反向：FlagSet 里有、文案里没写（`--force` 就是这样漏掉的）。
	for sub, build := range sets {
		if fwdSkip[sub] {
			continue
		}
		var mentioned map[string]bool
		if sub == "mods" {
			mentioned = map[string]bool{}
			for _, f := range modsFlagNames {
				mentioned[f] = true
			}
		} else {
			mentioned = collectSubFlags(usageText, sub)
		}
		for f := range flagNamesOfFlagSet(build()) {
			if !mentioned[f] {
				out = append(out, usageFlagViolation{sub: sub, flag: f,
					kind: "FlagSet 里有、文案里没写"})
			}
		}
	}
	return out
}

// TestUsageFlagsMatchFlagSets 是常驻护栏：真实文案 vs 真实 FlagSet 必须零违规。
func TestUsageFlagsMatchFlagSets(t *testing.T) {
	sets := map[string]func() *flag.FlagSet{}
	for k, v := range newFlagSets {
		sets[k] = v
	}
	// mods 不用 flag 包，它的"FlagSet"就是 modsFlagNames；这里只为让反向检查能跑，
	// 用一张空 FlagSet 占位（正向检查仍然照常查 mods 段落里的 --flag）。
	sets["mods"] = func() *flag.FlagSet { return flag.NewFlagSet("mods", flag.ContinueOnError) }

	fwdSkip := map[string]bool{"verify": true} // 见文件头：verify 的两个开关在子命令自己的 -h 里
	if v := checkUsageFlags(usageText(), sets, fwdSkip); len(v) > 0 {
		for _, one := range v {
			t.Errorf("帮助文案与 FlagSet 不符：%s", one)
		}
		t.Fatalf("modkit 的 usage 与各子命令 FlagSet 必须逐条对齐（%d 处不符）", len(v))
	}

	// mods 段落单独查：它的 --flag 必须都在 modsFlagNames 里（手写解析的契约表）。
	allowed := map[string]bool{}
	for _, f := range modsFlagNames {
		allowed[f] = true
	}
	for _, line := range strings.Split(modsUsageText(), "\n") {
		for _, f := range usageFlagRe.FindAllString(line, -1) {
			if !allowed[f] {
				t.Errorf("modkit mods 帮助里写了未支持的选项 %s（modsFlagNames=%v）", f, modsFlagNames)
			}
		}
	}
	// 反过来也要成立：契约表里的每个 flag 都必须在 mods 帮助里出现（别漏文档）。
	for _, f := range modsFlagNames {
		if !strings.Contains(modsUsageText(), f) {
			t.Errorf("modsFlagNames 里的 %s 没有写进 modkit mods 帮助", f)
		}
	}
}

// TestSubcommandsUsageSmoke 是**运行期**护栏：把真实的 modkit 二进制跑起来，逐个
// 子命令执行 `<sub> -h`，断言不 panic 且打印出的 flag 集合与该子命令 FlagSet 一致。
//
// 为什么必须有这一条（2026-10-07 真实踩到）：修 usage 时把 flag 注册挪进了
// newXxxFlags()，命令体里却还留着一份 `fs.String("mod", …)` —— flag 包在**运行时**
// 直接 panic：
//
//	verify flag redefined: mod
//
// 而 TestUsageFlagsMatchFlagSets 只调构造函数、不经过命令体，所以全绿；
// `go build` / `go vet` 也全绿（它是运行期错误）。只有把子命令真跑一次才会炸 ——
// 这就是本用例存在的唯一理由，别再删。
//
// 用**子进程**而不是在进程内调用 cmdXxx2：flag 包的 -h 走 ExitOnError（直接 os.Exit），
// 进程内调用会把测试进程带走；子进程还能顺带验证"真实二进制启动路径"是通的。
func TestSubcommandsUsageSmoke(t *testing.T) {
	// 输出走**绝对路径**：`go build -o exe .` 是在包目录里跑的，用相对名会把一份
	// modkit.exe 直接丢进 cmd/modkit/（踩过一次，工作区会多出未跟踪文件）。
	exe := filepath.Join(t.TempDir(), "modkit-smoke.exe")
	build := exec.Command(goExeForSmoke(), "build", "-o", exe, ".")
	build.Env = append(os.Environ(), "GOTOOLCHAIN=local")
	if out, err := build.CombinedOutput(); err != nil {
		t.Skipf("本机编不出 modkit（%v）：跳过子进程 smoke\n%s", err, out)
	}

	for name, buildFS := range newFlagSets {
		t.Run(name, func(t *testing.T) {
			cmd := exec.Command(exe, name, "-h")
			out, err := cmd.CombinedOutput()
			// flag 包的 -h：ExitOnError 下退出码 0；老 Go 返回 ErrHelp(2)。两者都算"跑起来了"。
			if err != nil {
				if ee, ok := err.(*exec.ExitError); !ok || (ee.ExitCode() != 0 && ee.ExitCode() != 2) {
					t.Fatalf("`modkit %s -h` 不是正常退出（panic 或崩溃？）：%v\n%s", name, err, out)
				}
			}
			text := string(out)
			if strings.Contains(text, "flag redefined") || strings.Contains(text, "panic:") {
				t.Fatalf("`modkit %s -h` panic 了（多半是 flag 被注册两次）：\n%s", name, text)
			}
			// 该子命令的每个 flag 都必须在 `-h` 输出里（flag 包自动打印）。
			real := flagNamesOfFlagSet(buildFS())
			for f := range real {
				if !strings.Contains(text, strings.TrimPrefix(f, "--")) {
					t.Errorf("`modkit %s -h` 输出里没有 %s：\n%s", name, f, text)
				}
			}
			// 反向：`-h` 输出里出现的每个 flag 都必须在 FlagSet 里（别打印不属于它的 flag）。
			for _, f := range usageFlagRe.FindAllString(text, -1) {
				if !real[f] {
					t.Errorf("`modkit %s -h` 打印了未注册的 %s：\n%s", name, f, text)
				}
			}
		})
	}

	// 本次事故的原形再钉一次：旧文案里的 `verify --client` 必须被实现明确拒绝
	// （usage 已改对，但"用户真这么敲会怎样"也要可预期：flag 包的 not defined 报错）。
	bad := exec.Command(exe, "verify", "--client", "x", "--mod", "y.zip")
	out, _ := bad.CombinedOutput()
	if !strings.Contains(string(out), "not defined") {
		t.Errorf("`modkit verify --client` 应当被拒（flag 未定义），实际输出：\n%s", out)
	}
}

// goExeForSmoke 定位 go 工具链：优先环境变量（本仓常用 DFO_GO），否则 PATH 里的 go。
// 找不到时返回 "go"，让 exec 报错并由调用方 Skip（不把环境问题算成代码失败）。
func goExeForSmoke() string {
	if v := strings.TrimSpace(os.Getenv("DFO_GO")); v != "" {
		return v
	}
	if p, err := exec.LookPath("go"); err == nil {
		return p
	}
	return "go"
}

// TestUsageFlagGuardCatchesPhantomFlag 是护栏的**反面证据**：往文案里塞一个不存在的
// flag，检查函数必须报出来 —— 证明 TestUsageFlagsMatchFlagSets 不是恒真。
//
// 判据分两步，避免"坏文案恰好别的地方也有这个名字"造成的假阴性：
//  1. 先断言真实文案 + 真实 FlagSet = 零违规（否则下面的对比没意义）；
//  2. 再断言注入假 flag 的那份文案里，恰好有一条指向该 flag 的违规。
func TestUsageFlagGuardCatchesPhantomFlag(t *testing.T) {
	sets := map[string]func() *flag.FlagSet{}
	for k, v := range newFlagSets {
		sets[k] = v
	}
	fwdSkip := map[string]bool{"verify": true}

	if v := checkUsageFlags(usageText(), sets, fwdSkip); len(v) != 0 {
		t.Fatalf("真实文案本身就有违规，先修它再谈反面证据：%v", v)
	}

	const phantom = "--imaginary-flag"
	// 只动文案，不动任何实现 —— 正是本次要拦的那种事故。
	bad := strings.Replace(usageText(), "modkit plan ", "modkit plan "+phantom+" ", 1)
	if bad == usageText() {
		t.Fatal("注入失败：文案里没有 `modkit plan ` 可供注入")
	}
	v := checkUsageFlags(bad, sets, fwdSkip)
	found := false
	for _, one := range v {
		if one.sub == "plan" && one.flag == phantom {
			found = true
			t.Logf("护栏按预期拦下假 flag：%s", one)
		}
	}
	if !found {
		t.Fatalf("护栏放过了文案里的假 flag %s（护栏恒真 = 没有护栏）：%v", phantom, v)
	}

	// 同类反面证据（本次事故的原形）：把 `--purge` 塞回 uninstall 段落 —— 实现里没有它。
	bad2 := strings.Replace(usageText(), "[--force]", "[--purge]", 1)
	if bad2 == usageText() {
		t.Fatal("注入失败：uninstall 段落里没有 [--force]")
	}
	v2 := checkUsageFlags(bad2, sets, fwdSkip)
	var purge bool
	for _, one := range v2 {
		if one.sub == "uninstall" && one.flag == "--purge" {
			purge = true
		}
	}
	if !purge {
		t.Fatalf("护栏放过了 v1 文案里的 --purge（这正是本次要修的事故）：%v", v2)
	}
	t.Logf("护栏按预期拦下 --purge（uninstall 段落）：共 %d 条违规", len(v2))
}
