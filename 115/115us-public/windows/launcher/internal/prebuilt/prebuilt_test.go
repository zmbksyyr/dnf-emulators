// prebuilt_test.go —— "缺预编译程序时自动补齐、永不编译"的验收测试。
//
// 2026-10-05 业主硬性要求：最终的启动器 exe 在「开始游戏」时绝不能让玩家环境做任何编译。
// 这里用替身证明三件事（真下载与真编译都不发生）：
//
//	① 缺 bin\dfolauncher.exe 时会走"确保 server-bin 就位"这条路；
//	② 取回后仍然缺编排 CLI → 明确报错，且**没有任何编译调用**；
//	③ 已就位时零开销（一次网络请求都不发）。
//
// 另有一条源码级守卫：启动链（cmd/launcher）里不得再出现"缺程序就就地编译"的调用点。
package prebuilt

import (
	"archive/zip"
	"bytes"
	"context"
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"strings"
	"testing"

	"dfolauncher/internal/config"
	"dfolauncher/internal/logbus"
	"dfolauncher/internal/run"
	"dfolauncher/internal/serverbuild"
	"dfolauncher/internal/toolchain"
)

// installCall 记录一次"从发布仓库取包"的调用。
type installCall struct {
	names []string
	force bool
}

// stubCLIProbe 是"这份编排 CLI 支持 launch 吗"的替身：文件在就算支持。
//
// 真实的探测要跑 `<exe> --help`，而单测里造不出一份能被 Windows 执行的 PE 文件
// （与 internal/run/orchestrator_test.go 同法：只替换"程序的回答"）。
// 候选路径、存在性判断、configs 点验、判定与报错文案**全部仍走真代码**。
func stubCLIProbe() func(string) string {
	return func(root string) string {
		for _, c := range run.OrchestratorCandidates(root) {
			if isFile(c) {
				return c
			}
		}
		return ""
	}
}

// stubInstall 把"取预编译包"换成替身，返回调用记录。
func stubInstall(t *testing.T, fn func(root string, force bool) (toolchain.Outcome, error)) *[]installCall {
	t.Helper()
	calls := &[]installCall{}
	old := install
	install = func(_ context.Context, root string, names []string, force bool, _ *logbus.Bus, _ func(string, int64, int64)) (toolchain.Outcome, error) {
		*calls = append(*calls, installCall{names: append([]string(nil), names...), force: force})
		return fn(root, force)
	}
	t.Cleanup(func() { install = old })
	return calls
}

