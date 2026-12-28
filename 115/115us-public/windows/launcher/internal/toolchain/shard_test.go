package toolchain

// gopath-mod 分片拼装的单测：全部对着本地 httptest 替身源，不碰真网络。
//
// 背景（2026-10-05 交接 docs/todo/launcher-gopath-mod-handover.md）：依赖缓存包
// tools/tools-gopath-mod.zip 已涨到 65,731,473 B，单次 git push 会被远端断开
// （send-pack: unexpected disconnect while reading sideband packet），所以发布源只存它的
// 分片（tools/tools-gopath-mod.zip.part01 … .part04，每片 16 MiB），成品不入库。启动器必须能
// 「取不到整包 → 取分片 → 按名称顺序拼接 → 按清单 size+sha256 校验 → 解压」，
// 否则玩家端点「从源码编译」在主源坏掉/断网时依然缺依赖缓存。
//
// 分片语义照抄发布源的参考实现 scripts/assemble-gopath-mod.ps1：
// 名称 .partNN（两位补零）、按名称顺序拼接、总字节数 == 清单 size 且 sha256 == 清单 sha256、
// 幂等（目标已就绪且一致时零写入）、失败时给出期望/实际。
//
// 2026-10-05 业主口径「并发和断点可以做」，本文件多钉三件事（都对着"海外源 + 4 × 16 MiB"的现场）：
//   - 并发：在飞分片请求必须 > 1 且 ≤ shardConcurrency（改前恒为 1）；
//   - 断点：盘上的完整片/半截片一律复用，半截片用 Range 只补缺的那一段；
//   - 陈旧残留：超大/旧版本的残留丢掉重来，最终产物永远按清单校验。

import (
	"bytes"
	"context"
	"encoding/json"
	"fmt"
	"io"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"sync"
	"testing"
	"time"

	"dfolauncher/internal/logbus"
	"dfolauncher/internal/update"
)

// gopathModZip 造一份"模块缓存"替身包 —— 解压后必须长出 tools/gopath/pkg/mod（清单的 check）。
func gopathModZip(t *testing.T) []byte {
	t.Helper()
	return buildZipBytes(t, map[string]string{
		"gopath/pkg/mod/example.com/x@v1.0.0/go.mod": "module example.com/x\n",
		"gopath/pkg/mod/cache/download/lock":         "lock",
	})
}

// shardPkg 是分片用例的清单条目（size/sha256 都取真值，所以"装成功"本身就是校验通过的证据）。
func shardPkg(zip []byte) Package {
	return Package{
		Name: "gopath-mod", URL: "tools/tools-gopath-mod.zip",
		Size: int64(len(zip)), SHA256: sha256Hex(zip), Files: 2,
		Check: "tools/gopath/pkg/mod", Target: "tools",
	}
}

// partName 独立地写出分片名的约定（两位补零）。
//
// 刻意**不**调用实现里的辅助函数：否则"实现把命名写错了"会被测试跟着一起错过去 ——
// 这条约定是发布源与启动器之间的接口，测试必须自己钉住它。
func partName(i int) string { return fmt.Sprintf(".part%02d", i) }

// splitBlob 把整包切成 n 片：每片 ceil(len/n) 字节，尾片吃剩下的（**不更长**）。
//
// 形状照发布源的真实现场：现场是 16,777,216 ×3 + 尾片 15,399,825 —— 即"定长片 + 不更长的尾片"。
// 启动器据此估算"至少还要取几片"（见 shardSession.launch）：尾片更长时估多一片，只会多打一个
// 探测请求（源上没有那一片就是 404，装配到清单 size 够就停，结果不受影响）。
func splitBlob(b []byte, n int) [][]byte {
	if n <= 0 {
		return nil
	}
	chunk := (len(b) + n - 1) / n
	if chunk == 0 {
		chunk = 1
	}
	var out [][]byte
	for start := 0; start < len(b); start += chunk {
		end := start + chunk
		if end > len(b) {
			end = len(b)
		}
		out = append(out, b[start:end])
	}
	return out
}

// concat 按顺序拼回一整块（测试里独立算"实际值"用）。
func concat(parts [][]byte) []byte {
	var out []byte
	for _, p := range parts {
		out = append(out, p...)
	}
	return out
}

// shardSource 是一个替身发布源：提供 tools/manifest.json、可选的整包、以及若干分片，并统计访问。
//
// 它**不实现 Range**（一律 200 全量）：用来钉"不依赖续传"的那些既有语义（整包优先、缺片报错、
// 上限之外不请求…）。要验续传的用例用下面的 rangeSource。
type shardSource struct {
	srv   *httptest.Server
	mu    sync.Mutex
	hits  map[string]int
	files map[string][]byte
}

// newShardSource 起一个替身源。whole 非 nil 时提供整包（验"整包优先"）；
// parts[i] 是第 i+1 片（nil = 这一片不存在）→ 用来造"分片不全"。
func newShardSource(t *testing.T, m Manifest, whole []byte, parts [][]byte) *shardSource {
	t.Helper()
	f := &shardSource{hits: map[string]int{}, files: map[string][]byte{}}
	doc, err := json.Marshal(m)
	if err != nil {
		t.Fatal(err)
	}
	const prefix = "/-/raw/master/"
	f.files[prefix+"tools/manifest.json"] = doc
	if len(m.Packages) > 0 {
		base := m.Packages[0].URL
		if whole != nil {
			f.files[prefix+base] = whole
		}
		for i, p := range parts {
			if p == nil {
				continue
			}
			f.files[prefix+base+partName(i+1)] = p
		}
	}
	f.srv = httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		f.mu.Lock()
		f.hits[r.URL.Path]++
		body, ok := f.files[r.URL.Path]
		f.mu.Unlock()
		if !ok {
			http.NotFound(w, r)
			return
		}
		_, _ = w.Write(body)
	}))
	t.Cleanup(f.srv.Close)
	return f
}

// rawURL 给出替身源上某个相对路径的完整地址（直接调下载层时用）。
func (f *shardSource) rawURL(rel string) string { return f.srv.URL + "/-/raw/master/" + rel }

// hitsFor 返回某个相对路径被打了几次（"整包优先""上限之外不请求"都靠它证明）。
func (f *shardSource) hitsFor(rel string) int {
	f.mu.Lock()
	defer f.mu.Unlock()
	return f.hits["/-/raw/master/"+rel]
}

// total 返回替身源一共被打了几次。
func (f *shardSource) total() int {
	f.mu.Lock()
	defer f.mu.Unlock()
	n := 0
	for _, v := range f.hits {
		n += v
	}
	return n
}

// rangeSource 是会**按 HTTP 语义服务 Range** 的替身源（比 shardSource 真），用于验续传与并发：
//   - 支持 Range：206 + Content-Range（起点越过末尾回 416 + "bytes */total"）；
//   - ignoreRange=true 时一律回 200 全量（服务端/中间层不认 Range 的形态）；
//   - mangleRange=true 时把 Range 请求答成"从 0 开始的 206"（中间层改写 Range 的形态）；
//   - 统计每个路径的请求次数、收到的 Range 头、真正送出去的字节数，以及在飞请求的峰值。
type rangeSource struct {
	srv         *httptest.Server
	mu          sync.Mutex
	files       map[string][]byte
	hits        map[string]int
	ranges      map[string][]string
	sent        map[string]int64
	inFlight    int
	maxInFlight int
	ignoreRange bool
	mangleRange bool
	before      func(*http.Request) // 进入 handler 后、回字节之前的钩子（造并发闸门用）
}

