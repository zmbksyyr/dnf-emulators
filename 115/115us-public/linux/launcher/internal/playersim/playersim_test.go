package playersim

// 自检自己的单测：**不联网**。
//
// 全部用 httptest 替身发布源：替身按 GitLab raw 的路径格式（<endpoint>/-/raw/<branch>/<path>）
// 提供 tools/manifest.json 与各 zip，并**统计每个路径被打了几次** —— 于是"回退有没有发生"
// 与"offline 用例一个请求都没发"这两件事都能用计数证明，而不是靠日志措辞。
//
// 唯一不能替身的是"盘上那份编排 CLI 支不支持 launch"：prebuilt 的判据是**真的跑**
// `<exe> --help` 再按独立词匹配（与启动流程同一条判据，不能绕过）。测试里造不出一份真正的
// 编排 CLI，于是把**测试二进制自己**当成那份 CLI —— TestMain 注册的那个开关，其说明里含独立词
// launch，`--help` 会把说明原样打出来，探测据此命中（见 TestMain 的注释）。

import (
	"archive/zip"
	"bytes"
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"flag"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"sort"
	"strings"
	"sync"
	"testing"

	"dfolauncher/internal/embedded"
	"dfolauncher/internal/toolchain"
)

// TestMain 注册"能力替身"开关。
//
// 为什么需要它：prebuilt 判定"盘上那份编排 CLI 支不支持 launch"的办法是跑 `<exe> --help`，
// 再在输出里找**独立词** launch。测试二进制恰恰是一份能被 Windows 执行的 PE，而 Go 的 testing
// 在 `--help` 时会把所有已注册开关连同说明打印出来 —— 下面这句说明里的 "launch" 就是那个独立词。
// 不注册它，Probe 会判"不支持 launch"，套件永远判不齐；那是测试环境的问题，不是被测逻辑的问题。
func TestMain(m *testing.M) {
	flag.String("launch-capability-double", "",
		"launch 能力替身：这一行说明里的独立词供 --help 探测命中（单测用，不影响真实启动器）")
	os.Exit(m.Run())
}

// ---------- 替身发布源 ----------

// fakeSource 是一个替身发布源：给定路径 → 字节，并统计每个路径的请求次数。
type fakeSource struct {
	srv   *httptest.Server
	mu    sync.Mutex
	hits  map[string]int
	files map[string][]byte
	code  map[string]int
}

func newFakeSource(t *testing.T) *fakeSource {
	t.Helper()
	f := &fakeSource{hits: map[string]int{}, files: map[string][]byte{}, code: map[string]int{}}
	f.srv = httptest.NewServer(http.HandlerFunc(f.serve))
	t.Cleanup(f.srv.Close)
	return f
}

func (f *fakeSource) URL() string { return f.srv.URL }

// put 放一份内容。
func (f *fakeSource) put(path string, body []byte) {
	f.mu.Lock()
	defer f.mu.Unlock()
	f.files[path] = body
}

// alwaysFail 让这个源对任何请求都返回固定状态码（例如 404：主源上没有清单）。
func (f *fakeSource) alwaysFail(code int) {
	f.mu.Lock()
	defer f.mu.Unlock()
	f.code["*"] = code
}

// requests 返回这个源一共被打了几次（**"零请求"就是靠它证明的**）。
func (f *fakeSource) requests() int {
	f.mu.Lock()
	defer f.mu.Unlock()
	n := 0
	for _, v := range f.hits {
		n += v
	}
	return n
}

func (f *fakeSource) serve(w http.ResponseWriter, r *http.Request) {
	f.mu.Lock()
	f.hits[r.URL.Path]++
	body, ok := f.files[r.URL.Path]
	code := f.code[r.URL.Path]
	if code == 0 {
		code = f.code["*"]
	}
	f.mu.Unlock()
	if code != 0 {
		w.WriteHeader(code)
		return
	}
	if !ok {
		http.NotFound(w, r)
		return
	}
	_, _ = w.Write(body)
}