// writePoisonedGoToolchain 在 root 下摆一份"**看起来能用、其实一跑就报错**"的 Go 工具链。
//
// 这是"没有编译调用"的行为证据：旧实现会先查到 Go（serverbuild.Available 为真）再去
// go build，而那个 go.exe 不是合法的 PE，进程根本起不来 —— 于是旧路径必然失败。
// 新路径只下载预编译包，压根不碰它，所以测试会因为"成功"而通过。
func writePoisonedGoToolchain(t *testing.T, root string) {
	t.Helper()
	goExe := filepath.Join(root, "tools", "go", "bin", "go.exe")
	if err := os.MkdirAll(filepath.Dir(goExe), 0o755); err != nil {
		t.Fatal(err)
	}
	// 内容是文本、不是 PE：一旦被 CreateProcess 执行就会失败（这正是我们要的"毒"）。
	if err := os.WriteFile(goExe, []byte("NOT-A-PE: 这份替身一执行就失败"), 0o755); err != nil {
		t.Fatal(err)
	}
	mod := filepath.Join(root, "server", "work", "dfo-lan", "go.mod")
	if err := os.MkdirAll(filepath.Dir(mod), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(mod, []byte("module dfo\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	// 前提自检：这份毒化工具链必须让"能编译"成立，否则测试证明不了任何事。
	if _, ok := serverbuild.Available(root); !ok {
		t.Fatal("测试前提没凑齐：应当存在一个（毒化的）Go 工具链与模块目录")
	}
}

// installSuiteFiles 落出"套件齐备"的假文件（判定只看存在与非空，内容无所谓）。
func installSuiteFiles(t *testing.T, root string) {
	t.Helper()
	files := map[string]string{
		"server/work/dfo-lan/bin/wireprobe-pvf.exe": "MZ fake server program",
		"server/work/dfo-lan/bin/dfolauncher.exe":   "MZ fake orchestrator",
		RequiredConfigRel:                           `{"binary":"work/dfo-lan/bin/wireprobe-pvf.exe"}`,
	}
	for rel, body := range files {
		p := filepath.Join(root, filepath.FromSlash(rel))
		if err := os.MkdirAll(filepath.Dir(p), 0o755); err != nil {
			t.Fatal(err)
		}
		if err := os.WriteFile(p, []byte(body), 0o644); err != nil {
			t.Fatal(err)
		}
	}
}

// logText 把日志总线的行拼成一整段，便于断言。
func logText(log *logbus.Bus) string {
	var sb strings.Builder
	for _, l := range log.Snapshot() {
		sb.WriteString(l.Text)
		sb.WriteString("\n")
	}
	return sb.String()
}

// ① 缺 bin\dfolauncher.exe（2026-10-05 现场）时，走"确保 server-bin 就位"这条路；
// 取回后套件齐备，且全程没有碰过编译器（毒化的 go.exe 一次都没被执行）。
func TestEnsureFetchesPackagesWhenSuiteMissing(t *testing.T) {
	root := t.TempDir()
	stubResources(t)
	writePoisonedGoToolchain(t, root)
	useCLIProbe(t)
	calls := stubInstall(t, func(root string, _ bool) (toolchain.Outcome, error) {
		installSuiteFiles(t, root) // 替身"解压"出来的东西
		return toolchain.Outcome{Installed: true}, nil
	})

	log := logbus.New(50)
	ready, installed, err := Ensure(root, log, Hooks{}, "单测")
	if err != nil {
		t.Fatalf("缺套件时应当能自动补齐，却报错：%v", err)
	}
	if !ready || !installed {
		t.Fatalf("ready=%v installed=%v，应当都是 true", ready, installed)
	}
	if len(*calls) != 1 {
		t.Fatalf("应当只取一次包，实际 %d 次：%+v", len(*calls), *calls)
	}
	if (*calls)[0].force {
		t.Fatal("第一次取包不该是强制重下")
	}
	joined := strings.Join((*calls)[0].names, ",")
	if !strings.Contains(joined, ServerBinPackage) {
		t.Fatalf("点名里应当包含 %s，实际 %q", ServerBinPackage, joined)
	}
	if !strings.Contains(joined, ConfigsPackage) {
		t.Fatalf("点名里应当包含 %s（服务端配置也要在启动时补齐），实际 %q", ConfigsPackage, joined)
	}
	text := logText(log)
	for _, want := range []string{"正在获取预编译服务端程序", "sha256 校验通过", "dfolauncher.exe"} {
		if !strings.Contains(text, want) {
			t.Fatalf("日志里应当有 %q，实际：\n%s", want, text)
		}
	}
	// 行为证据：毒化的 go.exe 仍在盘上（"能编译"的条件成立），而这次调用成功了 ——
	// 说明代码路径里**没有任何**编译调用。
	if _, ok := serverbuild.Available(root); !ok {
		t.Fatal("毒化工具链不该消失")
	}
}

// ①' 进度要有可观测性：文案里写清体积与百分比，解压阶段单独一句（且节流不刷屏）。
func TestProgressReporterText(t *testing.T) {
	var details []string
	rep := progressReporter(Hooks{Step: func(d string) { details = append(details, d) }})
	rep(ServerBinPackage, 0, 22000000)        // 0%
	rep(ServerBinPackage, 100000, 22000000)   // 仍在 0%：节流，不推
	rep(ServerBinPackage, 11000000, 22000000) // 50%
	rep(ServerBinPackage, 0, 0)               // 进入解压阶段
	rep(ServerBinPackage, 0, 0)               // 重复的解压信号：不推

	if len(details) != 3 {
		t.Fatalf("应当只推 3 条进度（0%% / 50%% / 解压），实际 %d 条：%v", len(details), details)
	}
	if !strings.Contains(details[0], "约 23 MB") || !strings.Contains(details[0], "0%") {
		t.Fatalf("第一条应当写明体积与 0%%，实际 %q", details[0])
	}
	if !strings.Contains(details[1], "50%") {
		t.Fatalf("第二条应当是 50%%，实际 %q", details[1])
	}
	if !strings.Contains(details[2], "解压") {
		t.Fatalf("第三条应当是解压阶段的文案，实际 %q", details[2])
	}
}

// ② server-bin 装好（只有服务端程序）后仍缺编排 CLI → 明确报错；为了排除"清单 Check 命中
// 所以跳过下载"的死角，会强制重下第二次；**没有任何编译调用**（同上的毒化工具链证据）。
func TestEnsureErrorsWhenOnlyProgramInstalled(t *testing.T) {
	root := t.TempDir()
	stubResources(t)
	writePoisonedGoToolchain(t, root)
	useCLIProbe(t)
	calls := stubInstall(t, func(root string, _ bool) (toolchain.Outcome, error) {
		// 只落服务端程序（清单里 server-bin 的 check 就是它）→ 编排 CLI 仍然缺席。
		p := filepath.Join(root, "server", "work", "dfo-lan", "bin", "wireprobe-pvf.exe")
		if err := os.MkdirAll(filepath.Dir(p), 0o755); err != nil {
			t.Fatal(err)
		}
		return toolchain.Outcome{Installed: true}, os.WriteFile(p, []byte("MZ fake server program"), 0o644)
	})

	log := logbus.New(80)
	ready, _, err := Ensure(root, log, Hooks{}, "单测")
	if err == nil {
		t.Fatal("仍然缺编排 CLI 时必须明确报错，而不是静默继续")
	}
	if ready {
		t.Fatal("套件不齐时 ready 必须是 false")
	}
	if len(*calls) != 2 {
		t.Fatalf("应当先常规取一次、再强制重下一次，实际 %d 次：%+v", len(*calls), *calls)
	}
	if !(*calls)[1].force {
		t.Fatal("第二次必须是强制重下（清单 Check 命中时的唯一出路）")
	}
	msg := err.Error()
	for _, want := range []string{
		"缺少预编译服务端程序", "dfolauncher", "「更新」页", "不会在本机编译", "手动放置",
	} {
		if !strings.Contains(msg, want) {
			t.Fatalf("报错里应当有 %q，实际：\n%s", want, msg)
		}
	}
	if text := logText(log); !strings.Contains(text, "改为强制重新获取") {
		t.Fatalf("日志里应当说明为什么要强制重下，实际：\n%s", text)
	}
}

// ③ 已就位时零开销：一次取包调用都不发（也就不会有网络请求），且不写状态。
func TestEnsureZeroCostWhenSuiteReady(t *testing.T) {
	root := t.TempDir()
	stubResources(t)
	installSuiteFiles(t, root)
	useCLIProbe(t)
	calls := stubInstall(t, func(string, bool) (toolchain.Outcome, error) {
		t.Fatal("已就位时不该发起任何取包/下载")
		return toolchain.Outcome{}, nil
	})

	ready, installed, err := Ensure(root, logbus.New(20), Hooks{
		Step: func(d string) { t.Fatalf("已就位时不该弹准备遮罩，收到 %q", d) },
	}, "单测")
	if err != nil || !ready {
		t.Fatalf("已就位时应当直接返回 ready：ready=%v err=%v", ready, err)
	}
	if installed {
		t.Fatal("没有下载任何东西时 installed 必须是 false")
	}
	if len(*calls) != 0 {
		t.Fatalf("不该有任何取包调用，实际 %+v", *calls)
	}
}

// 清单太旧（发布仓库还没有 server-bin）→ 报错要指出"清单"这一类原因，且不重试、不编译。
func TestEnsureManifestGapReason(t *testing.T) {
	root := t.TempDir()
	stubResources(t)
	writePoisonedGoToolchain(t, root)
	calls := stubInstall(t, func(string, bool) (toolchain.Outcome, error) {
		return toolchain.Outcome{}, fmt.Errorf("取包失败：%w", toolchain.ErrPackageNotInManifest)
	})

	_, _, err := Ensure(root, logbus.New(30), Hooks{}, "单测")
	if err == nil {
		t.Fatal("清单里没有该包时必须报错")
	}
	if !strings.Contains(err.Error(), "清单") {
		t.Fatalf("报错应当点明「清单」这一类原因，实际：%v", err)
	}
	if len(*calls) != 1 {
		t.Fatalf("清单类失败不该反复重试，实际 %d 次", len(*calls))
	}
}

// 真实发布仓库的现状（2026-10-05 实测）：清单里有 server-configs、**没有 server-bin**。
// 这种"部分命中"不会让 EnsurePackages 报错（它忽略清单里没有的名字），所以必须靠
// Outcome.AbsentNames 说清"清单太旧"，而且**不许**再白重下一次。
func TestEnsureAbsentPackageNameReason(t *testing.T) {
	root := t.TempDir()
	stubResources(t)
	writePoisonedGoToolchain(t, root)
	useCLIProbe(t)
	calls := stubInstall(t, func(root string, _ bool) (toolchain.Outcome, error) {
		// 替身：只有配置包下下来了（服务端程序/CLI 仍然没有）。
		if err := os.MkdirAll(filepath.Dir(filepath.Join(root, filepath.FromSlash(RequiredConfigRel))), 0o755); err != nil {
			t.Fatal(err)
		}
		if err := os.WriteFile(filepath.Join(root, filepath.FromSlash(RequiredConfigRel)), []byte(`{}`), 0o644); err != nil {
			t.Fatal(err)
		}
		return toolchain.Outcome{Installed: true, AbsentNames: []string{ServerBinPackage}}, nil
	})

	log := logbus.New(80)
	_, _, err := Ensure(root, log, Hooks{}, "单测")
	if err == nil {
		t.Fatal("套件补不齐时必须报错")
	}
	msg := err.Error()
	if !strings.Contains(msg, "清单") || !strings.Contains(msg, ServerBinPackage) {
		t.Fatalf("报错应当点明「清单里没有 %s」，实际：\n%s", ServerBinPackage, msg)
	}
	if strings.Contains(msg, "包本身不完整") {
		t.Fatalf("不该把「清单太旧」说成「包不完整」：\n%s", msg)
	}
	if len(*calls) != 1 {
		t.Fatalf("清单里根本没有这个包时不该重试，实际 %d 次", len(*calls))
	}
	if text := logText(log); strings.Contains(text, "改为强制重新获取") {
		t.Fatalf("清单太旧时不该白重下一轮，日志：\n%s", text)
	}
}

// 网络不可达 → 报错要指出网络类原因，且不编译。
//
// 这是"网络不可用分支"的替身版；真版实测（更新源指向不可达地址）见交付报告。
func TestEnsureNetworkFailureReason(t *testing.T) {
	root := t.TempDir()
	stubResources(t)
	writePoisonedGoToolchain(t, root)
	stubInstall(t, func(string, bool) (toolchain.Outcome, error) {
		return toolchain.Outcome{}, errors.New("无法连接发布仓库：dial tcp 127.0.0.1:1: connectex: 由于目标计算机积极拒绝，无法连接")
	})

	_, _, err := Ensure(root, logbus.New(30), Hooks{}, "单测")
	if err == nil {
		t.Fatal("连不上发布仓库时必须报错")
	}
	msg := err.Error()
	if !strings.Contains(msg, "无法连接发布仓库") {
		t.Fatalf("报错应当保留网络层的原始原因，实际：%v", err)
	}
	if !strings.Contains(msg, "「更新」页") {
		t.Fatalf("报错必须给出可执行的下一步，实际：%v", err)
	}
}

// 启动链上不再有"缺程序就就地编译"的调用点（源码级守卫，防止日后被加回来）。
//
// 被点名的两个文件是**启动链**：cmd/launcher/main.go（GUI/RPC 全流程）与 prebuilt.go（接缝）。
// cli.go 里的 --source-build 是开发者显式动作，不在启动链上：这里只锁住"有且仅有一处"，
// 多出来一处就说明有人又把编译塞回了启动路径。
func TestNoOnDemandCompileCallInLaunchPath(t *testing.T) {
	launcherDir := filepath.Join("..", "..", "cmd", "launcher")
	if !isDir(launcherDir) {
		t.Skipf("找不到启动器源码目录 %s（单测只保证同仓可跑）", launcherDir)
	}
	forbidden := []string{
		"serverbuild.Build(",
		"serverbuild.Available(",
		"serverbuild.PublishPVFDefault(",
		"serverbuild.CandidateRel",
		"serverbuild.ModuleDir(",
		"toolchain.Ensure(",
		"tryRebuildServer",
		`"build", "-trimpath"`,
	}
	for _, name := range []string{"main.go", "prebuilt.go"} {
		data, err := os.ReadFile(filepath.Join(launcherDir, name))
		if err != nil {
			t.Fatal(err)
		}
		src := string(data)
		for _, bad := range forbidden {
			if strings.Contains(src, bad) {
				t.Fatalf("cmd/launcher/%s 里出现了启动链上的编译调用点 %q —— "+
					"业主硬性要求：玩家环境绝不做任何编译", name, bad)
			}
		}
	}

	// cli.go 的显式动作：有且仅有一处（多出来就说明启动路径被绕开了）。
	data, err := os.ReadFile(filepath.Join(launcherDir, "cli.go"))
	if err != nil {
		t.Fatal(err)
	}
	if n := strings.Count(string(data), "serverbuild.Build("); n != 1 {
		t.Fatalf("cli.go 里 serverbuild.Build( 应当恰好 1 处（--source-build 开发者动作），实际 %d 处", n)
	}
}

// TestNoCompilerInLauncherPath：源码级守门 —— **整个** cmd/launcher 目录（玩家路径）里不许出现
// 任何编译调用。
//
// 与上面那条的分工：上面点名 main.go / prebuilt.go / cli.go 这三个"启动链"文件、用的是更细的
// 禁用清单；这条整目录扫，防止日后**新增的文件**把编译动作夹带进玩家路径 —— 原来这条断言在
// internal/storagesync 包里（那个包随业主「存档功能整体下线」的决策删除），搬到本包继续生效。
// cli.go 里允许恰好一处 serverbuild.Build(：那是开发者命令行 --source-build 的动作。
func TestNoCompilerInLauncherPath(t *testing.T) {
	launcherDir := filepath.Join("..", "..", "cmd", "launcher")
	entries, err := os.ReadDir(launcherDir)
	if err != nil {
		t.Skipf("找不到启动器源码目录 %s（单测只保证同仓可跑）：%v", launcherDir, err)
	}
	forbidden := []string{
		"serverbuild.Build(",
		"BuildTool(",
		"go build",
		"go install",
		"goExe",
	}
	for _, entry := range entries {
		name := entry.Name()
		if entry.IsDir() || !strings.HasSuffix(name, ".go") || strings.HasSuffix(name, "_test.go") {
			continue
		}
		data, err := os.ReadFile(filepath.Join(launcherDir, name))
		if err != nil {
			t.Fatalf("读 %s 失败：%v", name, err)
		}
		for _, bad := range forbidden {
			n := strings.Count(string(data), bad)
			if n == 0 {
				continue
			}
			if bad == "serverbuild.Build(" && name == "cli.go" && n == 1 {
				continue // 开发者路径（--source-build），玩家路径不走这里
			}
			t.Errorf("cmd/launcher/%s 里出现 %q（%d 处）：业主硬性要求 —— 玩家路径不许编译",
				name, bad, n)
		}
	}
}

// 「开始游戏」的门槛：服务端套件齐备才允许「仅启动服务端」；客户端配好才允许完整启动。
func TestNeedsClientPrompt(t *testing.T) {
	root := t.TempDir()
	if got := NeedsClientPrompt(root); !strings.Contains(got, "DFO.exe") {
		t.Fatalf("从没配置过时应当引导选 DFO.exe，实际 %q", got)
	}
	if got := NeedsClientPrompt(""); got != "" {
		t.Fatalf("没有包根时不该引导，实际 %q", got)
	}

	client := filepath.Join(root, "client")
	if err := os.MkdirAll(client, 0o755); err != nil {
		t.Fatal(err)
	}
	writeClientConfig(t, root, client)
	if got := NeedsClientPrompt(root); got != "" {
		t.Fatalf("已经配好时不该再弹引导，实际 %q", got)
	}
	if err := os.RemoveAll(client); err != nil {
		t.Fatal(err)
	}
	if got := NeedsClientPrompt(root); !strings.Contains(got, "重新选择") {
		t.Fatalf("上次的目录不在了应当重新引导，实际 %q", got)
	}
}

// 客户端三件套的判定与"选 DFO.exe"选择器同源：缺哪件就说哪件。
func TestClientMissing(t *testing.T) {
	root := t.TempDir()
	if got := ClientMissing(""); len(got) != 3 {
		t.Fatalf("空目录应当三件全缺，实际 %v", got)
	}
	dir := filepath.Join(root, "c")
	if err := os.MkdirAll(dir, 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(dir, "DFO.exe"), []byte("MZ"), 0o644); err != nil {
		t.Fatal(err)
	}
	got := ClientMissing(dir)
	if len(got) != 2 || got[0] != "Script.pvf" || got[1] != "sk.dat" {
		t.Fatalf("应当只缺 Script.pvf / sk.dat，实际 %v", got)
	}
}

// 端到端（不起 GUI、不碰业主的包）：空目录 + 一个"只有 exe"的包根，
// 对着本地替身发布仓库走**真的** toolchain.EnsurePackages：拉清单 → 下载 → sha256 校验 →
// 解压 → 复核齐备。这是"玩家手里只有一个 exe"那条路的机器可验证版本。
func TestEnsureEndToEndFromEmptyRoot(t *testing.T) {
	root := t.TempDir()
	stubResources(t)
	// "只有一个 exe"：目录里就这一份东西。
	fakeExe := filepath.Join(root, "DFO-115US单机一键启动器.exe")
	if err := os.WriteFile(fakeExe, []byte("MZ fake launcher"), 0o755); err != nil {
		t.Fatal(err)
	}
	// 空目录上"自动发现发布仓库地址"必须成立（不依赖任何配置文件）。
	if ep, br := config.SelfUpdateSource(root); ep == "" || br == "" {
		t.Fatalf("空目录上也应当能发现默认发布仓库，实际 endpoint=%q branch=%q", ep, br)
	}

	serverBin := buildZip(t, map[string]string{
		"work/dfo-lan/bin/dfolauncher.exe":   "MZ fake orchestrator",
		"work/dfo-lan/bin/wireprobe-pvf.exe": "MZ fake server program",
		"work/dfo_probe_tools/probe.exe":     "MZ fake probe",
	})
	configs := buildZip(t, map[string]string{
		"configs/pvf-default.json": `{"binary":"work/dfo-lan/bin/wireprobe-pvf.exe"}`,
		"configs/items.index.json": `{}`,
	})
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		switch r.URL.Path {
		case "/-/raw/master/tools/manifest.json":
			writeManifest(t, w, serverBin, configs)
		case "/-/raw/master/tools/tools-server-bin.zip":
			_, _ = w.Write(serverBin)
		case "/-/raw/master/tools/tools-server-configs.zip":
			_, _ = w.Write(configs)
		default:
			http.NotFound(w, r)
		}
	}))
	defer srv.Close()

	// 更新源指向本地替身（等价于玩家环境里"自动发现的发布仓库地址"）。
	settings := fmt.Sprintf(`{"selfupdate":{"endpoint":%q,"branch":"master"}}`, srv.URL)
	if err := os.WriteFile(config.SettingsPath(root), []byte(settings), 0o644); err != nil {
		t.Fatal(err)
	}

	// 探测替身：单测里造不出真的 PE，只按"文件在不在"代替 `--help` 能力探测。
	useCLIProbe(t)

	log := logbus.New(80)
	ready, installed, err := Ensure(root, log, Hooks{}, "端到端单测")
	if err != nil {
		t.Fatalf("空包根上补齐失败：%v\n日志：\n%s", err, logText(log))
	}
	if !ready || !installed {
		t.Fatalf("ready=%v installed=%v，应当都是 true", ready, installed)
	}
	for _, rel := range []string{
		"server/work/dfo-lan/bin/dfolauncher.exe",
		"server/work/dfo-lan/bin/wireprobe-pvf.exe",
		"server/work/dfo_probe_tools/probe.exe",
		RequiredConfigRel,
	} {
		if !isFile(filepath.Join(root, filepath.FromSlash(rel))) {
			t.Fatalf("解压后应当存在 %s", rel)
		}
	}
	text := logText(log)
	for _, want := range []string{"正在获取预编译服务端程序", "已就位", "sha256 校验通过"} {
		if !strings.Contains(text, want) {
			t.Fatalf("日志里应当有 %q，实际：\n%s", want, text)
		}
	}
	// 空目录现在自带 server/ 与 tools/ → 下一次向上查找就能认出它是包根。
	if !isDir(filepath.Join(root, "server")) || !isDir(filepath.Join(root, "tools")) {
		t.Fatal("落地后应当同时长出 server/ 与 tools/（包根的两个标志）")
	}
	// 已经齐备 → 再调一次不会发任何请求（幂等、零开销）。
	ready2, installed2, err2 := Ensure(root, log, Hooks{}, "端到端单测·第二次")
	if err2 != nil || !ready2 || installed2 {
		t.Fatalf("第二次应当是零开销 no-op：ready=%v installed=%v err=%v", ready2, installed2, err2)
	}
}