// rangeOpts 是替身源的几个"坏行为"开关（零值 = 规规矩矩按 Range 服务）。
type rangeOpts struct {
	ignoreRange bool
	mangleRange bool
	before      func(*http.Request)
}

// newRangeSource 起一个按 Range 语义服务的替身源。files 的键是 raw 路径（含 /-/raw/master/）。
func newRangeSource(t *testing.T, files map[string][]byte, opts rangeOpts) *rangeSource {
	t.Helper()
	f := &rangeSource{
		files: files, ignoreRange: opts.ignoreRange, mangleRange: opts.mangleRange, before: opts.before,
		hits: map[string]int{}, ranges: map[string][]string{}, sent: map[string]int64{},
	}
	f.srv = httptest.NewServer(http.HandlerFunc(f.handle))
	t.Cleanup(f.srv.Close)
	return f
}

// newShardRangeSource 是"只服务某个包的分片"的便利构造（base 是清单里的 url，如 tools/x.zip）。
func newShardRangeSource(t *testing.T, base string, whole []byte, parts [][]byte, opts rangeOpts) *rangeSource {
	t.Helper()
	const prefix = "/-/raw/master/"
	files := map[string][]byte{}
	if whole != nil {
		files[prefix+base] = whole
	}
	for i, p := range parts {
		if p == nil {
			continue
		}
		files[prefix+base+partName(i+1)] = p
	}
	return newRangeSource(t, files, opts)
}

func (f *rangeSource) handle(w http.ResponseWriter, r *http.Request) {
	path := r.URL.Path
	f.mu.Lock()
	f.hits[path]++
	if rng := r.Header.Get("Range"); rng != "" {
		f.ranges[path] = append(f.ranges[path], rng)
	}
	f.inFlight++
	if f.inFlight > f.maxInFlight {
		f.maxInFlight = f.inFlight
	}
	f.mu.Unlock()
	defer func() {
		f.mu.Lock()
		f.inFlight--
		f.mu.Unlock()
	}()
	// 闸门**在锁外**（它会阻塞）：否则第一个请求就会把替身源锁死，谁也进不来。
	if f.before != nil && strings.Contains(path, ".part") {
		// 只对分片请求上闸门（整包/manifest 不参与"并发几片"的观测）。
		f.before(r)
	}

	f.mu.Lock()
	body, ok := f.files[path]
	f.mu.Unlock()
	if !ok {
		http.NotFound(w, r)
		return
	}
	rng := r.Header.Get("Range")
	if rng == "" || f.ignoreRange {
		w.Header().Set("Content-Length", strconv.Itoa(len(body)))
		w.WriteHeader(http.StatusOK)
		f.countSent(path, int64(len(body)))
		_, _ = w.Write(body)
		return
	}
	if f.mangleRange {
		// 中间层把 Range 抹了却仍回 206、且区间从 0 开始：客户端要是照着"续传"写就会拼出错片。
		w.Header().Set("Content-Range", fmt.Sprintf("bytes 0-%d/%d", len(body)-1, len(body)))
		w.Header().Set("Content-Length", strconv.Itoa(len(body)))
		w.WriteHeader(http.StatusPartialContent)
		f.countSent(path, int64(len(body)))
		_, _ = w.Write(body)
		return
	}
	start, err := strconv.ParseInt(strings.TrimSuffix(strings.TrimPrefix(rng, "bytes="), "-"), 10, 64)
	if err != nil || start < 0 {
		http.Error(w, "bad range", http.StatusBadRequest)
		return
	}
	if start >= int64(len(body)) {
		w.Header().Set("Content-Range", fmt.Sprintf("bytes */%d", len(body)))
		w.WriteHeader(http.StatusRequestedRangeNotSatisfiable)
		return
	}
	rest := body[start:]
	w.Header().Set("Content-Range", fmt.Sprintf("bytes %d-%d/%d", start, len(body)-1, len(body)))
	w.Header().Set("Content-Length", strconv.Itoa(len(rest)))
	w.WriteHeader(http.StatusPartialContent)
	f.countSent(path, int64(len(rest)))
	_, _ = w.Write(rest)
}

func (f *rangeSource) countSent(path string, n int64) {
	f.mu.Lock()
	f.sent[path] += n
	f.mu.Unlock()
}

func (f *rangeSource) rawURL(rel string) string { return f.srv.URL + "/-/raw/master/" + rel }

func (f *rangeSource) hitsFor(rel string) int {
	f.mu.Lock()
	defer f.mu.Unlock()
	return f.hits["/-/raw/master/"+rel]
}

// rangesFor 返回某个路径收到的全部 Range 头（按到达顺序）。
func (f *rangeSource) rangesFor(rel string) []string {
	f.mu.Lock()
	defer f.mu.Unlock()
	return append([]string(nil), f.ranges["/-/raw/master/"+rel]...)
}

// sentFor 返回某个路径真正送出去的 body 字节数（验"只补了缺的那一段"）。
func (f *rangeSource) sentFor(rel string) int64 {
	f.mu.Lock()
	defer f.mu.Unlock()
	return f.sent["/-/raw/master/"+rel]
}

func (f *rangeSource) maxInflight() int {
	f.mu.Lock()
	defer f.mu.Unlock()
	return f.maxInFlight
}

// shardLeftovers 列出下载落点旁边的分片残留（成功之后必须为空）。
func shardLeftovers(dest string) []string {
	var out []string
	entries, err := os.ReadDir(filepath.Dir(dest))
	if err != nil {
		return out
	}
	for _, e := range entries {
		if strings.Contains(e.Name(), ".shard") {
			out = append(out, e.Name())
		}
	}
	return out
}

// 只有分片、没有整包 → 依次取片、按名称顺序拼装、按清单校验、解压后 check 成立。
func TestShardAssemblyOnlyPartsAvailable(t *testing.T) {
	root := t.TempDir()
	zip := gopathModZip(t)
	pkg := shardPkg(zip)
	src := newShardSource(t, Manifest{Schema: 1, Packages: []Package{pkg}}, nil, splitBlob(zip, 3))
	// 备用源与主源同址 → 视为没有备用源：成功/失败都只归主源，不被"两源都失败"包一层。
	writeSources(t, root, src.srv.URL)

	log := logbus.New(80)
	out, err := EnsurePackagesForce(context.Background(), root, []string{pkg.Name}, log, nil)
	if err != nil {
		t.Fatalf("只有分片时也该装成功：%v\n日志：\n%s", err, logText(log))
	}
	if !out.Installed {
		t.Fatal("应当真的装过东西（Installed=true）")
	}
	// check 成立 = 解压确实发生了：tools/gopath/pkg/mod 在盘上（buildenv 的 HaveModCache 看的就是它）。
	if _, err := os.Stat(filepath.Join(root, "tools", "gopath", "pkg", "mod")); err != nil {
		t.Fatalf("解压后应当有 tools/gopath/pkg/mod：%v", err)
	}
	if body := readFile(t, filepath.Join(root, "tools", "gopath", "pkg", "mod", "example.com", "x@v1.0.0", "go.mod")); !strings.Contains(body, "example.com/x") {
		t.Fatalf("解压内容不符：%q", body)
	}
	// 整包优先：先试整包（404），再按名称顺序取 3 片。
	if src.hitsFor(pkg.URL) == 0 {
		t.Error("应当先试整包")
	}
	for i := 1; i <= 3; i++ {
		if src.hitsFor(pkg.URL+partName(i)) == 0 {
			t.Errorf("应当取过第 %d 片 %s", i, partName(i))
		}
	}
	if src.hitsFor(pkg.URL+partName(4)) != 0 {
		t.Error("清单 size 已凑够，不该再试第 4 片")
	}
	if text := logText(log); !strings.Contains(text, "分片") {
		t.Errorf("日志里应当写明走的是分片拼装：\n%s", text)
	}
	// 再强制取一次仍然成功：每次 ensure/build 都能重放，不依赖上一轮盘上残留的 zip。
	if _, err := EnsurePackagesForce(context.Background(), root, []string{pkg.Name}, logbus.New(20), nil); err != nil {
		t.Fatalf("第二次强制取包也该成功：%v", err)
	}
}

