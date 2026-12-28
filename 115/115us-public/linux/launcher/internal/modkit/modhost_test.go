package modkit

// modhost_test.go —— 「宿主探测门禁」的用例（业主 2026-10-07）。
//
// 要防的失败：玩家的服务端程序**根本没有 mod 宿主**（随包/远端发布包就曾经如此：
// 二进制里搜不到 internal/servermod / RegisterMods / DFO_REWARD_SCRIPTS_DIR），
// 此时装 server 层 mod 的结局是「装成功、编成功、什么也没发生」—— 所有步骤都报成功，
// 玩家看不出区别。所以门禁必须把这种失败**变响亮**。
//
// 三档结论各自钉一条：
//   - 源码缺宿主          → **拒绝**（且写盘之前、res.line 里能看到、带「计划被阻断」前缀）；
//   - 源码有宿主、产物没有 → **只提示需编译**（正常源码流程，不算阻断）；
//   - 两边都有            → 通过（不许有噪音日志）。

import (
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// hostHookMod 造一份声明了 server 层 Go 钩子的 mod（宿主的典型消费者）。
func hostHookMod(t *testing.T, id string) *Manifest2 {
	t.Helper()
	m := map[string]any{
		"schema": Schema2, "id": id, "version": "1", "name": "宿主门禁用例",
		"permissions": []string{PermServerHook},
		"layers": map[string]any{"server": map[string]any{
			"package": ".", "hooks": []map[string]any{{"name": "server.boot"}},
		}},
	}
	return mustLoadPackage(t, buildModZip(t, m, []pkgFile{
		{"server/mod.go", []byte("package " + ModPackageName + "\n\nfunc Register() {}\n")},
	}), false)
}

// hostScriptMod 造一份"只投放 Lua 规则脚本"的 server 层 mod。
//
// 规则脚本同样必须由宿主读（服务端侧 DFO_REWARD_SCRIPTS_DIR → mods/ 的查找就在宿主里），
// 所以"没有宿主"对它是同一类静默失败。
func hostScriptMod(t *testing.T, id string) *Manifest2 {
	t.Helper()
	return loadScriptMod(t, scriptManifest(id, "1", []string{"server/rules/host.lua"}),
		[]pkgFile{{"server/rules/host.lua", []byte("on(\"character_create\", function(ctx) end)\n")}})
}

// ---------------------------------------------------------------------------
// ① 源码缺宿主 ⇒ 拒绝，且一个字节都不写
// ---------------------------------------------------------------------------

func TestHostGateRefusesWhenSourceHasNoHost(t *testing.T) {
	root, module := bareServerModuleRoot(t) // 只有 go.mod：没有宿主的服务端
	client := t.TempDir()
	mm := hostHookMod(t, "host.missing")

	res, err := InstallLayers(client, mm, &LayerOptions{Root: root, SkipVerifyBuild: true})
	if err == nil {
		t.Fatal("源码树里没有 mod 宿主时必须拒绝安装（否则就是『装成功、什么也没发生』）")
	}
	if !strings.Contains(err.Error(), "没有 mod 宿主") {
		t.Fatalf("错误文案应点明缺的是 mod 宿主：%v", err)
	}
	// 两条出路必须都在错误里（玩家据此知道下一步做什么）。
	for _, want := range []string{"更新", "编译服务端"} {
		if !strings.Contains(err.Error(), want) {
			t.Errorf("错误里应给出一条出路「%s」：%v", want, err)
		}
	}
	// 与 requires/plan 门禁同一种沟通方式：界面据此显示「被阻断」，modlib 也认这个前缀。
	if !strings.Contains(err.Error(), "计划被阻断") {
		t.Errorf("应带「计划被阻断」前缀：%v", err)
	}
	if res == nil {
		t.Fatal("失败时也要把结果带回去（界面日志在 res.Lines 里）")
	}
	if lines := joinedLines(res.Lines); !strings.Contains(lines, "宿主门禁未通过：") ||
		!strings.Contains(lines, "没有 mod 宿主") {
		t.Fatalf("res.line 里必须能看到门禁失败（界面日志）：\n%s", lines)
	}

	// 写盘之前就拒绝：源码目录、加载器、注册表、modkit 状态目录一个都不许被建出来。
	if _, statErr := os.Stat(filepath.Join(module, ServerModsDir, "host.missing")); !os.IsNotExist(statErr) {
		t.Fatal("被宿主门禁拒绝时不许落服务端源码目录")
	}
	if _, statErr := os.Stat(filepath.Join(module, ServerModsDir, serverModsGenFile)); !os.IsNotExist(statErr) {
		t.Fatal("被宿主门禁拒绝时不许写加载器")
	}
	if _, statErr := os.Stat(StateRoot(client)); !os.IsNotExist(statErr) {
		t.Fatal("被宿主门禁拒绝时不该建 modkit 状态目录")
	}
}

// TestHostGateRefusesScriptOnlyModWithoutHost：只带 Lua 规则脚本的 server 层 mod 也要被拦 ——
// 脚本是宿主读盘加载的，"没有宿主"对它是同一个静默失败（脚本躺在盘上没人读）。
func TestHostGateRefusesScriptOnlyModWithoutHost(t *testing.T) {
	root, _ := bareServerModuleRoot(t)
	client := t.TempDir()
	mm := hostScriptMod(t, "rule.nohost")

	_, err := InstallLayers(client, mm, &LayerOptions{Root: root})
	if err == nil {
		t.Fatal("没有宿主时，只带规则脚本的 server 层 mod 也必须被拒绝")
	}
	if !strings.Contains(err.Error(), "没有 mod 宿主") {
		t.Fatalf("错误文案不对：%v", err)
	}
	if _, statErr := os.Stat(filepath.Join(RewardScriptsDir(root), "host.lua")); !os.IsNotExist(statErr) {
		t.Fatal("被拒绝时不许落规则脚本")
	}
}

// TestHostGateIgnoresModsWithoutServerLayer：client/resource 层的 mod 与宿主无关，
// 不该被这道门禁碰到（否则一个没有宿主的服务端连汉化 mod 都装不了）。
func TestHostGateIgnoresModsWithoutServerLayer(t *testing.T) {
	root, _ := bareServerModuleRoot(t)
	client := t.TempDir()
	payload := []byte("client payload\n")
	mm := mustLoadPackage(t, buildModZip(t, minimalClientManifest("client.only", "only.txt", payload),
		[]pkgFile{{"client/new.txt", payload}}), false)

	res, err := InstallLayers(client, mm, &LayerOptions{Root: root})
	if err != nil {
		t.Fatalf("没有 server 层的 mod 不该被宿主门禁拦：%v", err)
	}
	if lines := joinedLines(res.Lines); strings.Contains(lines, "宿主探测") || strings.Contains(lines, "宿主门禁") {
		t.Fatalf("没有 server 层时不该出现宿主门禁的话：\n%s", lines)
	}
}

// ---------------------------------------------------------------------------
// ② 二进制缺宿主但源码有 ⇒ 只提示"装完要编译"，**不算阻断**
// ---------------------------------------------------------------------------

func TestHostGateWarnsToRebuildWhenOnlyBinaryLacksHost(t *testing.T) {
	// 反面确认用**独立的**第二套夹具（而不是把同一个 exe 重写一遍）：这样这条用例不会
	// 依赖"重写文件立刻改 mtime"这种平台相关的假设（缓存键的失效语义另有专项用例）。
	root := t.TempDir()
	module := filepath.Join(root, "server", "work", "dfo-lan")
	initServerModule(t, module)
	writeHostBinary(t, module, false) // 盘上那份程序是宿主出现之前的旧产物
	client := t.TempDir()
	mm := hostHookMod(t, "host.stale")

	res, err := InstallLayers(client, mm, &LayerOptions{Root: root, SkipVerifyBuild: true})
	if err != nil {
		t.Fatalf("源码有宿主时不该阻断（编译后就有了，属正常流程）：%v", err)
	}
	if _, statErr := os.Stat(filepath.Join(module, ServerModsDir, "host.stale")); statErr != nil {
		t.Fatalf("应当照常落位服务端源码：%v", statErr)
	}
	lines := joinedLines(res.Lines)
	if !strings.Contains(lines, "宿主探测") || !strings.Contains(lines, "重新编译服务端") {
		t.Fatalf("产物里没有宿主时要给出「装完重新编译」的提示：\n%s", lines)
	}
	if strings.Contains(lines, "宿主门禁未通过") {
		t.Fatalf("源码有宿主时不许报「门禁未通过」：\n%s", lines)
	}

	// 反面确认：同样形状、但产物**带宿主**的夹具上，这条提示必须消失（否则它是常量噪音）。
	root2 := t.TempDir()
	module2 := filepath.Join(root2, "server", "work", "dfo-lan")
	initServerModule(t, module2)
	writeHostBinary(t, module2, true)
	res2, err := InstallLayers(t.TempDir(), mm, &LayerOptions{Root: root2, SkipVerifyBuild: true})
	if err != nil {
		t.Fatalf("产物带宿主时应当通过：%v", err)
	}
	if strings.Contains(joinedLines(res2.Lines), "宿主探测") {
		t.Fatalf("产物里有宿主时不该再提示重新编译：\n%s", joinedLines(res2.Lines))
	}
}

// TestHostGateWarnsWhenBinaryAbsent：源码有宿主、但盘上根本没有产物时，门禁**不阻断**
// 也不乱猜（没有可探测的产物就没有二进制侧结论）；"缺程序"由启动器既有的检查去报。
func TestHostGateWarnsWhenBinaryAbsent(t *testing.T) {
	root, _ := newServerModuleRoot(t)
	mm := hostHookMod(t, "host.nobin")
	res, err := InstallLayers(t.TempDir(), mm, &LayerOptions{Root: root, SkipVerifyBuild: true})
	if err != nil {
		t.Fatalf("没有产物时不该被宿主门禁阻断：%v", err)
	}
	if strings.Contains(joinedLines(res.Lines), "宿主探测") {
		t.Fatalf("没有产物可探测时不该写二进制侧的提示：\n%s", joinedLines(res.Lines))
	}
}

// ---------------------------------------------------------------------------
// ③ 两边都有 ⇒ 通过（且不产生任何宿主相关噪音）
// ---------------------------------------------------------------------------

func TestHostGatePassesWhenSourceAndBinaryHaveHost(t *testing.T) {
	root, module := newServerModuleRoot(t)
	writeHostBinary(t, module, true)
	client := t.TempDir()
	mm := hostHookMod(t, "host.ok")

	res, err := InstallLayers(client, mm, &LayerOptions{Root: root, SkipVerifyBuild: true})
	if err != nil {
		t.Fatalf("源码与产物都有宿主时应当通过：%v", err)
	}
	// 判据要说的是"没有**宿主门禁**的话"，而不是"没有『宿主』这两个字"：
	// 计划里本来就有 `server.hostops` 这一行（钩子允许的宿主机操作），拿"宿主"当关键字会误伤。
	lines := joinedLines(res.Lines)
	if strings.Contains(lines, "宿主探测") || strings.Contains(lines, "宿主门禁未通过") {
		t.Fatalf("两边都有宿主时不该有宿主探测/门禁的日志：\n%s", lines)
	}
	// 落位 + 加载器都正常（门禁只是"提前否决"，不该影响正常路径）。
	if _, statErr := os.Stat(filepath.Join(module, ServerModsDir, "host.ok", "mod.go")); statErr != nil {
		t.Fatalf("应当照常落位：%v", statErr)
	}
	gen, readErr := os.ReadFile(filepath.Join(module, ServerModsDir, serverModsGenFile))
	if readErr != nil {
		t.Fatalf("应当照常写加载器：%v", readErr)
	}
	if !strings.Contains(string(gen), `"dfolan/mods/host.ok"`) {
		t.Fatalf("加载器里应当 import 这个 mod：\n%s", gen)
	}
	if strings.Contains(joinedLines(res.Lines), "宿主门禁未通过") {
		t.Fatalf("通过时不该有门禁失败行：\n%s", joinedLines(res.Lines))
	}
}

// ---------------------------------------------------------------------------
// 探测函数本身：判据与缓存
// ---------------------------------------------------------------------------

// TestHostCapabilitySourceJudgement 钉住"哪些痕迹算有宿主"以及最关键的**误报方向**：
// 一条都判不出来时按"有"处理（宁可漏判，不可把正常服务端锁死）。
func TestHostCapabilitySourceJudgement(t *testing.T) {
	cases := []struct {
		name    string
		prepare func(t *testing.T, module string)
		want    bool
	}{
		{"三条都没有（真·无宿主）", func(t *testing.T, m string) {}, false},
		{"只有主程序接线点", func(t *testing.T, m string) { writeHostSource(t, m) }, true},
		{"只有宿主包目录", func(t *testing.T, m string) {
			if err := os.MkdirAll(filepath.Join(m, "internal", "servermod"), 0o755); err != nil {
				t.Fatal(err)
			}
		}, true},
		{"只有生成的加载器", func(t *testing.T, m string) {
			if err := os.MkdirAll(filepath.Join(m, ServerModsDir), 0o755); err != nil {
				t.Fatal(err)
			}
			if err := os.WriteFile(filepath.Join(m, ServerModsDir, serverModsGenFile),
				[]byte(renderServerModsGen(nil)), 0o644); err != nil {
				t.Fatal(err)
			}
		}, true},
	}
	for _, c := range cases {
		t.Run(c.name, func(t *testing.T) {
			module := t.TempDir()
			writeModuleGoMod(t, module)
			c.prepare(t, module)
			got, evidence := hostCapabilitySource(module)
			if got != c.want {
				t.Fatalf("hostCapabilitySource=%v（依据 %q），期望 %v", got, evidence, c.want)
			}
			if c.want && evidence == "" {
				t.Error("判成「有宿主」时必须给出依据（日志里要说清凭什么）")
			}
		})
	}
	// 没给模块根时不在这里下结论（上层既有的"找不到服务端模块"报错更准确）。
	if got, _ := hostCapabilitySource(""); !got {
		t.Error("模块根为空时不该判成「没有宿主」")
	}
}

// TestHostProbeBinaryCachesAndInvalidates：二进制侧只读一遍（缓存），且产物一变立刻失效。
//
// 为什么值得钉：那是 30 MB 级的 exe，而安装路径上可能有多个 server 层动作；
// 但缓存键必须能识别"同一路径上的内容变了" —— 重新编译出来的新产物**绝不能**命中旧结论
// （否则"编译完了还提示你去编译"，或者更糟：编译完了却仍被判成没宿主）。
func TestHostProbeBinaryCachesAndInvalidates(t *testing.T) {
	dir := t.TempDir()
	old := filepath.Join(dir, "old.exe")
	if err := os.WriteFile(old, []byte("no marker here\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	if present, has := hostProbeBinary(old); !present || has {
		t.Fatalf("不含标记的产物应当 present=true hasHost=false：present=%v has=%v", present, has)
	}
	// 同一个路径上换成含标记的内容：缓存必须失效（键里有文件头指纹，不依赖时间戳粒度）。
	same := filepath.Join(dir, "same.exe")
	if err := os.WriteFile(same, []byte("no marker here\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	if _, has := hostProbeBinary(same); has {
		t.Fatal("前置条件不成立：这份内容不该被判成有宿主")
	}
	if err := os.WriteFile(same, []byte("dfolan/internal/servermod.Probe\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	if _, has := hostProbeBinary(same); !has {
		t.Fatal("同一路径内容换成含宿主标记之后，缓存必须失效（否则重新编译过的产物会被判成旧的）")
	}

	newer := filepath.Join(dir, "new.exe")
	if err := os.WriteFile(newer, []byte("xinternal/servermody\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	if present, has := hostProbeBinary(newer); !present || !has {
		t.Fatalf("含标记的产物应当 present=true hasHost=true：present=%v has=%v", present, has)
	}
	// 不存在的路径：present=false（不阻断、也不编造结论）。
	if present, has := hostProbeBinary(filepath.Join(dir, "nope.exe")); present || has {
		t.Fatalf("产物不存在时应当 present=false：present=%v has=%v", present, has)
	}
	if present, _ := hostProbeBinary(""); present {
		t.Fatal("路径为空时应当 present=false")
	}
}

// TestFileContainsMarkerAcrossChunkBoundary：marker 正好跨分块边界时不许漏判。
//
// 现场是 30 MB 的 exe，marker 落在哪一行字节上完全随机；分块读的实现如果只在块内搜，
// 就会变成"偶尔说这台服务端没有宿主"——最难复现的一类 bug。
func TestFileContainsMarkerAcrossChunkBoundary(t *testing.T) {
	dir := t.TempDir()
	p := filepath.Join(dir, "cross.exe")
	// 把 marker 摆在 1 MB 块边界前后各试一次（含正好跨界）。
	marker := []byte(hostProbeMarker)
	for _, off := range []int{(1 << 20) - len(marker), (1 << 20) - 3, 1 << 20, (1 << 20) + 7} {
		body := make([]byte, (1<<20)+64)
		copy(body[off:], marker)
		if err := os.WriteFile(p, body, 0o644); err != nil {
			t.Fatal(err)
		}
		if !fileContainsMarker(p) {
			t.Fatalf("marker 落在偏移 %d 时漏判了（分块拼接有问题）", off)
		}
	}
	// 反方向：确实没有 marker 时必须返回 false（不能因为分块逻辑恒真）。
	body := make([]byte, (1<<20)+64)
	if err := os.WriteFile(p, body, 0o644); err != nil {
		t.Fatal(err)
	}
	if fileContainsMarker(p) {
		t.Fatal("整份都是零字节时不该报「有宿主标记」")
	}
}
