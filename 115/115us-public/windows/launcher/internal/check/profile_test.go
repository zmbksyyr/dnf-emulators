package check

// 「服务端程序 ⇄ 启动配置」守卫的单测。
//
// 现场（业主日志 2026-10-06 01:54~01:55）：点「开始游戏」直接失败 ——
//
//	[启动] ERROR: profile …\configs\pvf-default.json: Unknown profile key or invalid value: DFO_ATTUNEMENT_QUANTITY_MULTIPLIER
//	启动失败：会话编排异常退出（尚未进入会话，CLI：…\bin\dfolauncher.exe）：exit status 1
//
// 所以这里钉住三件事：
//  1. 程序**不接受**配置里的键 ⇒ 拒绝启动，且文案点名那个键、指向配置文件、给可行动的处置；
//  2. 程序接受（它自述校验通过了这份 profile）⇒ 放行；
//  3. 结论**取不到**（程序不在 / 不支持这个子命令或开关 / 超时 / 输出不认识）⇒ 放行（保守）。

import (
	"errors"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// fieldFailureOutput 是 2026-10-06 01:54 现场那一行（业主日志原文，去掉盘符细节）。
const fieldFailureOutput = "check: profile C:\\pack\\server\\work\\dfo-lan\\configs\\pvf-default.json: " +
	"Unknown profile key or invalid value: DFO_ATTUNEMENT_QUANTITY_MULTIPLIER\r\n"

// acceptedOutput 是同一份程序**接受**这份 profile 时的报告（`check` 的成功输出，节选）。
const acceptedOutput = "Client dir: C:\\pack\\client\r\n" +
	"Binary:     C:\\pack\\server\\work\\dfo-lan\\bin\\wireprobe-pvf.exe\r\n" +
	"Data mode:  PVF direct\r\n" +
	"Storage:    SQLite C:\\pack\\server\\work\\dfo-lan\\runtime\\storage\\dfolan.sqlite3\r\n" +
	"Profile:    C:\\pack\\server\\work\\dfo-lan\\configs\\pvf-default.json (19 environment entries)\r\n"

// stubProfileProbe 替换"问程序本人"这一步：单测里造不出一份会说人话的 PE。
// 同时清掉守卫的结论缓存（同一个包根在一次测试里可能被换过结论）。
func stubProfileProbe(t *testing.T, fn func(exe string, args []string) (string, error)) {
	t.Helper()
	prevRun := profileProbeRun
	profileProbeRun = fn
	t.Cleanup(func() {
		profileProbeRun = prevRun
		profileGuardMu.Lock()
		profileGuardCache = map[string]profileGuardEntry{}
		profileGuardMu.Unlock()
	})
}

// profileTestRoot 造一个"盘上有启动配置、也有会话编排程序"的包根。
func profileTestRoot(t *testing.T, profileBody string, withProgram bool) string {
	t.Helper()
	root := t.TempDir()
	p := filepath.Join(root, filepath.FromSlash(pvfProfileRel))
	if err := os.MkdirAll(filepath.Dir(p), 0o755); err != nil {
		t.Fatal(err)
	}
	if profileBody != "" {
		if err := os.WriteFile(p, []byte(profileBody), 0o644); err != nil {
			t.Fatal(err)
		}
	}
	if withProgram {
		exe := filepath.Join(root, "server", "work", "dfo-lan", "bin", "dfolauncher.exe")
		if err := os.MkdirAll(filepath.Dir(exe), 0o755); err != nil {
			t.Fatal(err)
		}
		if err := os.WriteFile(exe, []byte("stub"), 0o755); err != nil {
			t.Fatal(err)
		}
	}
	return root
}

// TestProfileMismatchRefusesUnknownKey：程序不认配置里的键 ⇒ 必须拒绝，且文案点名那个键。
func TestProfileMismatchRefusesUnknownKey(t *testing.T) {
	root := profileTestRoot(t, `{"binary":"bin/wireprobe-pvf.exe","environment":{"DFO_ATTUNEMENT_QUANTITY_MULTIPLIER":"5"}}`, true)
	stubProfileProbe(t, func(exe string, args []string) (string, error) {
		return fieldFailureOutput, errors.New("exit status 1")
	})

	err := ProfileMismatch(root)
	if err == nil {
		t.Fatal("程序不认识配置里的键时必须拒绝启动（现场就是这一步漏了，失败被推迟到会话编排）")
	}
	msg := err.Error()
	for _, want := range []string{
		"DFO_ATTUNEMENT_QUANTITY_MULTIPLIER", // 点名那个键
		"pvf-default.json",                   // 指向配置文件
		"强制编译服务端",                            // 可行动的处置
	} {
		if !strings.Contains(msg, want) {
			t.Errorf("拒绝文案里缺少 %q：\n%s", want, msg)
		}
	}
}

// TestProfileMismatchTellsTheTruthWhenSourceAlsoLacksKey：盘上的服务端源码也不认这个键时，
// 不许再让玩家"点强制编译"—— 那只会白等一次编译（2026-10-06 01:56 现场：重编后依然报同一个键）。
func TestProfileMismatchTellsTheTruthWhenSourceAlsoLacksKey(t *testing.T) {
	root := profileTestRoot(t, `{"binary":"bin/wireprobe-pvf.exe","environment":{"DFO_ATTUNEMENT_QUANTITY_MULTIPLIER":"5"}}`, true)
	// 盘上的服务端源码：一份**没有**这个键的 profile 解析器。
	src := filepath.Join(root, "server", "work", "dfo-lan", "internal", "launcher", "profile.go")
	if err := os.MkdirAll(filepath.Dir(src), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(src, []byte("package launcher\n\nvar flagKeys = map[string]bool{\"DFO_SHOP_OPEN_ALL\": true}\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	stubProfileProbe(t, func(exe string, args []string) (string, error) {
		return fieldFailureOutput, errors.New("exit status 1")
	})

	err := ProfileMismatch(root)
	if err == nil {
		t.Fatal("程序不认识配置里的键时必须拒绝启动")
	}
	msg := err.Error()
	if !strings.Contains(msg, "DFO_ATTUNEMENT_QUANTITY_MULTIPLIER") {
		t.Errorf("文案必须点名那个键：\n%s", msg)
	}
	if strings.Contains(msg, "请点「强制编译服务端」") {
		t.Errorf("盘上的源码也不认这个键时，不许再让玩家去重编（重编修不好它）：\n%s", msg)
	}
	if !strings.Contains(msg, "源码") {
		t.Errorf("文案必须说明盘上源码也不认这个键：\n%s", msg)
	}
}

// TestProfileMismatchAllowsMatchingPair：程序自述校验通过 ⇒ 放行。
func TestProfileMismatchAllowsMatchingPair(t *testing.T) {
	root := profileTestRoot(t, `{"binary":"bin/wireprobe-pvf.exe","environment":{"DFO_SHOP_OPEN_ALL":"1"}}`, true)
	stubProfileProbe(t, func(exe string, args []string) (string, error) {
		return acceptedOutput, nil
	})

	if err := ProfileMismatch(root); err != nil {
		t.Fatalf("程序接受这份配置时不该拒绝启动：%v", err)
	}
	if it := profileCheckItem(root); it.Level != LevelOK {
		t.Fatalf("体检行应当是 ok，得到 %s（%s）", it.Level, it.Value)
	}
}

// TestProfileMismatchIsConservative：结论取不到时必须放行 —— 绝不误拦一个本来能启动的组合。
func TestProfileMismatchIsConservative(t *testing.T) {
	cases := []struct {
		name     string
		profile  string
		program  bool
		probeOut string
		probeErr error
		wantCall bool // 是否应该真的去问程序
	}{
		{
			name: "盘上还没有会话编排程序", profile: `{"environment":{}}`, program: false,
			probeOut: fieldFailureOutput, wantCall: false,
		},
		{
			name: "盘上还没有启动配置", profile: "", program: true,
			probeOut: fieldFailureOutput, wantCall: false,
		},
		{
			name: "程序不支持 check 子命令（很旧的构建）", profile: `{"environment":{}}`, program: true,
			probeOut: "unknown subcommand \"check\"\n", wantCall: true,
		},
		{
			name: "程序不认识 --repair-profile 开关", profile: `{"environment":{}}`, program: true,
			probeOut: "flag provided but not defined: -repair-profile\n", wantCall: true,
		},
		{
			name: "程序因为别的原因报错（没配客户端目录）", profile: `{"environment":{}}`, program: true,
			probeOut: "check: launcher.local.json must set client_dir\n", wantCall: true,
		},
		{
			name: "程序起不来（没有输出）", profile: `{"environment":{}}`, program: true,
			probeOut: "", probeErr: errors.New("exit status 1"), wantCall: true,
		},
	}
	for _, c := range cases {
		t.Run(c.name, func(t *testing.T) {
			root := profileTestRoot(t, c.profile, c.program)
			calls := 0
			stubProfileProbe(t, func(exe string, args []string) (string, error) {
				calls++
				return c.probeOut, c.probeErr
			})
			if err := ProfileMismatch(root); err != nil {
				t.Fatalf("无法判定时必须放行（保守），却拒绝启动：%v", err)
			}
			if got := calls > 0; got != c.wantCall {
				t.Errorf("是否问了程序本人 = %v，want %v", got, c.wantCall)
			}
			// 体检行也要如实说"无法判定"，不能显示成"与服务端程序匹配"。
			if c.wantCall {
				if it := profileCheckItem(root); it.Level != LevelInfo {
					t.Errorf("无法判定时体检行应当是 info，得到 %s（%s / %s）", it.Level, it.Value, it.Detail)
				}
			}
		})
	}
}

// TestProfileMismatchCachesPerPair：同一次点击里"启动前守卫"与"体检"都会问一次，
// 但同一个 (程序, 配置) 组合只许问一遍（每问一次都要起一个进程）。
func TestProfileMismatchCachesPerPair(t *testing.T) {
	root := profileTestRoot(t, `{"environment":{"DFO_SHOP_OPEN_ALL":"1"}}`, true)
	calls := 0
	stubProfileProbe(t, func(exe string, args []string) (string, error) {
		calls++
		return acceptedOutput, nil
	})
	if err := ProfileMismatch(root); err != nil {
		t.Fatalf("不该拒绝：%v", err)
	}
	_ = profileCheckItem(root)
	_ = ProfileMismatch(root)
	if calls != 1 {
		t.Fatalf("同一个 (程序, 配置) 组合被问了 %d 次，应当只问一次（缓存按 mtime 失效）", calls)
	}
}

// TestProfileMismatchDirectionCompileWhenSourceKnowsKey：盘上源码认识这个键 ⇒ 方向是"程序旧、
// 源码新" ⇒ 处置必须是「强制编译服务端」（重编真的能修好）。
func TestProfileMismatchDirectionCompileWhenSourceKnowsKey(t *testing.T) {
	root := profileTestRoot(t, `{"binary":"bin/wireprobe-pvf.exe","environment":{"DFO_ATTUNEMENT_QUANTITY_MULTIPLIER":"5"}}`, true)
	src := filepath.Join(root, "server", "work", "dfo-lan", "internal", "launcher", "profile.go")
	if err := os.MkdirAll(filepath.Dir(src), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(src, []byte("package launcher\n\n// DFO_ATTUNEMENT_QUANTITY_MULTIPLIER\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	stubProfileProbe(t, func(exe string, args []string) (string, error) {
		return fieldFailureOutput, errors.New("exit status 1")
	})

	err := ProfileMismatch(root)
	if err == nil {
		t.Fatal("程序不认识配置里的键时必须拒绝启动")
	}
	msg := err.Error()
	for _, want := range []string{"DFO_ATTUNEMENT_QUANTITY_MULTIPLIER", "强制编译服务端", "程序旧、源码新"} {
		if !strings.Contains(msg, want) {
			t.Errorf("方向是「程序旧、源码新」时文案里缺少 %q：\n%s", want, msg)
		}
	}
	if strings.Contains(msg, "重编也修不好") {
		t.Errorf("源码认识这个键时不该说「重编修不好」：\n%s", msg)
	}
}

// TestProfileMismatchDirectionUnknownWithoutSource：盘上没有服务端源码可以对照 ⇒ 必须如实说
// "方向无法判定"，并把两条路按推荐顺序都列出来（取受管资源 → 再谈重编）。
func TestProfileMismatchDirectionUnknownWithoutSource(t *testing.T) {
	root := profileTestRoot(t, `{"environment":{"DFO_ATTUNEMENT_QUANTITY_MULTIPLIER":"5"}}`, true)
	stubProfileProbe(t, func(exe string, args []string) (string, error) {
		return fieldFailureOutput, errors.New("exit status 1")
	})

	err := ProfileMismatch(root)
	if err == nil {
		t.Fatal("程序不认识配置里的键时必须拒绝启动")
	}
	msg := err.Error()
	for _, want := range []string{"方向无法判定", "受管资源", "强制编译服务端"} {
		if !strings.Contains(msg, want) {
			t.Errorf("方向无法判定时文案里缺少 %q：\n%s", want, msg)
		}
	}
	if i, j := strings.Index(msg, "受管资源"), strings.Index(msg, "强制编译服务端"); i < 0 || j < 0 || i > j {
		t.Errorf("两条路必须按「先取匹配的受管资源、再谈重编」的顺序出现：\n%s", msg)
	}
}

// TestProfileMismatchLedgerNote：用受管资源账本（.launcher-resource-cache.json）判"这份配置是
// 不是发布通道给的那一份"，并把结论写进文案 —— 这是"配置比程序新"与"配置被本地改过"的分界证据。
func TestProfileMismatchLedgerNote(t *testing.T) {
	body := `{"binary":"bin/wireprobe-pvf.exe","environment":{"DFO_ATTUNEMENT_QUANTITY_MULTIPLIER":"5"}}`
	profileRel := filepath.ToSlash(pvfProfileRel)
	writeLedger := func(t *testing.T, root, want string) {
		t.Helper()
		doc := `{"source":"x","local":"y","files":{"` + profileRel + `":{"size":1,"sha256":"` + want + `","want":"` + want + `"}}}`
		if err := os.WriteFile(filepath.Join(root, filepath.FromSlash(resourceLedgerRel)), []byte(doc), 0o644); err != nil {
			t.Fatal(err)
		}
	}
	fakeProbe := func(t *testing.T) {
		t.Helper()
		stubProfileProbe(t, func(exe string, args []string) (string, error) {
			return fieldFailureOutput, errors.New("exit status 1")
		})
	}

	t.Run("账本一致（配置来自发布通道）", func(t *testing.T) {
		root := profileTestRoot(t, body, true)
		sum, err := sha256File(filepath.Join(root, filepath.FromSlash(pvfProfileRel)))
		if err != nil {
			t.Fatal(err)
		}
		writeLedger(t, root, sum)
		fakeProbe(t)
		err = ProfileMismatch(root)
		if err == nil {
			t.Fatal("必须拒绝")
		}
		if !strings.Contains(err.Error(), "受管资源账本一致") {
			t.Errorf("账本一致时必须点明配置来自发布通道：\n%s", err.Error())
		}
	})

	t.Run("账本不一致（配置被发布通道之外改过）", func(t *testing.T) {
		root := profileTestRoot(t, body, true)
		writeLedger(t, root, strings.Repeat("ab", 32))
		fakeProbe(t)
		err := ProfileMismatch(root)
		if err == nil {
			t.Fatal("必须拒绝")
		}
		if !strings.Contains(err.Error(), "不一致") {
			t.Errorf("账本对不上时必须点明配置被改过：\n%s", err.Error())
		}
	})
}

// TestProfileProbeAgainstRealProgram 走**真的那条路**（真起进程、真解析输出），用盘上真有的
// 会话编排程序。上面几条替换了执行点，只覆盖"解析 + 文案"；这一条覆盖"怎么问"。
// 整合包里没有这份程序时跳过（单测不该依赖某台机器上的编译产物）。
func TestProfileProbeAgainstRealProgram(t *testing.T) {
	root := repoRootOfThisCheckout(t)
	exe := filepath.Join(root, "server", "work", "dfo-lan", "bin", "dfolauncher.exe")
	if !isFile(exe) {
		t.Skipf("盘上没有会话编排程序 %s（跳过真路验证）", exe)
	}

	// ① 程序肯定不认的键 ⇒ 必须被点名（这是现场那一类）。
	dir := t.TempDir()
	bogus := filepath.Join(dir, "bogus.json")
	if err := os.WriteFile(bogus, []byte(`{"binary":"bin/wireprobe-pvf.exe","environment":{"DFO_TOTALLY_BOGUS_KEY":"1"}}`), 0o644); err != nil {
		t.Fatal(err)
	}
	v := probeProfileVerdict(exe, bogus)
	if len(v.Keys) == 0 {
		t.Fatalf("程序应当抱怨 DFO_TOTALLY_BOGUS_KEY（真路解析失败）：judged=%v raw=%q", v.Judged, v.Raw)
	}
	if v.Keys[0] != "DFO_TOTALLY_BOGUS_KEY" {
		t.Fatalf("应当点名 DFO_TOTALLY_BOGUS_KEY，得到 %v", v.Keys)
	}

	// ② 盘上真有的那份配置（随包的默认档）⇒ 必须判成「一致」（否则守卫会误拦所有玩家）。
	good := filepath.Join(root, "server", "work", "dfo-lan", "configs", "pvf-default.json")
	if !isFile(good) {
		t.Skipf("盘上没有 %s（跳过「一致」这一半）", good)
	}
	if v := probeProfileVerdict(exe, good); !v.Judged || len(v.Keys) > 0 {
		t.Fatalf("盘上随包的默认配置应当被判为一致：judged=%v keys=%v raw=%q", v.Judged, v.Keys, v.Raw)
	}
}

// repoRootOfThisCheckout 返回本仓根（internal/check 往上两级）。
func repoRootOfThisCheckout(t *testing.T) string {
	t.Helper()
	abs, err := filepath.Abs(filepath.Join("..", ".."))
	if err != nil {
		t.Fatal(err)
	}
	return abs
}

// TestStartPathsRunProfileGuard 是源码级守门：**启动会话**的那两条路（图形界面 game.start 与
// 命令行启动）都必须先过这道守卫，而且守卫之后的处置必须是**业主 2026-10-06 决策**的那一种。
//
// 业主原话：「不需要（打开启动器时静默自愈），只需要在有问题的时候提示玩家，然后给出修复或取消
// 按钮即可」。所以：
//
//	main.go（game.start）—— 返回结构化决定（pairDecisionPayload(…,"start")），不修、也不报错；
//	cli.go（.cmd 入口 / --server-only）—— 命令行弹不出对话框：拒绝 + 打印同一条处置，不修；
//	两条收尾（更新 / 编译）—— 复核 + 推同一条决定（promptPairRepair），不修。
//
// 放在这里而不是行为测试里，理由是 cmd/launcher 带一份要求提权的 rsrc.syso，它的测试二进制在
// 普通权限下起不来（本仓该包因此没有测试文件）。
//
// 2026-10-06 改写说明（**自动修复这条行为是刻意去掉的，不是漏了**）：这几条断言以前钉的是
// "守卫之后必须调 repairMismatchedPair（先按发布源修，修不好才拒绝）"。那个形状已经被业主的
// 决策推翻 —— 现在只有玩家点「修复」才会修（server.pairRepair），启动路径与两条收尾一律只提示。
// 新形状由这里与 internal/pairfix/guard_test.go 两处钉住；修复的实体逻辑仍在 internal/pairfix
// （它的用例一个字都没删，仍然覆盖"取包/备份/复核/单飞/闸门"）。
func TestStartPathsRunProfileGuard(t *testing.T) {
	root := repoRootOfThisCheckout(t)
	for _, f := range []struct{ file, anchor, term string }{
		{"main.go", `app.Handle("game.start"`, "\n\t})"},
		{"cli.go", "if ready, _, ensureErr := ensurePrebuiltServer(root, log, nil, \"命令行启动前检查\"); ensureErr != nil {",
			"session := run.New(root, log,"},
	} {
		src := filepath.Join(root, "cmd", "launcher", f.file)
		body, err := os.ReadFile(src)
		if err != nil {
			t.Skipf("读不到 %s（单测只保证同仓可跑）：%v", src, err)
		}
		start := cutFromAnchor(t, string(body), f.anchor, f.term)
		if !strings.Contains(start, "check.PairCheck(") {
			t.Errorf("cmd/launcher/%s 的启动路径必须先问守卫（check.PairCheck，直接问程序本人；"+
				"2026-10-06 01:54 现场：程序不认识配置里的键时会话编排直接退出，玩家只看到一句「启动失败」）：\n%s", f.file, start)
		}
		if strings.Contains(start, "repairMismatchedPair(") {
			t.Errorf("cmd/launcher/%s 的启动路径**不许**自动修复：业主 2026-10-06 决策「不需要（打开启动器时"+
				"静默自愈），只需要在有问题的时候提示玩家，然后给出修复或取消按钮即可」——"+
				"修复只能由玩家点「修复」（server.pairRepair）触发：\n%s", f.file, start)
		}
	}

	// 图形界面：结论必须变成界面能渲染的载荷（键 + 方向准确的说明 + 配置路径 + 后果 + 那句 RPC）。
	mainSrc := filepath.Join(root, "cmd", "launcher", "main.go")
	if body, err := os.ReadFile(mainSrc); err == nil {
		start := cutFromAnchor(t, string(body), `app.Handle("game.start"`, "\n\t})")
		for _, want := range []string{"pairDecisionPayload(", `"start"`} {
			if !strings.Contains(start, want) {
				t.Errorf("game.start 必须把守卫那份结论变成 %q 的结构化决定返回给界面（界面据此弹「修复 / 取消」）：\n%s",
					want, start)
			}
		}
	}

	// 两条收尾：复核之后只**推**决定（那一刻没有对话框开着），一个字节都不换。
	syncSrc := filepath.Join(root, "cmd", "launcher", "syncbuild.go")
	body, err := os.ReadFile(syncSrc)
	if err != nil {
		t.Skipf("读不到 %s（单测只保证同仓可跑）：%v", syncSrc, err)
	}
	for _, f := range []struct{ anchor, name, where string }{
		{"func ensureServerProgram(", "更新后把程序弄到位那一步", `"update"`},
		{"func compileServerFromSource(", "编译收尾（编译成功 ≠ 这一对能跑）", `"compile"`},
	} {
		slice := cutFromAnchor(t, string(body), f.anchor, "\n}\n")
		if !strings.Contains(slice, "verifyProgramPair(") {
			t.Errorf("%s 必须先复核这一对（02:02 现场：编译成功、程序切过去了，启动仍报同一个键）：\n%s", f.name, slice)
		}
		if !strings.Contains(slice, "promptPairRepair(") || !strings.Contains(slice, f.where) {
			t.Errorf("%s 复核不通过时必须把同一条决定推给玩家（promptPairRepair(…, %s)），而不是自己换文件：\n%s",
				f.name, f.where, slice)
		}
		if strings.Contains(slice, "repairMismatchedPair(") {
			t.Errorf("%s 里不许再自动修复（业主决策：不许静默自愈）——这里只许提示：\n%s", f.name, slice)
		}
	}
}

// cutFromAnchor 从 anchor 之后截到 terminator（找不到就截到结尾），用于源码级守门。
func cutFromAnchor(t *testing.T, src, anchor, term string) string {
	t.Helper()
	// 本仓 core.autocrlf=true：同一份源码在不同工作树里可能是 CRLF，先把换行归一成 LF 再匹配；
	// 否则按 LF 写的终止符会找不到，切片一路截到文件结尾，下面的断言静默空转。
	src = strings.ReplaceAll(src, "\r\n", "\n")
	i := strings.Index(src, anchor)
	if i < 0 {
		t.Fatalf("源码里找不到锚点 %q", anchor)
	}
	rest := src[i:]
	if j := strings.Index(rest, term); j > 0 {
		return rest[:j]
	}
	return rest
}