// 整包在的时候行为与改前完全一致，且**一个分片都不许碰**（零回归）。
func TestWholePackagePreferredOverParts(t *testing.T) {
	root := t.TempDir()
	zip := gopathModZip(t)
	pkg := shardPkg(zip)
	parts := splitBlob(zip, 3)
	src := newShardSource(t, Manifest{Schema: 1, Packages: []Package{pkg}}, zip, parts)
	writeSources(t, root, src.srv.URL)

	out, err := EnsurePackagesForce(context.Background(), root, []string{pkg.Name}, logbus.New(40), nil)
	if err != nil {
		t.Fatalf("整包在的时候必须成功（零回归）：%v", err)
	}
	if !out.Installed {
		t.Fatal("应当真的装过东西")
	}
	if src.hitsFor(pkg.URL) == 0 {
		t.Error("应当取整包")
	}
	for i := 1; i <= 3; i++ {
		if n := src.hitsFor(pkg.URL + partName(i)); n != 0 {
			t.Errorf("整包可用时不该碰分片 %s（被打 %d 次）", partName(i), n)
		}
	}
	if _, err := os.Stat(filepath.Join(root, "tools", "gopath", "pkg", "mod")); err != nil {
		t.Fatalf("解压后应当有 check 目录：%v", err)
	}
}

// 只有 2/4 片 → 明确报错（点名包与缺的那一片），且**成品包与拼装中间物**一个都不留。
//
// 留下的只允许是分片残留（完整片/半截片）：那是断点续传的起点（业主跨国取 64 MB，
// 失败一次就从零开始是不能接受的），但它绝不能长得像"已就绪的包"。
func TestShardAssemblyReportsMissingPartAndLeavesNoCache(t *testing.T) {
	root := t.TempDir()
	zip := gopathModZip(t)
	pkg := shardPkg(zip)
	parts := splitBlob(zip, 4)
	src := newShardSource(t, Manifest{Schema: 1, Packages: []Package{pkg}}, nil, parts[:2])
	writeSources(t, root, src.srv.URL)

	log := logbus.New(80)
	_, err := EnsurePackagesForce(context.Background(), root, []string{pkg.Name}, log, nil)
	if err == nil {
		t.Fatal("分片不全必须报错（绝不静默半成品）")
	}
	msg := err.Error()
	for _, want := range []string{pkg.Name, partName(3), "2 片"} {
		if !strings.Contains(msg, want) {
			t.Errorf("报错里应当有 %q，实际：\n%s", want, msg)
		}
	}
	// 原子性：成品包与拼装中间物一个都不许留 —— 避免"下次 stat 到文件就以为已就位"。
	for _, rel := range []string{"tools/gopath-mod.zip", "tools/gopath-mod.zip.assembling"} {
		if _, err := os.Stat(filepath.Join(root, filepath.FromSlash(rel))); !os.IsNotExist(err) {
			t.Errorf("失败时不该留下 %s（err=%v）", rel, err)
		}
	}
	// 留下的必须是分片残留（.shardNN / .shardNN.part）——那是下一轮的续传起点。
	if entries, err := os.ReadDir(filepath.Join(root, "tools")); err == nil {
		for _, e := range entries {
			if !strings.Contains(e.Name(), ".shard") {
				t.Errorf("失败时只允许留下分片残留，实际留下 %s", e.Name())
			}
		}
	}
	if _, err := os.Stat(filepath.Join(root, "tools", "gopath", "pkg", "mod")); !os.IsNotExist(err) {
		t.Error("失败时不该解压出依赖缓存")
	}
	if text := logText(log); !strings.Contains(text, "分片") {
		t.Errorf("日志里应当留下分片拼装的记录：\n%s", text)
	}
}

// 分片里翻一位（长度不变）→ 必须由 sha256 拦下，并给出期望值与实际值。
func TestShardAssemblyHashMismatchReportsExpectedAndActual(t *testing.T) {
	root := t.TempDir()
	zip := gopathModZip(t)
	pkg := shardPkg(zip)
	parts := splitBlob(zip, 3)
	tampered := append([][]byte(nil), parts...)
	bad := append([]byte(nil), parts[1]...)
	bad[0] ^= 0xFF // 只翻一位：总字节数不变，所以"大小"这一关过得去，必须由哈希拦下
	tampered[1] = bad
	src := newShardSource(t, Manifest{Schema: 1, Packages: []Package{pkg}}, nil, tampered)
	writeSources(t, root, src.srv.URL)

	_, err := EnsurePackagesForce(context.Background(), root, []string{pkg.Name}, logbus.New(40), nil)
	if err == nil {
		t.Fatal("分片内容被改一位必须报哈希不符")
	}
	msg := err.Error()
	gotSHA := sha256Hex(concat(tampered))
	for _, want := range []string{pkg.SHA256, gotSHA, "期望", "实际", pkg.Name, "3 片"} {
		if !strings.Contains(msg, want) {
			t.Errorf("报错里应当有 %q，实际：\n%s", want, msg)
		}
	}
	if _, err := os.Stat(filepath.Join(root, "tools", "gopath-mod.zip")); !os.IsNotExist(err) {
		t.Error("校验没过时不该把拼装产物落位")
	}
	if _, err := os.Stat(filepath.Join(root, "tools", "gopath", "pkg", "mod")); !os.IsNotExist(err) {
		t.Error("校验没过时不该解压")
	}
}

// 分片数超过硬上限（16）→ 明确拒绝，且上限之外的分片一次都不许请求（防呆）。
func TestShardAssemblyRefusesMoreThanCapParts(t *testing.T) {
	root := t.TempDir()
	zip := gopathModZip(t)
	pkg := shardPkg(zip)
	parts := splitBlob(zip, 17) // 17 片：总字节数要靠第 17 片才凑齐
	src := newShardSource(t, Manifest{Schema: 1, Packages: []Package{pkg}}, nil, parts)
	writeSources(t, root, src.srv.URL)

	_, err := EnsurePackagesForce(context.Background(), root, []string{pkg.Name}, logbus.New(40), nil)
	if err == nil {
		t.Fatal("分片数超过上限必须报错（不能无限试下去）")
	}
	msg := err.Error()
	for _, want := range []string{pkg.Name, "超过上限", "16 片"} {
		if !strings.Contains(msg, want) {
			t.Errorf("报错里应当有 %q，实际：\n%s", want, msg)
		}
	}
	if n := src.hitsFor(pkg.URL + partName(17)); n != 0 {
		t.Errorf("超过上限的分片不该被请求，实际 %d 次", n)
	}
	if _, err := os.Stat(filepath.Join(root, "tools", "gopath-mod.zip")); !os.IsNotExist(err) {
		t.Error("失败时不该把拼装产物落位")
	}
}