// ---------- 造包与清单 ----------

// fakePkg 是一个替身包的清单定义（blob 同时用于清单里的 size/sha256 与源的响应）。
type fakePkg struct {
	name        string
	url         string
	blob        []byte
	files       int
	check       string
	target      string
	shaOverride string // 非空时清单里写这个哈希（用来构造"校验失败"）
}

// manifestJSON 把替身包定义渲染成发布仓库的 tools/manifest.json。
func manifestJSON(t *testing.T, pkgs []fakePkg) []byte {
	t.Helper()
	m := toolchain.Manifest{Schema: 1, Note: "playersim 单测替身清单（不联网）"}
	for _, p := range pkgs {
		sha := p.shaOverride
		if sha == "" {
			sha = sha256Hex(p.blob)
		}
		m.Packages = append(m.Packages, toolchain.Package{
			Name:   p.name,
			URL:    p.url,
			Size:   int64(len(p.blob)),
			SHA256: sha,
			Files:  p.files,
			Check:  p.check,
			Target: p.target,
			Note:   "单测替身",
		})
	}
	out, err := json.MarshalIndent(m, "", "  ")
	if err != nil {
		t.Fatalf("渲染替身清单失败：%v", err)
	}
	return out
}

// serveOn 把一个包的清单与包体放到这个源上（路径就是 GitLab raw 的格式）。
func serveOn(t *testing.T, f *fakeSource, branch string, pkgs []fakePkg, manifest []byte) {
	t.Helper()
	f.put("/-/raw/"+branch+"/tools/manifest.json", manifest)
	for _, p := range pkgs {
		f.put("/-/raw/"+branch+"/"+p.url, p.blob)
	}
}

// buildZip 造一个 zip（条目名 → 内容），条目名按字典序写入以保持字节稳定。
func buildZip(t *testing.T, entries map[string][]byte) []byte {
	t.Helper()
	names := make([]string, 0, len(entries))
	for name := range entries {
		names = append(names, name)
	}
	sort.Strings(names)
	var buf bytes.Buffer
	zw := zip.NewWriter(&buf)
	for _, name := range names {
		w, err := zw.Create(name)
		if err != nil {
			t.Fatalf("造 zip 失败：%v", err)
		}
		if _, err := w.Write(entries[name]); err != nil {
			t.Fatalf("写 zip 失败：%v", err)
		}
	}
	if err := zw.Close(); err != nil {
		t.Fatalf("收尾 zip 失败：%v", err)
	}
	return buf.Bytes()
}

// fakeCLIBytes 返回"那份编排 CLI"的内容：**测试二进制自己**（见 TestMain 的注释）。
func fakeCLIBytes(t *testing.T) []byte {
	t.Helper()
	exe, err := os.Executable()
	if err != nil {
		t.Skipf("拿不到测试二进制路径，跳过：%v", err)
	}
	data, err := os.ReadFile(exe)
	if err != nil {
		t.Skipf("读不了测试二进制，跳过：%v", err)
	}
	return data
}

// fakeBinZip 造 server-bin 预编译包的替身（3 个文件，与发布仓库里那份同构）。
func fakeBinZip(t *testing.T, cli []byte) []byte {
	t.Helper()
	return buildZip(t, map[string][]byte{
		"work/dfo-lan/bin/wireprobe-pvf.exe": bytes.Repeat([]byte("P"), 4096),
		"work/dfo-lan/bin/dfolauncher.exe":   cli,
		"work/dfo_probe_tools/probe.exe":     bytes.Repeat([]byte("Q"), 1024),
	})
}

// fakeConfigsZip 造 server-configs 的替身（含启动链要点验的那个文件）。
func fakeConfigsZip(t *testing.T) []byte {
	t.Helper()
	return buildZip(t, map[string][]byte{
		"configs/pvf-default.json":   []byte(`{"binary":"bin/wireprobe-pvf.exe"}`),
		"configs/channel.local.json": []byte(`{"ok":true}`),
	})
}

