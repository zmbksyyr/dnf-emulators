package config

import (
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// 未知字段必须原样保留（设计文档 §8.1：字段兼容）。
func TestDocPreservesUnknownFields(t *testing.T) {
	dir := t.TempDir()
	p := filepath.Join(dir, "launcher.local.json")
	orig := `{"client_dir":"D:/x","future_field":{"a":1},"n":5,"arr":[1,2]}`
	if err := os.WriteFile(p, []byte(orig), 0o644); err != nil {
		t.Fatal(err)
	}

	d, err := Open(p)
	if err != nil {
		t.Fatal(err)
	}
	if d.Get("client_dir") != "D:/x" {
		t.Fatalf("client_dir 读取错误：%q", d.Get("client_dir"))
	}
	d.Set("client_dir", "E:/y")
	if err := d.Save(); err != nil {
		t.Fatal(err)
	}

	raw, err := os.ReadFile(p)
	if err != nil {
		t.Fatal(err)
	}
	s := string(raw)
	for _, want := range []string{`"future_field"`, `"n"`, `"arr"`, `"E:/y"`} {
		if !strings.Contains(s, want) {
			t.Fatalf("回写后丢失字段 %s：\n%s", want, s)
		}
	}
}

// 不存在的文件应返回空文档而不是报错。
func TestOpenMissing(t *testing.T) {
	d, err := Open(filepath.Join(t.TempDir(), "nope.json"))
	if err != nil {
		t.Fatalf("期望无错误，实际 %v", err)
	}
	if d.Exists() {
		t.Fatal("不存在文件不应标记 Exists")
	}
	if d.Get("client_dir") != "" {
		t.Fatal("空文档读取应返回空串")
	}
}

// SetClientDir 写入后应可被 ClientDir 读回，且其它字段保留。
func TestSetClientDirRoundTrip(t *testing.T) {
	root := t.TempDir()
	if err := os.MkdirAll(filepath.Join(root, "server"), 0o755); err != nil {
		t.Fatal(err)
	}
	if _, err := SetClientDir(root, `D:\115us\client`); err != nil {
		t.Fatal(err)
	}
	// 该目录不在 <root>/client，因此按原样存绝对路径；读回时解析成本地绝对路径
	want := filepath.Clean(`D:\115us\client`)
	if got := ClientDir(root); got != want {
		t.Fatalf("client_dir 期望 %q，实际 %q", want, got)
	}

	// 追加一个未知字段后再写入，确认保留
	d, _ := Open(LauncherPath(root))
	d.Set("todo_keep", "yes")
	if err := d.Save(); err != nil {
		t.Fatal(err)
	}
	if _, err := SetClientDir(root, "E:/other"); err != nil {
		t.Fatal(err)
	}
	d2, _ := Open(LauncherPath(root))
	if d2.Get("todo_keep") != "yes" {
		t.Fatal("SetClientDir 覆盖写入时丢失了未知字段")
	}
}

// 自动发现：标准 client/ 布局应被识别；缺文件时不应误报。
func TestDiscoverClient(t *testing.T) {
	root := t.TempDir()
	if got := DiscoverClient(root); got != "" {
		t.Fatalf("空目录不应发现客户端，实际 %q", got)
	}

	dir := filepath.Join(root, "client")
	if err := os.MkdirAll(dir, 0o755); err != nil {
		t.Fatal(err)
	}
	// 只有 DFO.exe 时不算命中
	if err := os.WriteFile(filepath.Join(dir, "DFO.exe"), []byte("x"), 0o644); err != nil {
		t.Fatal(err)
	}
	if got := DiscoverClient(root); got != "" {
		t.Fatalf("三件套不全时不应命中，实际 %q", got)
	}
	// 补齐三件套
	for _, f := range []string{"Script.pvf", "sk.dat"} {
		if err := os.WriteFile(filepath.Join(dir, f), []byte("x"), 0o644); err != nil {
			t.Fatal(err)
		}
	}
	got := DiscoverClient(root)
	if got == "" {
		t.Fatal("标准布局应被发现")
	}
	if !HasClientFiles(got) {
		t.Fatalf("发现结果应通过三件套校验：%q", got)
	}
}

// 客户端位于 <root>/client 时应写成相对路径（换机器/换盘符仍有效），
// 且 ClientDir 能把它解析回绝对路径。
func TestSetClientDirUsesRelativeForLocalClient(t *testing.T) {
	root := t.TempDir()
	local := filepath.Join(root, "client")
	if err := os.MkdirAll(local, 0o755); err != nil {
		t.Fatal(err)
	}
	if _, err := SetClientDir(root, local); err != nil {
		t.Fatal(err)
	}
	d, err := Open(LauncherPath(root))
	if err != nil {
		t.Fatal(err)
	}
	if got := d.Get("client_dir"); got != localClientRel {
		t.Fatalf("期望写入相对路径 %q，实际 %q", localClientRel, got)
	}
	if got := ClientDir(root); !samePath(got, local) {
		t.Fatalf("ClientDir 期望解析为 %q，实际 %q", local, got)
	}
}

// 相对路径应以 <root>/server 为基准解析（与服务端脚本 ROOT 一致）。
func TestClientDirResolvesRelativeToServer(t *testing.T) {
	root := t.TempDir()
	if err := os.MkdirAll(filepath.Join(root, "server"), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(LauncherPath(root), []byte(`{"client_dir":"../client"}`), 0o644); err != nil {
		t.Fatal(err)
	}
	want := filepath.Join(root, "client")
	if got := ClientDir(root); !samePath(got, want) {
		t.Fatalf("期望 %q，实际 %q", want, got)
	}
}

// 未配置时返回空串（调用方据此提示玩家选择客户端目录）。
func TestClientDirEmptyWhenUnset(t *testing.T) {
	root := t.TempDir()
	if got := ClientDir(root); got != "" {
		t.Fatalf("未配置时应返回空串，实际 %q", got)
	}
}

// TrimBOM 只剥 UTF-8 BOM，不动其它内容。
func TestTrimBOM(t *testing.T) {
	cases := []struct{ in, want string }{
		{"{}", "{}"},
		{"\xEF\xBB\xBF{}", "{}"},
		{"\xEF\xBB\xBF", ""},
		{"\xEF\xBB", "\xEF\xBB"}, // 不完整的 BOM 原样返回
		{"", ""},
	}
	for _, c := range cases {
		if got := string(TrimBOM([]byte(c.in))); got != c.want {
			t.Errorf("TrimBOM(%q) = %q，期望 %q", c.in, got, c.want)
		}
	}
}

// 真实故障回归（v1.3.1 之后的修复）：server/launcher.local.json 带 UTF-8 BOM 时，
// ClientDir 必须仍能解析出客户端目录，SetClientDir 也必须能写回（且写回结果不再带 BOM）。
//
// 故障形态：BOM 让 Open 报错 → 客户端目录读不出来（界面"未配置"）、自动发现写不回去
// （且失败被静默吞掉，日志无痕迹），玩家看到的就是"重启后仍然没有自动发现 DFO.exe"。
func TestClientDirToleratesUTF8BOM(t *testing.T) {
	root := t.TempDir()
	if err := os.MkdirAll(filepath.Join(root, "server"), 0o755); err != nil {
		t.Fatal(err)
	}
	body := `{"client_dir":"../client","server_binary":"work/dfo-lan/bin/x.exe"}`
	if err := os.WriteFile(LauncherPath(root), []byte("\xEF\xBB\xBF"+body), 0o644); err != nil {
		t.Fatal(err)
	}
	// 让 server_binary 指向的文件真实存在：本用例验证的是"写回不丢字段"，
	// 不该被"指向的文件不存在就回落默认值"那条新行为干扰（后者见下方专门用例）。
	touchServerBinary(t, root, "work/dfo-lan/bin/x.exe")

	want := filepath.Join(root, "client")
	if got := ClientDir(root); !samePath(got, want) {
		t.Fatalf("带 BOM 的配置应解析出 %q，实际 %q", want, got)
	}

	if _, err := SetClientDir(root, want); err != nil {
		t.Fatalf("带 BOM 的配置应能写回：%v", err)
	}
	raw, err := os.ReadFile(LauncherPath(root))
	if err != nil {
		t.Fatal(err)
	}
	if len(raw) >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF {
		t.Fatal("写回后不应残留 BOM")
	}
	d, err := Open(LauncherPath(root))
	if err != nil {
		t.Fatal(err)
	}
	if d.Get("server_binary") != "work/dfo-lan/bin/x.exe" {
		t.Fatal("写回时丢失了 server_binary")
	}
}

// ---------- server_binary 维护 ----------

// touchServerBinary 在 <root>/server 下造出一个"存在的"服务端程序文件。
func touchServerBinary(t *testing.T, root, rel string) {
	t.Helper()
	p := ResolveServerPath(root, rel)
	if err := os.MkdirAll(filepath.Dir(p), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(p, []byte("stub"), 0o644); err != nil {
		t.Fatal(err)
	}
}

// 真实故障回归：上游停止跟踪 launcher.local.json 后，新机器上的这份配置由启动器新建，
// 早期只写了 client_dir —— 服务端脚本 launch_local.py 直接取 local["server_binary"]，
// 于是 KeyError → `ERROR: 'server_binary'` → exit status 1，玩家点「开始游戏」必失败。
// 启动时的 EnsureServerBinary 必须把缺失字段补成可用默认值，且不动其它字段。
func TestEnsureServerBinaryAddsMissingField(t *testing.T) {
	root := t.TempDir()
	if err := os.MkdirAll(filepath.Join(root, "server"), 0o755); err != nil {
		t.Fatal(err)
	}
	body := `{"client_dir":"../client"}`
	if err := os.WriteFile(LauncherPath(root), []byte(body), 0o644); err != nil {
		t.Fatal(err)
	}
	touchServerBinary(t, root, DefaultServerBinary)

	fix, err := EnsureServerBinary(root)
	if err != nil {
		t.Fatal(err)
	}
	if fix == nil {
		t.Fatal("缺失的 server_binary 应被补上")
	}
	if fix.Old != "" || fix.New != DefaultServerBinary || fix.Reason != "缺失" {
		t.Fatalf("补全信息不符：%+v", fix)
	}
	d, err := Open(LauncherPath(root))
	if err != nil {
		t.Fatal(err)
	}
	if d.Get("server_binary") != DefaultServerBinary {
		t.Fatalf("server_binary 应被写为 %q，实际 %q", DefaultServerBinary, d.Get("server_binary"))
	}
	if d.Get("client_dir") != "../client" {
		t.Fatal("补 server_binary 时不应动 client_dir")
	}
}

// ServerBinaryRel 只读声明值：有则返回原文，无则返回空串（不回退默认值）。
func TestServerBinaryRel(t *testing.T) {
	root := t.TempDir()
	// 配置文件不存在 ⇒ 空串。
	if got := ServerBinaryRel(root); got != "" {
		t.Fatalf("无配置文件应返回空串，实际 %q", got)
	}

	if err := os.MkdirAll(filepath.Join(root, "server"), 0o755); err != nil {
		t.Fatal(err)
	}
	body := `{"server_binary":"work/dfo-lan/bin/wireprobe-pvf.exe","client_dir":"../client"}`
	if err := os.WriteFile(LauncherPath(root), []byte(body), 0o644); err != nil {
		t.Fatal(err)
	}
	if got, want := ServerBinaryRel(root), "work/dfo-lan/bin/wireprobe-pvf.exe"; got != want {
		t.Fatalf("ServerBinaryRel = %q，期望 %q", got, want)
	}

	// 声明缺失 ⇒ 空串（不回退默认值，判据留给调用方）。
	if err := os.WriteFile(LauncherPath(root), []byte(`{"client_dir":"../client"}`), 0o644); err != nil {
		t.Fatal(err)
	}
	if got := ServerBinaryRel(root); got != "" {
		t.Fatalf("未声明应返回空串，实际 %q", got)
	}

	// 空值同样返回空串。
	if err := os.WriteFile(LauncherPath(root), []byte(`{"server_binary":"  "}`), 0o644); err != nil {
		t.Fatal(err)
	}
	if got := ServerBinaryRel(root); got != "" {
		t.Fatalf("空白值应返回空串，实际 %q", got)
	}
}

// 已经可用（文件真实存在）的 server_binary 一律不动：玩家/发布方自选的程序不被覆盖。
func TestEnsureServerBinaryKeepsValidValue(t *testing.T) {
	root := t.TempDir()
	if err := os.MkdirAll(filepath.Join(root, "server"), 0o755); err != nil {
		t.Fatal(err)
	}
	const custom = "work/dfo-lan/bin/wireprobe-custom.exe"
	body := `{"client_dir":"../client","server_binary":"` + custom + `"}`
	if err := os.WriteFile(LauncherPath(root), []byte(body), 0o644); err != nil {
		t.Fatal(err)
	}
	touchServerBinary(t, root, custom)

	fix, err := EnsureServerBinary(root)
	if err != nil {
		t.Fatal(err)
	}
	if fix != nil {
		t.Fatalf("有效值不应被改动，实际 %+v", fix)
	}
	raw, err := os.ReadFile(LauncherPath(root))
	if err != nil {
		t.Fatal(err)
	}
	if string(raw) != body {
		t.Fatalf("无需改动时不应写盘，实际内容：%s", raw)
	}
}

// 字段存在但指向的文件不在盘上（换机器、整合包被裁剪、服务端更新改名）：
// 自动改成可用默认值，并把原值记进 fix 供调用方打 warn。
func TestEnsureServerBinaryReplacesDanglingValue(t *testing.T) {
	root := t.TempDir()
	if err := os.MkdirAll(filepath.Join(root, "server"), 0o755); err != nil {
		t.Fatal(err)
	}
	const gone = "work/dfo-lan/bin/wireprobe-gone.exe"
	if err := os.WriteFile(LauncherPath(root),
		[]byte(`{"server_binary":"`+gone+`"}`), 0o644); err != nil {
		t.Fatal(err)
	}
	touchServerBinary(t, root, DefaultServerBinary)

	fix, err := EnsureServerBinary(root)
	if err != nil {
		t.Fatal(err)
	}
	if fix == nil {
		t.Fatal("指向不存在文件的 server_binary 应被替换")
	}
	if fix.Old != gone || fix.New != DefaultServerBinary || fix.Reason != "指向的文件不存在" {
		t.Fatalf("替换信息不符：%+v", fix)
	}
	d, _ := Open(LauncherPath(root))
	if d.Get("server_binary") != DefaultServerBinary {
		t.Fatalf("应回落默认值，实际 %q", d.Get("server_binary"))
	}
}

// 默认值优先跟随发布方声明（launcher.example.json 是随包发布的契约文件），
// 而不是硬编码在启动器里的常量 —— 发布方换默认服务端程序时启动器无需改代码。
func TestEnsureServerBinaryPrefersExample(t *testing.T) {
	root := t.TempDir()
	if err := os.MkdirAll(filepath.Join(root, "server"), 0o755); err != nil {
		t.Fatal(err)
	}
	const fromExample = "work/dfo-lan/bin/wireprobe-from-example.exe"
	if err := os.WriteFile(ExamplePath(root),
		[]byte(`{"client_dir":"work/dfo_probe_client","server_binary":"`+fromExample+`"}`), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(LauncherPath(root), []byte(`{"client_dir":"../client"}`), 0o644); err != nil {
		t.Fatal(err)
	}
	touchServerBinary(t, root, fromExample)
	touchServerBinary(t, root, DefaultServerBinary) // 常量值也在盘上，但 example 声明优先

	fix, err := EnsureServerBinary(root)
	if err != nil {
		t.Fatal(err)
	}
	if fix == nil || fix.New != fromExample {
		t.Fatalf("期望采用 example 声明的 %q，实际 %+v", fromExample, fix)
	}
}

// example 与常量候选都不在盘上时，仍写入默认值：让服务端脚本报
// "Missing dependency: <路径>"（可诊断），而不是 KeyError（看不出缺什么）。
func TestEnsureServerBinaryWritesDefaultWhenNoCandidateExists(t *testing.T) {
	root := t.TempDir()
	if err := os.MkdirAll(filepath.Join(root, "server"), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(LauncherPath(root), []byte(`{}`), 0o644); err != nil {
		t.Fatal(err)
	}

	fix, err := EnsureServerBinary(root)
	if err != nil {
		t.Fatal(err)
	}
	if fix == nil || fix.New != DefaultServerBinary {
		t.Fatalf("期望写入默认值 %q，实际 %+v", DefaultServerBinary, fix)
	}
}

// 过渡期例外：example 仍声明**旧基准**（dungeon39），但盘上已有 PVF 直读程序时，
// 默认值应取 PVF 程序 —— 上游 2026-10-01 把 PVF 定为默认却没同步改 example，
// 若照旧"信声明"会让新装机器跑成 JSON 模式。
func TestEnsureServerBinaryPrefersPVFOverStaleLegacyDeclaration(t *testing.T) {
	root := t.TempDir()
	if err := os.MkdirAll(filepath.Join(root, "server"), 0o755); err != nil {
		t.Fatal(err)
	}
	// example 声明旧基准（与上游现状一致）。
	if err := os.WriteFile(ExamplePath(root),
		[]byte(`{"server_binary":"`+LegacyServerBinary+`"}`), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(LauncherPath(root), []byte(`{"client_dir":"../client"}`), 0o644); err != nil {
		t.Fatal(err)
	}
	touchServerBinary(t, root, LegacyServerBinary)
	touchServerBinary(t, root, DefaultServerBinary)

	fix, err := EnsureServerBinary(root)
	if err != nil {
		t.Fatal(err)
	}
	if fix == nil || fix.New != DefaultServerBinary {
		t.Fatalf("声明是旧基准时应改用 PVF 程序 %q，实际 %+v", DefaultServerBinary, fix)
	}
}

// 旧整合包兜底：example 声明旧基准、且盘上**只有** 39 版（PVF 程序还没编出来）时，
// 仍应取 39 版起服，而不是挑空导致"服务端程序缺失"。
func TestPickDefaultFallsBackToLegacyWhenPVFAbsent(t *testing.T) {
	root := t.TempDir()
	if err := os.MkdirAll(filepath.Join(root, "server"), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(ExamplePath(root),
		[]byte(`{"server_binary":"`+LegacyServerBinary+`"}`), 0o644); err != nil {
		t.Fatal(err)
	}
	// 配置文件必须存在，否则 EnsureServerBinary 走 no-op 分支（不凭空造配置）。
	if err := os.WriteFile(LauncherPath(root), []byte(`{"client_dir":"../client"}`), 0o644); err != nil {
		t.Fatal(err)
	}
	touchServerBinary(t, root, LegacyServerBinary)

	fix, err := EnsureServerBinary(root)
	if err != nil {
		t.Fatal(err)
	}
	if fix == nil || fix.New != LegacyServerBinary {
		t.Fatalf("PVF 程序不在盘上时应回落 39 版 %q，实际 %+v", LegacyServerBinary, fix)
	}
}

// 文件不存在时什么都不做：不凭空造配置，界面仍按"未配置"引导玩家选择客户端。
func TestEnsureServerBinaryNoFileIsNoop(t *testing.T) {
	root := t.TempDir()
	if err := os.MkdirAll(filepath.Join(root, "server"), 0o755); err != nil {
		t.Fatal(err)
	}
	fix, err := EnsureServerBinary(root)
	if err != nil {
		t.Fatal(err)
	}
	if fix != nil {
		t.Fatalf("文件不存在时不应有改动，实际 %+v", fix)
	}
	if _, err := os.Stat(LauncherPath(root)); !os.IsNotExist(err) {
		t.Fatal("文件不存在时不应创建 launcher.local.json")
	}
}

// 启动器建出这份配置的那一刻（自动发现客户端 / 玩家手选 DFO.exe）也要带上硬依赖字段，
// 否则"选完客户端直接点开始游戏"仍会 KeyError。
func TestSetClientDirFillsServerBinary(t *testing.T) {
	root := t.TempDir()
	if err := os.MkdirAll(filepath.Join(root, "server"), 0o755); err != nil {
		t.Fatal(err)
	}
	touchServerBinary(t, root, DefaultServerBinary)

	if _, err := SetClientDir(root, filepath.Join(root, "client")); err != nil {
		t.Fatal(err)
	}
	d, err := Open(LauncherPath(root))
	if err != nil {
		t.Fatal(err)
	}
	if d.Get("server_binary") != DefaultServerBinary {
		t.Fatalf("SetClientDir 应同时补出 server_binary，实际 %q", d.Get("server_binary"))
	}
	if d.Get("client_dir") != localClientRel {
		t.Fatalf("client_dir 期望 %q，实际 %q", localClientRel, d.Get("client_dir"))
	}
}
// server_binary 的解析基准是 <root>/server（与 launch_local.py 的 ROOT 一致）。
func TestResolveServerPath(t *testing.T) {
	root := `D:\115us`
	if got, want := ResolveServerPath(root, "work/dfo-lan/bin/x.exe"),
		filepath.Join(root, "server", "work", "dfo-lan", "bin", "x.exe"); got != want {
		t.Fatalf("相对路径期望 %q，实际 %q", want, got)
	}
	abs := `E:\other\x.exe`
	if got := ResolveServerPath(root, abs); got != abs {
		t.Fatalf("绝对路径应原样返回，实际 %q", got)
	}
	if got := ResolveServerPath(root, ""); got != "" {
		t.Fatalf("空串应返回空串，实际 %q", got)
	}
}