// 连分片都没有 → 报**整包**的失败原因，而不是"分片取不到"这种中间步骤的说法
// （回退判据与玩家据此行动都依赖真原因）。
func TestShardFallbackKeepsWholePackageErrorWhenNoPartsExist(t *testing.T) {
	root := t.TempDir()
	zip := gopathModZip(t)
	pkg := shardPkg(zip)
	src := newShardSource(t, Manifest{Schema: 1, Packages: []Package{pkg}}, nil, nil)
	writeSources(t, root, src.srv.URL)

	_, err := EnsurePackagesForce(context.Background(), root, []string{pkg.Name}, logbus.New(40), nil)
	if err == nil {
		t.Fatal("什么都没有时必须报错")
	}
	msg := err.Error()
	if !strings.Contains(msg, "HTTP 404") {
		t.Errorf("报错应当保留整包取不到的原因：\n%s", msg)
	}
	if strings.Contains(msg, partName(1)) {
		t.Errorf("没有分片时不该拿分片错误盖住整包的原因：\n%s", msg)
	}
}

// 幂等（参考实现 assemble-gopath-mod.ps1 的"已就绪则零写入"）：拼好之后再来一次，
// 一个请求都不发、一个字节都不重写。
func TestShardAssemblyIsIdempotentNoRewrite(t *testing.T) {
	root := t.TempDir()
	zip := gopathModZip(t)
	pkg := shardPkg(zip)
	src := newShardSource(t, Manifest{Schema: 1, Packages: []Package{pkg}}, nil, splitBlob(zip, 4))

	dest := filepath.Join(root, "tools", pkg.Name+".zip")
	url := src.rawURL(pkg.URL)
	used, err := fetchPackage(context.Background(), update.NewDownloader(), url, dest, pkg, logbus.New(20), nil)
	if err != nil {
		t.Fatalf("第一次拼装应当成功：%v", err)
	}
	if used != 4 {
		t.Fatalf("第一次应当用了 4 片，实际 %d", used)
	}
	sum, err := update.FileSHA256(dest)
	if err != nil || !strings.EqualFold(sum, pkg.SHA256) {
		t.Fatalf("拼装产物应当与清单一致：%v %s", err, sum)
	}
	before := src.total()
	used2, err2 := fetchPackage(context.Background(), update.NewDownloader(), url, dest, pkg, logbus.New(20), nil)
	if err2 != nil {
		t.Fatalf("第二次应当是 no-op：%v", err2)
	}
	if used2 != 0 {
		t.Errorf("第二次不该再用分片拼装，实际 %d 片", used2)
	}
	if after := src.total(); after != before {
		t.Fatalf("第二次不该再发任何请求（%d → %d）", before, after)
	}
}

// 整包那条路本来就有 `<dest>.part` 断点续传（update.Downloader.Fetch）—— 这里钉住它没被
// 分片那条路带坏：盘上有半截整包时，只补缺的那一段，不重下前面几 MiB。
func TestWholePackageResumesFromPartialWithoutRedownload(t *testing.T) {
	root := t.TempDir()
	zip := gopathModZip(t)
	pkg := shardPkg(zip)
	src := newShardRangeSource(t, pkg.URL, zip, nil, rangeOpts{})

	dest := filepath.Join(root, "tools", pkg.Name+".zip")
	half := len(zip) / 2
	if half == 0 {
		t.Fatal("夹具太小，切不出半截整包")
	}
	writeBytesAt(t, dest+".part", zip[:half])

	if _, err := fetchPackage(context.Background(), update.NewDownloader(), src.rawURL(pkg.URL), dest, pkg, logbus.New(40), nil); err != nil {
		t.Fatalf("整包断点续传应当成功：%v", err)
	}
	if rng := src.rangesFor(pkg.URL); len(rng) != 1 || rng[0] != fmt.Sprintf("bytes=%d-", half) {
		t.Errorf("整包续传应当带 Range: bytes=%d-，实际 %v", half, rng)
	}
	if got, want := src.sentFor(pkg.URL), int64(len(zip)-half); got != want {
		t.Errorf("整包只该补下缺的后半段：期望 %d 字节，实际 %d", want, got)
	}
	if body := readBytes(t, dest); !bytes.Equal(body, zip) {
		t.Error("续传拼出来的整包必须与清单逐字节一致")
	}
	if _, err := os.Stat(dest + ".part"); !os.IsNotExist(err) {
		t.Error("成功后不该留下 .part")
	}
}

// 并发取片：在飞分片请求必须 > 1（真的并发）且 ≤ shardConcurrency（不失控），
// 拼装结果与清单逐字节一致，进度按整包口径单调走到清单 size，每片都在日志里露过面。
// 改前这里是"一片接一片"，在飞恒为 1 —— 这条用例必失败。
func TestShardParallelDownloadsWithinBound(t *testing.T) {
	for _, bound := range []int{2, 3} {
		bound := bound
		t.Run(fmt.Sprintf("bound=%d", bound), func(t *testing.T) {
			old := shardConcurrency
			shardConcurrency = bound
			t.Cleanup(func() { shardConcurrency = old })

			root := t.TempDir()
			zip := gopathModZip(t)
			pkg := shardPkg(zip)
			parts := splitBlob(zip, 4)

			// 闸门：让分片请求在 handler 里"集合" —— 凑够"并发上限"那么多片同时在飞就全体放行
			// （这一波本来就该一次发满：4 片时第一片量长度、剩下 3 片齐发）。
			// 这样"在飞 > 1"是**确定性观测**（不是靠调度碰运气碰出重叠）；反过来，改前那种
			// 一片接一片的实现永远凑不齐，只能等到超时。
			// 第一片（实现先单独取一片量出长度）直接放行；超时兜底保证 handler 一定会退出
			// （否则替身源的 Close 会一直等它）。
			var (
				gateMu   sync.Mutex
				arrived  int
				allClear = make(chan struct{})
				once     sync.Once
			)
			clear := func() { once.Do(func() { close(allClear) }) }
			gate := func(r *http.Request) {
				if strings.HasSuffix(r.URL.Path, partName(1)) {
					return
				}
				gateMu.Lock()
				arrived++
				n := arrived
				gateMu.Unlock()
				if n >= bound {
					clear() // 已经有"上限"那么多片同时在飞：这就是要证明的并发
					return
				}
				select {
				case <-allClear:
				case <-time.After(3 * time.Second): // 没有并发的实现：照样放行，由断言判死
				}
			}
			src := newShardRangeSource(t, pkg.URL, nil, parts, rangeOpts{before: gate})
			t.Cleanup(clear)

			dest := filepath.Join(root, "tools", pkg.Name+".zip")
			log := logbus.New(200)
			var mu sync.Mutex
			var last int64
			monotonic := true
			progress := func(_ string, done, _ int64) {
				mu.Lock()
				if done < last {
					monotonic = false
				}
				last = done
				mu.Unlock()
			}
			result := make(chan error, 1)
			go func() {
				_, err := fetchPackage(context.Background(), update.NewDownloader(), src.rawURL(pkg.URL), dest, pkg, log, progress)
				result <- err
			}()

			select {
			case err := <-result:
				if err != nil {
					t.Fatalf("分片并发取回应当成功：%v\n日志：\n%s", err, logText(log))
				}
			case <-time.After(60 * time.Second):
				t.Fatal("分片取回迟迟不结束")
			}

			got := src.maxInflight()
			t.Logf("在飞分片请求峰值 = %d（并发上限 %d）", got, bound)
			if got <= 1 || got > bound {
				t.Errorf("在飞分片请求应当 > 1 且 ≤ %d（并发上限），实际峰值 %d", bound, got)
			}
			if body := readBytes(t, dest); !bytes.Equal(body, zip) {
				t.Error("并发拼装的产物必须与清单逐字节一致")
			}
			mu.Lock()
			final, mono := last, monotonic
			mu.Unlock()
			if !mono {
				t.Error("进度必须单调不回退（并发取片也不能跳）")
			}
			if final != pkg.Size {
				t.Errorf("进度最终应当走到清单 size：%d != %d", final, pkg.Size)
			}
			text := logText(log)
			for i := 1; i <= 4; i++ {
				if !strings.Contains(text, pkg.URL+partName(i)) {
					t.Errorf("日志里应当有第 %d 片的记录（慢片要看得见）：\n%s", i, text)
				}
			}
			if left := shardLeftovers(dest); len(left) != 0 {
				t.Errorf("成功后不该留下分片残留：%v", left)
			}
		})
	}
}