// useCLIProbe 让 Probe 在测试期间使用"文件在就算支持"的替身（返回恢复函数）。
//
// Probe 的探测函数默认取 defaultProbeCLI（跑 `<exe> --help`），而单测里造不出一份真的 PE，
// 所以这里把它换成"存在性判断" —— 候选路径、判定顺序与报错文案仍走真代码。
func useCLIProbe(t *testing.T) {
	t.Helper()
	old := defaultProbeCLI
	defaultProbeCLI = stubCLIProbe()
	t.Cleanup(func() { defaultProbeCLI = old })
}

// buildZip 造一份内存 zip（与 tools/manifest.json 里那些包同构：条目路径相对 target，
// 且沿用真实压缩包里那种反斜杠分隔 —— 解压侧的 safeJoin 必须两种都认）。
func buildZip(t *testing.T, files map[string]string) []byte {
	t.Helper()
	var buf bytes.Buffer
	zw := zip.NewWriter(&buf)
	for name, body := range files {
		fw, err := zw.Create(strings.ReplaceAll(name, "/", `\`))
		if err != nil {
			t.Fatal(err)
		}
		if _, err := fw.Write([]byte(body)); err != nil {
			t.Fatal(err)
		}
	}
	if err := zw.Close(); err != nil {
		t.Fatal(err)
	}
	return buf.Bytes()
}

// writeManifest 按 tools/manifest.json 的结构写一份替身清单（sha256/size/files 都是真的，
// 因此下载与校验链路是**真的被走了一遍**）。
func writeManifest(t *testing.T, w http.ResponseWriter, serverBin, configs []byte) {
	t.Helper()
	manifest := map[string]any{
		"schema": 1,
		"packages": []map[string]any{
			{
				"name": ServerBinPackage, "url": "tools/tools-server-bin.zip",
				"size": len(serverBin), "sha256": sha256Hex(serverBin), "files": 3,
				"check": "server/work/dfo-lan/bin/wireprobe-pvf.exe", "target": "server",
			},
			{
				"name": ConfigsPackage, "url": "tools/tools-server-configs.zip",
				"size": len(configs), "sha256": sha256Hex(configs), "files": 2,
				"check": RequiredConfigRel, "target": "server/work/dfo-lan",
			},
		},
	}
	w.Header().Set("Content-Type", "application/json")
	if err := json.NewEncoder(w).Encode(manifest); err != nil {
		t.Error(err)
	}
}

func sha256Hex(b []byte) string {
	sum := sha256.Sum256(b)
	return hex.EncodeToString(sum[:])
}

// writeClientConfig 写一份"已配置客户端"的 launcher.local.json（口径与既有实现一致）。
func writeClientConfig(t *testing.T, root, clientDir string) {
	t.Helper()
	if err := os.MkdirAll(filepath.Join(root, "server"), 0o755); err != nil {
		t.Fatal(err)
	}
	cfg := fmt.Sprintf(`{"client_dir":%q}`, filepath.ToSlash(clientDir))
	if err := os.WriteFile(filepath.Join(root, "server", "launcher.local.json"), []byte(cfg), 0o644); err != nil {
		t.Fatal(err)
	}
}