func binPkg(blob []byte, shaOverride string) fakePkg {
	return fakePkg{
		name: "server-bin", url: "tools/tools-server-bin.zip", blob: blob, files: 3,
		check: "server/work/dfo-lan/bin/wireprobe-pvf.exe", target: "server", shaOverride: shaOverride,
	}
}

func configsPkg(blob []byte) fakePkg {
	return fakePkg{
		name: "server-configs", url: "tools/tools-server-configs.zip", blob: blob, files: 2,
		check: "server/work/dfo-lan/configs/pvf-default.json", target: "server/work/dfo-lan",
	}
}

// writeSources 写被测目录的发布源设置（**唯一的源** → primary）。
//
// 只写 update 段：这正是"服务端主源"的正式口径（见 internal/config 的注释）。
// 业主 2026-10-07 起不再支持源自动回退，所以这里连 fallback_* 都不写 —— 那两个键已不被
// 任何代码读取，写进去只会让用例与真实行为脱节。
func writeSources(t *testing.T, root, primary string) {
	t.Helper()
	doc := map[string]any{
		"update": map[string]any{
			"endpoint": primary,
			"branch":   "main",
			"enabled":  true,
		},
	}
	data, err := json.MarshalIndent(doc, "", "  ")
	if err != nil {
		t.Fatalf("渲染设置失败：%v", err)
	}
	if err := os.WriteFile(filepath.Join(root, "launcher.settings.json"), data, 0o644); err != nil {
		t.Fatalf("写设置失败：%v", err)
	}
}

func sha256Hex(b []byte) string {
	sum := sha256.Sum256(b)
	return hex.EncodeToString(sum[:])
}

// checkFailed 返回指定名字的判定项是否失败（报告里的判定就是退出码的唯一依据）。
func checkFailed(res Result, name string) bool {
	for _, c := range res.Checks {
		if c.Name == name {
			return !c.OK
		}
	}
	return false
}

// ---------- 用例：干净目录 + 替身源 → PASS ----------

func TestEmptyCasePassesAgainstFakeSource(t *testing.T) {
	root := t.TempDir()
	cli := fakeCLIBytes(t)
	bin, cfg := fakeBinZip(t, cli), fakeConfigsZip(t)
	pkgs := []fakePkg{binPkg(bin, ""), configsPkg(cfg)}
	manifest := manifestJSON(t, pkgs)

	primary := newFakeSource(t)
	serveOn(t, primary, "main", pkgs, manifest)
	writeSources(t, root, primary.URL())

	res := RunScenario(root, Options{Case: CaseEmpty, AllowSetup: true})
	if !res.Pass {
		t.Fatalf("期望 PASS，实际 FAIL：\n%s", res.Text)
	}
	// 三件套必须真的落到启动链要的路径上。
	for _, rel := range []string{
		"server/work/dfo-lan/bin/wireprobe-pvf.exe",
		"server/work/dfo-lan/bin/dfolauncher.exe",
		"server/work/dfo-lan/configs/pvf-default.json",
	} {
		p := filepath.Join(root, filepath.FromSlash(rel))
		if info, err := os.Stat(p); err != nil || info.Size() == 0 {
			t.Errorf("期望落地：%s（err=%v）", p, err)
		}
	}
	if primary.requests() == 0 {
		t.Errorf("唯一的源一个请求都没收到，替身没被用上")
	}
	// 报告要能说清"谁提供的 / 多少字节 / 校验结果"。
	for _, want := range []string{"包 server-bin", "提供", "sha256  ：通过", "汇总：PASS"} {
		if !strings.Contains(res.Text, want) {
			t.Errorf("报告里缺少 %q：\n%s", want, res.Text)
		}
	}
	// 报告原文在 -v 下可见（排查"报告有没有把话说清楚"时用）。
	t.Log("\n" + res.Text)
}