// 断点续传：盘上已有 3 片完整 + 第 4 片半截（= 退出启动器时的形态）→
// 只补第 4 片缺的后半段、不重下已有的片，产物与清单逐字节一致，成功后不留残留。
// 改前那 3 片会被整个重下（旧实现根本不看 `.<name>.shardNN`）。
func TestShardResumeReusesCompleteLeftoversAndRange(t *testing.T) {
	root := t.TempDir()
	zip := gopathModZip(t)
	pkg := shardPkg(zip)
	parts := splitBlob(zip, 4)
	if len(parts) != 4 || len(parts[3]) < 2 {
		t.Fatalf("夹具形状不对：%d 片，尾片 %d 字节", len(parts), len(parts[len(parts)-1]))
	}
	src := newShardRangeSource(t, pkg.URL, nil, parts, rangeOpts{})

	dest := filepath.Join(root, "tools", pkg.Name+".zip")
	writeBytesAt(t, shardPath(dest, 1), parts[0])
	writeBytesAt(t, shardPath(dest, 2), parts[1])
	writeBytesAt(t, shardPath(dest, 3), parts[2])
	half := parts[3][:len(parts[3])/2]
	// 半截片沿用下载器的既有约定：<download target>.part。
	writeBytesAt(t, shardPath(dest, 4)+".part", half)

	log := logbus.New(200)
	used, err := fetchPackage(context.Background(), update.NewDownloader(), src.rawURL(pkg.URL), dest, pkg, log, nil)
	if err != nil {
		t.Fatalf("断点续传应当成功：%v\n日志：\n%s", err, logText(log))
	}
	if used != 4 {
		t.Fatalf("应当用满 4 片，实际 %d", used)
	}
	for i := 1; i <= 3; i++ {
		if n := src.hitsFor(pkg.URL + partName(i)); n != 0 {
			t.Errorf("盘上已有的第 %d 片不该再请求（被打 %d 次）", i, n)
		}
	}
	if rng := src.rangesFor(pkg.URL + partName(4)); len(rng) != 1 || rng[0] != fmt.Sprintf("bytes=%d-", len(half)) {
		t.Errorf("第 4 片应当带 Range: bytes=%d- 续传，实际 %v", len(half), rng)
	}
	if got, want := src.sentFor(pkg.URL+partName(4)), int64(len(parts[3])-len(half)); got != want {
		t.Errorf("第 4 片只该补下缺的后半段：期望 %d 字节，实际 %d", want, got)
	}
	if body := readBytes(t, dest); !bytes.Equal(body, zip) {
		t.Error("续传拼出来的包必须与清单逐字节一致")
	}
	if left := shardLeftovers(dest); len(left) != 0 {
		t.Errorf("成功后不该留下分片残留：%v", left)
	}
}

// 服务端不认 Range（回 200 全量）：那一片必须**干净重下**（绝不能接着半截片往后写），
// 而盘上其它完整片仍然零重下。日志里要说清"这一片从头重下"。
func TestShardResumeRestartsCleanlyWhenRangeIgnored(t *testing.T) {
	root := t.TempDir()
	zip := gopathModZip(t)
	pkg := shardPkg(zip)
	parts := splitBlob(zip, 4)
	src := newShardRangeSource(t, pkg.URL, nil, parts, rangeOpts{ignoreRange: true})

	dest := filepath.Join(root, "tools", pkg.Name+".zip")
	// 第 1 片的半截片是**错的字节**（上一版留下的）：接着写必然拼出错片。
	writeBytesAt(t, shardPath(dest, 1)+".part", bytes.Repeat([]byte{0xEE}, len(parts[0])/2))
	writeBytesAt(t, shardPath(dest, 2), parts[1])
	writeBytesAt(t, shardPath(dest, 3), parts[2])

	log := logbus.New(200)
	if _, err := fetchPackage(context.Background(), update.NewDownloader(), src.rawURL(pkg.URL), dest, pkg, log, nil); err != nil {
		t.Fatalf("服务端忽略 Range 时也应当成功（干净重下那一片）：%v\n日志：\n%s", err, logText(log))
	}
	if body := readBytes(t, dest); !bytes.Equal(body, zip) {
		t.Error("服务端忽略 Range 时那一必须整片重下，产物要与清单逐字节一致")
	}
	for i := 2; i <= 3; i++ {
		if n := src.hitsFor(pkg.URL + partName(i)); n != 0 {
			t.Errorf("盘上已有的第 %d 片不该再请求（被打 %d 次）", i, n)
		}
	}
	if text := logText(log); !strings.Contains(text, "不认续传") {
		t.Errorf("日志里应当说明服务端不认续传、这一片从头重下：\n%s", text)
	}
	if left := shardLeftovers(dest); len(left) != 0 {
		t.Errorf("成功后不该留下分片残留：%v", left)
	}
}

// 半截片比整包还大 = 不可能是本清单的片（旧残留 / 被写坏）→ 丢掉，**不带 Range** 整片重下。
// 改前会带着这个越界的起点去要 Range（服务端回 416），整包直接失败 —— 玩家只能自己去删文件。
func TestShardOversizedPartialIsDiscarded(t *testing.T) {
	root := t.TempDir()
	zip := gopathModZip(t)
	pkg := shardPkg(zip)
	parts := splitBlob(zip, 4)
	src := newShardRangeSource(t, pkg.URL, nil, parts, rangeOpts{})

	dest := filepath.Join(root, "tools", pkg.Name+".zip")
	writeBytesAt(t, shardPath(dest, 1)+".part", bytes.Repeat([]byte{0xAB}, len(zip)+4096))

	log := logbus.New(200)
	if _, err := fetchPackage(context.Background(), update.NewDownloader(), src.rawURL(pkg.URL), dest, pkg, log, nil); err != nil {
		t.Fatalf("超大的半截片应当被丢掉后从头取：%v\n日志：\n%s", err, logText(log))
	}
	if rng := src.rangesFor(pkg.URL + partName(1)); len(rng) != 0 {
		t.Errorf("超大的半截片不该被当成续传起点（却带了 Range %v）", rng)
	}
	if got, want := src.sentFor(pkg.URL+partName(1)), int64(len(parts[0])); got != want {
		t.Errorf("第 1 片应当整片重下：期望 %d 字节，实际 %d", want, got)
	}
	if body := readBytes(t, dest); !bytes.Equal(body, zip) {
		t.Error("产物必须与清单逐字节一致")
	}
	if text := logText(log); !strings.Contains(text, "比整包还大") {
		t.Errorf("日志里应当说明丢掉了不合口径的残留：\n%s", text)
	}
	if left := shardLeftovers(dest); len(left) != 0 {
		t.Errorf("成功后不该留下分片残留：%v", left)
	}
}

// 旧版本的残留（发布方换过 size/sha256）：片长一样、字节不对 ⇒ 拼装过不了清单校验，
// 必须丢掉全部残留、按源上的原样字节重来一遍（而不是让玩家卡在一个永远修不好的失败上）。
// 改前会拿旧半截片接着写，最后卡在哈希不符上。
func TestShardStaleLeftoversFromOlderPackageAreRefetched(t *testing.T) {
	root := t.TempDir()
	zip := gopathModZip(t)
	pkg := shardPkg(zip)
	parts := splitBlob(zip, 4)

	// 第 2 片的半截片是**上一版**的字节（长度一样、内容不对）—— 第 1 片的完整残留却是好的。
	// 这样旧实现会把旧半截片接着写完（拼出错片、最后卡在哈希不符上），而新实现必须丢掉全部
	// 残留、按源上的原样字节重来一遍。
	stale := append([]byte(nil), parts[1][:len(parts[1])/2]...)
	if len(stale) == 0 {
		t.Fatal("夹具太小，切不出半截片")
	}
	stale[0] ^= 0x5A
	src := newShardRangeSource(t, pkg.URL, nil, parts, rangeOpts{})

	dest := filepath.Join(root, "tools", pkg.Name+".zip")
	writeBytesAt(t, shardPath(dest, 1), parts[0]) // 有用的完整残留（新一轮该直接复用）
	writeBytesAt(t, shardPath(dest, 2)+".part", stale)

	log := logbus.New(200)
	// 重试那一路的进度不能倒着走（第一遍已经把进度推到接近 100%，第二遍从头下载）。
	var mu sync.Mutex
	var last int64
	monotonic := true
	progress := func(_ string, done, _ int64) {
		mu.Lock()
		if done < last {
			monotonic = false
		}
		last = done
		mu.Unlock()
	}
	if _, err := fetchPackage(context.Background(), update.NewDownloader(), src.rawURL(pkg.URL), dest, pkg, log, progress); err != nil {
		t.Fatalf("旧残留必须被丢掉重来，而不是卡在失败上：%v\n日志：\n%s", err, logText(log))
	}
	mu.Lock()
	final, mono := last, monotonic
	mu.Unlock()
	if !mono {
		t.Error("丢掉旧残留重来时进度也必须单调不回退")
	}
	if final != pkg.Size {
		t.Errorf("进度最终应当走到清单 size：%d != %d", final, pkg.Size)
	}
	if body := readBytes(t, dest); !bytes.Equal(body, zip) {
		t.Error("最终产物必须与**新**清单逐字节一致（旧片绝不能掺进去）")
	}
	if text := logText(log); !strings.Contains(text, "丢掉盘上的分片残留") {
		t.Errorf("日志里应当说明丢掉了旧残留重新取：\n%s", text)
	}
	if n := src.hitsFor(pkg.URL + partName(1)); n != 1 {
		t.Errorf("旧的第 1 片必须被完整重下（1 次），实际 %d 次", n)
	}
	if got, want := src.sentFor(pkg.URL+partName(1)), int64(len(parts[0])); got != want {
		t.Errorf("重下的第 1 片应当是完整一片：期望 %d 字节，实际 %d", want, got)
	}
}