// ---------- 用例：源上取不到清单（真实 404）→ 如实报错、不静默换源、无残留 ----------
//
// 业主 2026-10-07 定稿：不再支持源自动回退。这条用例（CLI 名仍是 bad-primary）以前验的是
// "主源 404 → 自动回退备用源并成功"，现在验的是它的反面：**明确失败**，报错点明源与原因，
// 且不留下任何半成品。
func TestBadPrimaryFailsHonestlyWithoutFallback(t *testing.T) {
	root := t.TempDir()
	cli := fakeCLIBytes(t)
	bin, cfg := fakeBinZip(t, cli), fakeConfigsZip(t)
	pkgs := []fakePkg{binPkg(bin, ""), configsPkg(cfg)}
	manifest := manifestJSON(t, pkgs)

	primary := newFakeSource(t)
	primary.alwaysFail(http.StatusNotFound) // 源：清单/包一律 404
	writeSources(t, root, primary.URL())
	_ = pkgs
	_ = manifest

	res := RunScenario(root, Options{Case: CaseBadPrimary, AllowSetup: true})
	if !res.Pass {
		t.Fatalf("期望 PASS（失败处理符合预期：如实报错 + 无残留），实际 FAIL：\n%s", res.Text)
	}
	if !strings.Contains(res.Text, "取不到") {
		t.Errorf("报告里应如实写出失败原因（不是静默失败）：\n%s", res.Text)
	}
	if strings.Contains(res.Text, "已回退备用源") {
		t.Errorf("不该再出现任何回退记录：\n%s", res.Text)
	}
	if checkFailed(res, "补齐链路按预期失败（源上取不到清单：真实 404）") ||
		checkFailed(res, "报错点明源与原因（不静默换源）") {
		t.Errorf("这两条判定都该通过：\n%s", res.Text)
	}
}

// ---------- 用例：清单缺件 → FAIL 且给出原因 ----------

func TestMissingPackageFailsWithReason(t *testing.T) {
	root := t.TempDir()
	cfg := fakeConfigsZip(t)
	// 唯一源的清单里**没有** server-bin（现场：清单太旧）。没有备用源可再试一份清单。
	pkgs := []fakePkg{configsPkg(cfg)}
	manifest := manifestJSON(t, pkgs)

	primary := newFakeSource(t)
	serveOn(t, primary, "main", pkgs, manifest)
	writeSources(t, root, primary.URL())

	res := RunScenario(root, Options{Case: CaseEmpty, AllowSetup: true})
	if res.Pass {
		t.Fatalf("缺件时不该 PASS：\n%s", res.Text)
	}
	if !strings.Contains(res.Text, "server-bin") || !strings.Contains(res.Text, "清单") {
		t.Errorf("报告里要点明缺的是哪个包、缺在清单里：\n%s", res.Text)
	}
	if !strings.Contains(res.Text, "汇总：FAIL") {
		t.Errorf("报告里要有 FAIL 汇总：\n%s", res.Text)
	}
}

// ---------- 用例：sha256 校验失败 → FAIL 且给出原因 ----------

func TestChecksumMismatchFailsWithReason(t *testing.T) {
	root := t.TempDir()
	cli := fakeCLIBytes(t)
	bin := fakeBinZip(t, cli)
	// 清单里写一个与包体不符的哈希 —— 下载器必须据此拒绝。
	pkgs := []fakePkg{binPkg(bin, strings.Repeat("0", 64))}
	manifest := manifestJSON(t, pkgs)

	primary := newFakeSource(t)
	serveOn(t, primary, "main", pkgs, manifest)
	writeSources(t, root, primary.URL())

	res := RunScenario(root, Options{Case: CaseEmpty, AllowSetup: true})
	if res.Pass {
		t.Fatalf("校验失败时不该 PASS：\n%s", res.Text)
	}
	if !strings.Contains(res.Text, "校验失败") {
		t.Errorf("报告里要点明是 sha256 校验失败：\n%s", res.Text)
	}
	if _, err := os.Stat(filepath.Join(root, "server", "work", "dfo-lan", "bin", "wireprobe-pvf.exe")); err == nil {
		t.Errorf("校验失败的东西不该落地")
	}
}