// 取消：并发取片必须很快停下来（启动器在有些流程上会 abort 任务），
// 且**不能**留下"看起来已就绪"的包 —— 半截片要留着（下次 Range 接着写）。
//
// 这条用例原来是**时序依赖**的：替身源等 r.Context().Done()，谁先收尾全看调度 ——
//   - 顺序 A：客户端先看到取消 ⇒ 读 body 报错（context canceled / unexpected EOF）⇒ 保留半截片；
//   - 顺序 B：服务端先把响应收掉、客户端读到短读（io.EOF）⇒ 走进 shardOnce 的"声明长度不符"分支。
//
// 而那个分支当时**无条件 os.Remove(part)** —— 顺序 B 下断点被删，下一次从零开始
// （业主现场：跨国取 64 MB，手动中止一次就全白下）。所以这里改成三条**确定性**用例：
// 顺序 B 用注入层直接造（旧实现 100% 失败），顺序 A 用"在飞时取消"造，再证明留下的半截片真的能续。
func TestShardCancelMidDownloadLeavesResumablePartial(t *testing.T) {
	// 大夹具（3 MiB）：客户端绝无可能在一两次 Read 里把这半片吞完，"在飞时被取消"是真的，
	// 不是小夹具里"其实已经读完了"的假象。
	const blobSize = 3 << 20

	// 子用例 1（确定性）：取消落在"响应体在声明长度之前就结束"这条收尾顺序上
	// —— h2 的 END_STREAM 早到、或中间层把连接干净掐掉，客户端读到的是**短读**而不是取消错误。
	// 这正是原 flake 实际走到的那条：那时 shardOnce 的"声明长度不符"分支无条件 os.Remove(part)，
	// 断点被删（100% 复现，不靠调度）。
	//
	// 造法：注入一层 RoundTripper，把**第一次分片响应**的 body 截成半片后干净收尾
	// （io.EOF、不报错）—— 这就是真实网络里那条顺序本身，且完全确定，不再靠赌调度。
	t.Run("源先收尾留下断点", func(t *testing.T) {
		root := t.TempDir()
		zip := gopathModZip(t)
		pkg := shardPkg(zip)
		parts := splitBlob(zip, 4)
		half := len(parts[0]) / 2 // 客户端只会收到这么多

		srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
			if !strings.HasSuffix(r.URL.Path, partName(1)) {
				http.NotFound(w, r)
				return
			}
			// 服务端声明整片长度；body 由注入层在半片处干净结束。
			w.Header().Set("Content-Length", strconv.Itoa(len(parts[0])))
			w.WriteHeader(http.StatusOK)
			_, _ = w.Write(parts[0])
		}))
		t.Cleanup(srv.Close)

		dest := filepath.Join(root, "tools", pkg.Name+".zip")
		d := update.NewDownloader()
		base := d.Client.Transport
		if base == nil {
			base = http.DefaultTransport
		}
		var once sync.Once
		d.Client = &http.Client{Transport: roundTripperFunc(func(req *http.Request) (*http.Response, error) {
			resp, err := base.RoundTrip(req)
			if err != nil {
				return nil, err
			}
			cut := false
			if strings.HasSuffix(req.URL.Path, partName(1)) {
				once.Do(func() { cut = true })
			}
			if !cut {
				return resp, nil
			}
			resp.Body = &shortBody{rc: resp.Body, n: int64(half)}
			return resp, nil
		})}

		fetch := func(ctx context.Context, base string, log *logbus.Bus) error {
			_, err := fetchPackage(ctx, d, base, dest, pkg, log, nil)
			return err
		}
		if err := fetch(context.Background(), srv.URL+"/", logbus.New(60)); err == nil {
			t.Fatal("只收到半片，绝不能报成功")
		}
		// 半截片留着 = 下次从断点接着写（业主跨国取 64 MB，"中止一次就全白下"不可接受）。
		assertPartialThenResumable(t, fetch, dest, pkg, zip, parts, pkg.URL, 1, int64(half))
	})

	// 子用例 2：取消**确实发生在请求在飞时**（大夹具 + 源已经送出第一批字节），
	// 且返回之后不许再有后台写盘。这一条覆盖"客户端先看到取消"那条顺序。
	t.Run("取消时在飞留下断点且后台已停", func(t *testing.T) {
		root := t.TempDir()
		zip := sizePattern(blobSize)
		pkg := shardPkg(zip)
		parts := splitBlob(zip, 3)
		if len(parts) != 3 {
			t.Fatalf("夹具形状不对：%d 片", len(parts))
		}
		sent := len(parts[0]) / 4

		var once sync.Once
		first := make(chan struct{})
		release := make(chan struct{})
		srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
			if !strings.HasSuffix(r.URL.Path, partName(1)) {
				http.NotFound(w, r)
				return
			}
			w.Header().Set("Content-Length", strconv.Itoa(len(parts[0])))
			w.WriteHeader(http.StatusOK)
			// 先送一批再让测试取消：这样"取消"发生在**有字节已经在飞**的时候。
			writeChunks(w, parts[0][:sent], 64*1024)
			if f, ok := w.(http.Flusher); ok {
				f.Flush()
			}
			once.Do(func() { close(first) })
			<-release
		}))
		t.Cleanup(func() {
			close(release)
			srv.Close()
		})

		dest := filepath.Join(root, "tools", pkg.Name+".zip")
		ctx, cancel := context.WithCancel(context.Background())
		defer cancel()
		fetch := func(ctx context.Context, base string, log *logbus.Bus) error {
			_, err := fetchPackage(ctx, update.NewDownloader(), base, dest, pkg, log, nil)
			return err
		}
		result := make(chan error, 1)
		go func() { result <- fetch(ctx, srv.URL+"/", logbus.New(60)) }()
		select {
		case <-first:
		case <-time.After(10 * time.Second):
			t.Fatal("分片响应迟迟不来")
		}
		begin := time.Now()
		cancel()
		select {
		case err := <-result:
			if err == nil {
				t.Fatal("取消之后绝不能报成功")
			}
		case <-time.After(10 * time.Second):
			t.Fatal("取消之后应当很快返回")
		}
		if elapsed := time.Since(begin); elapsed > 5*time.Second {
			t.Errorf("取消之后应当很快返回，实际等了 %v", elapsed)
		}
		if _, err := os.Stat(dest); !os.IsNotExist(err) {
			t.Error("取消后不能留下成品包（那会被下次当成已就绪）")
		}
		if _, err := os.Stat(dest + ".assembling"); !os.IsNotExist(err) {
			t.Error("取消后不能留下半成品拼装文件")
		}
		assertPartialThenResumable(t, fetch, dest, pkg, zip, parts, pkg.URL, 1, -1)
	})

	// 子用例 3：乱糟糟的取消（切在哪个字节上都不一定）也必须留下断点，且后台**真的停了**
	// —— 用"再等一会儿，盘上分片残留的大小一个字节都不许再动"来证明。
	t.Run("取消之后后台取片确实停了", func(t *testing.T) {
		root := t.TempDir()
		zip := sizePattern(blobSize)
		pkg := shardPkg(zip)
		parts := splitBlob(zip, 3)
		first := make(chan struct{})
		release := make(chan struct{})
		var once sync.Once
		srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
			if !strings.HasSuffix(r.URL.Path, partName(1)) {
				http.NotFound(w, r)
				return
			}
			w.Header().Set("Content-Length", strconv.Itoa(len(parts[0])))
			w.WriteHeader(http.StatusOK)
			writeChunks(w, parts[0][:len(parts[0])/4], 64*1024)
			if f, ok := w.(http.Flusher); ok {
				f.Flush()
			}
			once.Do(func() { close(first) })
			<-release
		}))
		t.Cleanup(func() {
			close(release)
			srv.Close()
		})

		dest := filepath.Join(root, "tools", pkg.Name+".zip")
		ctx, cancel := context.WithCancel(context.Background())
		defer cancel()
		result := make(chan error, 1)
		go func() {
			_, err := fetchPackage(ctx, update.NewDownloader(), srv.URL+"/", dest, pkg, logbus.New(60), nil)
			result <- err
		}()
		select {
		case <-first:
		case <-time.After(10 * time.Second):
			t.Fatal("分片响应迟迟不来")
		}
		cancel()
		select {
		case <-result:
		case <-time.After(10 * time.Second):
			t.Fatal("取消之后应当很快返回")
		}
		if n, ok := regularSize(shardPath(dest, 1) + ".part"); !ok || n == 0 {
			t.Errorf("取消后应当留下可续传的半截片 %s：ok=%v n=%d", shardPath(dest, 1)+".part", ok, n)
		}
		assertNoShardWrites(t, dest)
	})
}

// assertPartialThenResumable 钉住"断点保留 + 真的能从断点续"这条完整性质。
//
//   - partSize >= 0：要求第 partIdx 片的半截片恰好这么多字节（源按计划送出的量）；
//   - partSize < 0：源已经在半途关了连接、实际送到多少不确定 ⇒ 只要求非空，并把实测值作为断点；
//   - 无论哪种，第 partIdx 片的半截片字节必须是片区间的**前缀**（不是别处来的垃圾）；
//   - 然后换一个规矩的 Range 服务端再取一次：必须只请求 [断点, 片尾) 这一段，
//     而且拼出来的包与清单逐字节一致（size+sha256 双重校验）——
//     这才叫"断点可用"，而不是"盘上还剩个文件"。
func assertPartialThenResumable(t *testing.T, fetch func(context.Context, string, *logbus.Bus) error, dest string,
	pkg Package, zip []byte, parts [][]byte, base string, partIdx int, partSize int64) {

	t.Helper()
	part := shardPath(dest, partIdx) + ".part"
	n, ok := regularSize(part)
	if !ok || n == 0 {
		t.Fatalf("取消/中断后必须留下可续传的半截片 %s：ok=%v n=%d", part, ok, n)
	}
	if partSize >= 0 && n != partSize {
		t.Fatalf("半截片应当恰好是源送出的 %d 字节，实际 %d", partSize, n)
	}
	if partSize >= 0 && readBytes(t, part)[0] != parts[partIdx-1][0] {
		// 这只是"半截片是这一片的前缀"的粗检；下面整包逐字节比对才是最终判据。
		t.Errorf("半截片不是这一片的前缀（首字节 %#x，期望 %#x）", readBytes(t, part)[0], parts[partIdx-1][0])
	}
	if got, want := readBytes(t, part), parts[partIdx-1][:n]; !bytes.Equal(got, want) {
		t.Fatalf("半截片必须正是这一片的前 %d 字节", n)
	}
	t.Logf("断点：%s 有 %d 字节（这一片共 %d 字节）", filepath.Base(part), n, len(parts[partIdx-1]))

	src := newShardRangeSource(t, base, nil, parts, rangeOpts{})
	// 第二轮的日志留到最后打出来：续传为什么失败（是没带 Range、还是根本没走到分片）一眼能看见。
	log2 := logbus.New(400)
	if err := fetch(context.Background(), src.rawURL(base), log2); err != nil {
		t.Fatalf("下一轮应当从断点续传并成功：%v\n日志：\n%s", err, logText(log2))
	}
	if rng := src.rangesFor(base + partName(partIdx)); len(rng) != 1 || rng[0] != fmt.Sprintf("bytes=%d-", n) {
		t.Errorf("下一轮应当带着断点 Range: bytes=%d- 续传，实际 %v", n, rng)
	}
	if got, want := src.sentFor(base+partName(partIdx)), int64(len(parts[partIdx-1]))-n; got != want {
		t.Errorf("下一轮只该补下缺的那一段：期望 %d 字节，实际 %d", want, got)
	}
	body := readBytes(t, dest)
	if !bytes.Equal(body, zip) {
		t.Error("从断点续出来的包必须与清单逐字节一致")
	}
	if got := sha256Hex(body); !strings.EqualFold(got, pkg.SHA256) {
		t.Errorf("续出来的包 sha256 与清单不符：%s != %s", got, pkg.SHA256)
	}
	if left := shardLeftovers(dest); len(left) != 0 {
		t.Errorf("续传成功后不该留下分片残留：%v", left)
	}
}