// ---------- 用例：源不可达 → 如实报错 + 无残留（PASS = 行为符合预期） ----------

func TestNoNetworkFailsHonestlyAndNoResidue(t *testing.T) {
	root := t.TempDir()
	res := RunScenario(root, Options{Case: CaseNoNetwork, AllowSetup: true})
	// 这个用例期待的就是"明确失败"：PASS 的含义是"失败处理符合预期"（如实报错 + 无残留），
	// 不是"补齐成功"。判定项把它们逐条记下来了，退出码仍旧只由判定项决定。
	if !res.Pass {
		t.Fatalf("失败处理符合预期时应判 PASS：\n%s", res.Text)
	}
	if !strings.Contains(res.Text, "取不到") {
		t.Errorf("报告里要有如实报错（点明源与原因）：\n%s", res.Text)
	}
	if strings.Contains(res.Text, "已回退备用源") || strings.Contains(res.Text, "主源与备用源都取不到") {
		t.Errorf("不该再出现任何回退/合并报错的字样：\n%s", res.Text)
	}
	if checkFailed(res, "补齐链路按预期失败（唯一的源不可达）") ||
		checkFailed(res, "报错点明源与原因（不静默、不换源）") {
		t.Errorf("这两条判定都该通过：\n%s", res.Text)
	}
	// 没有下载半成品：目录里只该有自检自己写的设置文件，以及**内置在启动器 exe 里**、
	// 由"准备环境"按需释放的那些（configs/** 与 cmd/wireprobe/testdata/**）。
	// 2026-10-05 追加：这两批文件改成内置（internal/embedded）之后，任何一个动作的第一步都会
	// 把它们铺到包根 —— 那是与"网络取包失败"无关的有意行为，不该算残留。
	var left []string
	_ = filepath.WalkDir(root, func(path string, d os.DirEntry, err error) error {
		if err != nil || d.IsDir() {
			return nil
		}
		rel, _ := filepath.Rel(root, path)
		left = append(left, filepath.ToSlash(rel))
		return nil
	})
	sort.Strings(left)
	var unexpected []string
	for _, rel := range left {
		if rel == "launcher.settings.json" {
			continue
		}
		if embedded.Has(embedded.RelFromPackPath(rel)) {
			continue
		}
		unexpected = append(unexpected, rel)
	}
	if len(unexpected) != 0 {
		t.Errorf("失败后不该留下下载半成品，实际留下：%v", unexpected)
	}
	if len(left) == 0 || !contains(left, "launcher.settings.json") {
		t.Errorf("自检自己的设置文件应当在：%v", left)
	}
	if len(residue(root)) != 0 {
		t.Errorf("残留判定应为空，实际：%v", residue(root))
	}
}

// ---------- 安全红线：不在自检自己造的目录里，不许改设置 ----------

func TestNoNetworkRefusesOutsideSandbox(t *testing.T) {
	root := t.TempDir() // 目录名不是 df-playersim-*，且 AllowSetup=false
	res := RunScenario(root, Options{Case: CaseNoNetwork})
	if res.Pass {
		t.Fatalf("拒绝改动的用例不该 PASS：\n%s", res.Text)
	}
	if !strings.Contains(res.Text, "拒绝改动") {
		t.Errorf("报告里要写明为什么拒绝：\n%s", res.Text)
	}
	if _, err := os.Stat(filepath.Join(root, "launcher.settings.json")); err == nil {
		t.Fatalf("真实目录里的设置文件被动过了 —— 这是红线的破坏")
	}
}