// assertNoShardWrites 断言"函数返回之后，盘上的分片残留一个字节都不再变"。
//
// 为什么需要它：清理跑在后台取片还没停的时候，正是"取消把断点删了/写坏了"的温床。
// 返回后连测 200ms，任何大小变化都说明还有后台 goroutine 在写这些文件。
func assertNoShardWrites(t *testing.T, dest string) {
	t.Helper()
	before := shardSizes(dest)
	for i := 0; i < 40; i++ {
		time.Sleep(5 * time.Millisecond)
		after := shardSizes(dest)
		if len(after) != len(before) {
			t.Fatalf("函数返回后仍有分片文件出现/消失：%v → %v", before, after)
		}
		for name, n := range after {
			if before[name] != n {
				t.Fatalf("函数返回后分片 %s 仍被后台写入：%d → %d 字节", name, before[name], n)
			}
		}
	}
}

// shardSizes 列出落点旁边所有分片残留的文件名→大小。
func shardSizes(dest string) map[string]int64 {
	out := map[string]int64{}
	entries, err := os.ReadDir(filepath.Dir(dest))
	if err != nil {
		return out
	}
	for _, e := range entries {
		if !strings.Contains(e.Name(), ".shard") || e.IsDir() {
			continue
		}
		if info, err := e.Info(); err == nil {
			out[e.Name()] = info.Size()
		}
	}
	return out
}

// writeChunks 分块写出 body；写出错（客户端断开）就停手，返回真正写成功的字节数。
func writeChunks(w io.Writer, body []byte, chunk int) int {
	if chunk <= 0 {
		chunk = 4096
	}
	written := 0
	for start := 0; start < len(body); start += chunk {
		end := start + chunk
		if end > len(body) {
			end = len(body)
		}
		n, err := w.Write(body[start:end])
		written += n
		if err != nil {
			return written
		}
	}
	return written
}

// sizePattern 造一个确定性的大 blob（当 zip 夹具用：内容无所谓，校验只认清单里的 size+sha256）。
func sizePattern(n int) []byte {
	b := make([]byte, n)
	for i := range b {
		b[i] = byte(i*31 + i>>7)
	}
	return b
}

// roundTripperFunc 让测试能塞一层自己的 RoundTripper（只碰分片请求的收尾顺序）。
type roundTripperFunc func(*http.Request) (*http.Response, error)

func (f roundTripperFunc) RoundTrip(r *http.Request) (*http.Response, error) { return f(r) }

// shortBody 先交出 n 个字节，然后报告"干净结束"（io.EOF，不报错）。
//
// 为什么需要它：真实网络里"响应体在声明的 Content-Length 之前就结束"（h2 的 END_STREAM 早到、
// 中间层把连接干净掐掉、服务端提前收尾）到客户端这里**就是 io.EOF**，不是 error。用真实的
// httptest 源没法确定性地造出这个顺序（连接一掐，客户端多半拿到的是 unexpected EOF / RST），
// 所以在这一层直接给出"短读 + 干净结束"，把 shardOnce 的收尾分支钉死。
type shortBody struct {
	rc io.ReadCloser
	n  int64
}

func (b *shortBody) Read(p []byte) (int, error) {
	if b.n <= 0 {
		return 0, io.EOF
	}
	if int64(len(p)) > b.n {
		p = p[:b.n]
	}
	n, err := b.rc.Read(p)
	b.n -= int64(n)
	return n, err
}

func (b *shortBody) Close() error { return b.rc.Close() }

// 中间层改写 Range（回了 206，但区间从 0 开始）：绝不能照着"续传"把这份全量字节追加到半截片后面。
// 判据是 Content-Range 里的**起点**，不是"回了 206"；对不上就作废半截片、干净重下。
// 改前（只认状态码）会把半截片和新全量拼在一起，最后卡在哈希不符上。
func TestShardResumeDiscardsBogusContentRange(t *testing.T) {
	root := t.TempDir()
	zip := gopathModZip(t)
	pkg := shardPkg(zip)
	parts := splitBlob(zip, 4)
	src := newShardRangeSource(t, pkg.URL, nil, parts, rangeOpts{mangleRange: true})

	dest := filepath.Join(root, "tools", pkg.Name+".zip")
	half := len(parts[0]) / 2
	if half == 0 {
		t.Fatal("夹具太小，切不出半截片")
	}
	writeBytesAt(t, shardPath(dest, 1)+".part", parts[0][:half])

	log := logbus.New(200)
	if _, err := fetchPackage(context.Background(), update.NewDownloader(), src.rawURL(pkg.URL), dest, pkg, log, nil); err != nil {
		t.Fatalf("续传区间对不上时应当作废半截片重下：%v\n日志：\n%s", err, logText(log))
	}
	if body := readBytes(t, dest); !bytes.Equal(body, zip) {
		t.Error("区间对不上时绝不能把全量字节追加到半截片后面（产物必须与清单逐字节一致）")
	}
	if text := logText(log); !strings.Contains(text, "续传区间对不上") {
		t.Errorf("日志里应当说明服务端给的续传区间对不上：\n%s", text)
	}
	if left := shardLeftovers(dest); len(left) != 0 {
		t.Errorf("成功后不该留下分片残留：%v", left)
	}
}

// 分片形状与发布约定不同（尾片比前面的片更长）时也必须正确：并发估算可能提前多要一片，
// 那最多只多打一个探测请求（源上没有就是 404），多下的字节绝不会进产物 ——
// 结果只由清单校验说了算。这条是**防回归/兜底**（改前顺序取片恰好不会多要，所以它改前也通过）。
func TestShardUnconventionalLayoutStillAssembles(t *testing.T) {
	root := t.TempDir()
	zip := gopathModZip(t)
	pkg := shardPkg(zip)
	q := len(zip) / 4
	if q == 0 {
		t.Fatal("夹具太小，切不出 3 片")
	}
	// 3 片：前两片短、尾片长 —— 与"定长片 + 不更长的尾片"正相反。
	parts := [][]byte{zip[:q], zip[q : 2*q], zip[2*q:]}
	src := newShardRangeSource(t, pkg.URL, nil, parts, rangeOpts{})

	dest := filepath.Join(root, "tools", pkg.Name+".zip")
	log := logbus.New(200)
	if _, err := fetchPackage(context.Background(), update.NewDownloader(), src.rawURL(pkg.URL), dest, pkg, log, nil); err != nil {
		t.Fatalf("分片形状不同也应当拼装成功：%v\n日志：\n%s", err, logText(log))
	}
	if body := readBytes(t, dest); !bytes.Equal(body, zip) {
		t.Error("产物必须与清单逐字节一致（估算多要的片绝不能掺进来）")
	}
	if n := src.hitsFor(pkg.URL + partName(4)); n > 1 {
		t.Errorf("形状不同最多只该多打一次探测（第 4 片），实际 %d 次", n)
	}
	if left := shardLeftovers(dest); len(left) != 0 {
		t.Errorf("成功后不该留下分片残留：%v", left)
	}
}