// ---------- 用例：offline 零下载（用替身计数证明） ----------

func TestOfflineCaseMakesNoNetworkRequests(t *testing.T) {
	root := t.TempDir()
	cli := fakeCLIBytes(t)
	// 造一份"离线自用包"：里面自带启动器 exe、服务端程序与配置。
	pack := buildZip(t, map[string][]byte{
		"DFO-115US单机一键启动器.exe":                         []byte("MZ 离线包自带的启动器（单测替身）"),
		"launcher.settings.json":                       []byte(`{"update":{"endpoint":"https://example.invalid/x"}}`),
		"server/work/dfo-lan/bin/wireprobe-pvf.exe":    bytes.Repeat([]byte("P"), 2048),
		"server/work/dfo-lan/bin/dfolauncher.exe":      cli,
		"server/work/dfo-lan/configs/pvf-default.json": []byte(`{"binary":"bin/wireprobe-pvf.exe"}`),
	})
	zipPath := filepath.Join(t.TempDir(), "DFO-115US-离线自用包-20261005.zip")
	if err := os.WriteFile(zipPath, pack, 0o644); err != nil {
		t.Fatalf("写离线包失败：%v", err)
	}

	// "源"是计数替身：offline 用例一个请求都不该发。
	primary := newFakeSource(t)

	res := RunScenario(root, Options{
		Case:          CaseOffline,
		AllowSetup:    true,
		OfflinePack:   zipPath,
		BlockedSource: primary.URL(),
	})
	if !res.Pass {
		t.Fatalf("期望 PASS，实际 FAIL：\n%s", res.Text)
	}
	if primary.requests() != 0 {
		t.Fatalf("offline 用例不该发任何网络请求，替身收到 %d 个请求", primary.requests())
	}
	if !strings.Contains(res.Text, "零下载（补齐链路 installed=false）") {
		t.Errorf("报告里要有零下载判定：\n%s", res.Text)
	}
	if !strings.Contains(res.Text, "包 server-bin") {
		t.Errorf("报告里要逐个包说明（哪怕本轮没下载）：\n%s", res.Text)
	}
}

// ---------- Gate：没有一个可用的启动器 exe 时明确 FAIL ----------

func TestGateFailsWithoutLauncherExe(t *testing.T) {
	res, err := Gate(Options{
		Case:     CaseEmpty,
		ExePath:  filepath.Join(t.TempDir(), "不存在.exe"),
		TempBase: t.TempDir(),
	})
	if err != nil {
		t.Fatalf("Gate 不该返回硬错误：%v", err)
	}
	if res.Pass {
		t.Fatalf("没有启动器 exe 时不该 PASS：\n%s", res.Text)
	}
	if !strings.Contains(res.Text, "找不到启动器 exe") {
		t.Errorf("报告里要写明原因：\n%s", res.Text)
	}
}

// ---------- 参数解析 ----------

func TestParseCaseAndRunner(t *testing.T) {
	for _, in := range []string{"", "empty", " EMPTY ", "offline", "no-network", "bad-primary"} {
		if _, ok := ParseCase(in); !ok {
			t.Errorf("ParseCase(%q) 应该被接受", in)
		}
	}
	for _, in := range []string{"nope", "empty2", "no_network"} {
		if _, ok := ParseCase(in); ok {
			t.Errorf("ParseCase(%q) 应该被拒绝", in)
		}
	}
	if got, _ := ParseCase(""); got != CaseEmpty {
		t.Errorf("空串应等于 empty，得到 %q", got)
	}
	for _, in := range []string{"", "inproc", "exe", "auto"} {
		if _, ok := ParseRunner(in); !ok {
			t.Errorf("ParseRunner(%q) 应该被接受", in)
		}
	}
	if _, ok := ParseRunner("shell"); ok {
		t.Errorf("ParseRunner(\"shell\") 应该被拒绝")
	}
}