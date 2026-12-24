package buildenv

// 编译动作级的端到端（业主 2026-10-05 那条要求）：
//
//	tools\ 下只有**随包的包文件**（tools-go.zip / tools-gopath-mod.zip 或其 4 个分片 /
//	tools-server-src.zip），一个都没解压；发布源连不上 ⇒
//	点「编译服务端」/「更新到最新」时应当**就地解压**，然后真的编出两个程序，
//	全程**零网络请求**。
//
// 为什么这条必须端到端（而不是只测 toolchain 的取包函数）：真正决定"走编译还是取预编译程序"的
// 是 buildenv.Ensure → Probe/Ready 这一串，任何一环没接上（例如解压没解到 tools/gopath），
// HaveModCache 就是假的，"能编"也就是假的。
//
// 替身编译器沿用 build_test.go 的既有手法：把**测试二进制自己**复制成 tools/go/bin/go.exe
// （真实压缩包里就是真 go.exe），带 DFOL_BUILDENV_FAKE_GO 被启动时它会按 argv 写出目标文件。
// 它必须装进 zip 里 —— 这样才走得了"从随包的整包/分片解压出来"这条真路。

import (
	"archive/zip"
	"bytes"
	"context"
	"fmt"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"strings"
	"sync/atomic"
	"testing"

	"dfolauncher/internal/logbus"
	"dfolauncher/internal/toolchain"
)

// zipBytes 造一份内存 zip（条目路径与真实包同构：相对 target，正斜杠）。
func zipBytes(t *testing.T, files map[string][]byte) []byte {
	t.Helper()
	var buf bytes.Buffer
	zw := zip.NewWriter(&buf)
	for name, body := range files {
		fw, err := zw.Create(name)
		if err != nil {
			t.Fatal(err)
		}
		if _, err := fw.Write(body); err != nil {
			t.Fatal(err)
		}
	}
	if err := zw.Close(); err != nil {
		t.Fatal(err)
	}
	return buf.Bytes()
}

// localCompilePack 造一个"编译环境只有随包包文件"的整合包：
//
//	tools\tools-go.zip            Go 工具链（包内是**测试二进制**冒充的 go.exe）
//	tools\tools-gopath-mod.zip    依赖缓存（shards=true 时只有 .part01…04，整包不在）
//	tools\tools-server-src.zip    服务端源码（go.mod + 两个命令目录）
//	tools\manifest.json           上面三个包的清单（size/sha256 都是真值）
//
// 同时把替身编译器的环境变量准备好，并返回 argv 记录文件路径。
func localCompilePack(t *testing.T, shards bool) (root string, argvLog string) {
	t.Helper()
	t.Setenv("DFO_TOOLS", "")
	root = t.TempDir()

	self, err := os.Executable()
	if err != nil {
		t.Skipf("拿不到测试程序自身的路径，跳过替身编译：%v", err)
	}
	exe, err := os.ReadFile(self)
	if err != nil {
		t.Skipf("读不到测试程序自身，跳过替身编译：%v", err)
	}
	argvLog = filepath.Join(t.TempDir(), "argv.log")
	t.Setenv(fakeGoEnv, "1")
	t.Setenv(fakeGoLogEnv, argvLog)

	goZip := zipBytes(t, map[string][]byte{
		"go/bin/go.exe": exe,
		"go/VERSION":    []byte("go1.26.0\n"),
	})
	modZip := zipBytes(t, map[string][]byte{
		"gopath/pkg/mod/example.com/dep@v1.0.0/go.mod": []byte("module example.com/dep\n"),
	})
	srcZip := zipBytes(t, map[string][]byte{
		"go.mod":                  []byte("module dfolan\n\ngo 1.26.0\n"),
		"cmd/wireprobe/main.go":   []byte("package main\n"),
		"cmd/dfolauncher/main.go": []byte("package main\n"),
	})

	goPkg := localPackPkg(GoPackage, "tools/tools-go.zip", "tools/go/bin/go.exe", "tools", goZip, 2)
	modPkg := localPackPkg(GopathPackage, "tools/tools-gopath-mod.zip", "tools/gopath/pkg/mod", "tools", modZip, 1)
	srcPkg := localPackPkg(SourcePackage, "tools/tools-server-src.zip", "server/work/dfo-lan/go.mod",
		"server/work/dfo-lan", srcZip, 3)

	writeLocalPackManifest(t, root, goPkg, modPkg, srcPkg)
	writeLocalPackFile(t, root, goPkg, goZip)
	writeLocalPackFile(t, root, srcPkg, srcZip)
	if shards {
		// 整包不在：只有 4 个分片（发布源上大包的现实形态，也是业主盘上的形态）。
		writeLocalShards(t, root, modPkg, modZip, 4)
	} else {
		writeLocalPackFile(t, root, modPkg, modZip)
	}
	return root, argvLog
}

// assertCompilesFromLocal 跑一遍"Ensure → Build"，并断言：零网络请求、解压路径正确、两个程序真的产出。
func assertCompilesFromLocal(t *testing.T, root, argvLog string, hits *int32) {
	t.Helper()
	log := logbus.New(500)
	defer log.Close()

	ready, installed, err := Ensure(context.Background(), root, log, nil)
	if err != nil {
		t.Fatalf("随包的包文件应当能就地解压出编译环境：%v\n日志：\n%s", err, logTextForTest(log))
	}
	if !ready || !installed {
		t.Fatalf("ready=%v installed=%v，应当都是 true\n日志：\n%s", ready, installed, logTextForTest(log))
	}
	// 期望的解压路径：三件都真的在盘上（这就是"编译环境物化完成"的机器可验证口径）。
	iv := Probe(root)
	for _, item := range []struct {
		what string
		path string
		ok   bool
	}{
		{"Go 工具链", GoExePath(root), iv.HaveGo},
		{"依赖缓存", ModCacheDir(root), iv.HaveModCache},
		{"服务端源码 go.mod", filepath.Join(ModuleDir(root), "go.mod"), iv.HaveGoMod},
	} {
		if !item.ok {
			t.Errorf("%s 没有被解压出来：%s", item.what, item.path)
		}
		if !isFileOrDirForTest(item.path) {
			t.Errorf("%s 的路径不存在：%s", item.what, item.path)
		}
	}
	if !iv.Ready() {
		t.Fatalf("解压之后就应当可以编译：%+v / %s", iv, iv.MissingText())
	}
	if got := atomic.LoadInt32(hits); got != 0 {
		t.Fatalf("就地解压这条路上**一个网络请求都不该发**（连清单都不该拉），实际 %d 次", got)
	}

	// 真的编译：替身 go.exe 从解压出来的 tools\go\bin\go.exe 启动，写出两个目标。
	res, err := Build(context.Background(), root, log)
	if err != nil {
		t.Fatalf("就地解压之后应当编得出来：%v\n日志：\n%s", err, logTextForTest(log))
	}
	if res.ServerExe != ServerExePath(root) || res.CLIExe != CLIExePath(root) {
		t.Fatalf("产物落点不对：%+v", res)
	}
	if got := readFile(t, ServerExePath(root)); got != "fake build of ./cmd/wireprobe" {
		t.Errorf("服务端程序内容 = %q", got)
	}
	if got := readFile(t, CLIExePath(root)); got != "fake build of ./cmd/dfolauncher" {
		t.Errorf("编排 CLI 内容 = %q", got)
	}
	lines := readLines(t, argvLog)
	if len(lines) != 2 {
		t.Fatalf("应当有两次编译调用（服务端程序 + 编排 CLI），实际 %d 次：%v", len(lines), lines)
	}
	if got := atomic.LoadInt32(hits); got != 0 {
		t.Fatalf("编译过程也不该联网，实际请求 %d 次", got)
	}
	text := logTextForTest(log)
	for _, want := range []string{"就地解压", "零下载", "已就位"} {
		if !strings.Contains(text, want) {
			t.Errorf("日志里应当有 %q：\n%s", want, text)
		}
	}
}

// TestCompileActionExtractsLocalZipsAndCompilesWithoutFetch：
// 整包形态与 4 分片形态各跑一遍，发布源是一个"所有路径都 404、并统计请求数"的替身
// —— 请求数必须是 0（这是"就地解压"与"又偷偷联网"之间唯一的机器可验证区别）。
func TestCompileActionExtractsLocalZipsAndCompilesWithoutFetch(t *testing.T) {
	for _, c := range []struct {
		name   string
		shards bool
	}{
		{"整包都在（业主盘上的形态）", false},
		{"依赖缓存只有 4 个分片", true},
	} {
		t.Run(c.name, func(t *testing.T) {
			root, argvLog := localCompilePack(t, c.shards)

			var hits int32
			srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
				atomic.AddInt32(&hits, 1)
				http.NotFound(w, r)
			}))
			defer srv.Close()
			unreachable := fmt.Sprintf(
				`{"selfupdate":{"endpoint":%q,"branch":"master","fallback_endpoint":%q,"fallback_branch":"master"},`+
					`"update":{"endpoint":%q,"branch":"master","fallback_endpoint":%q,"fallback_branch":"master"}}`,
				srv.URL, srv.URL, srv.URL, srv.URL)
			mkfile(t, filepath.Join(root, "launcher.settings.json"), unreachable)

			assertCompilesFromLocal(t, root, argvLog, &hits)
		})
	}
}

// TestCompileActionSourceTrulyUnreachableStillCompiles：源是真的连不上（127.0.0.1:1）时，
// "随包的包文件"这条路照样要成立 —— 任何一次网络尝试都会让 Ensure 直接失败，所以成功本身就是证明。
func TestCompileActionSourceTrulyUnreachableStillCompiles(t *testing.T) {
	root, argvLog := localCompilePack(t, false)
	mkfile(t, filepath.Join(root, "launcher.settings.json"),
		`{"selfupdate":{"endpoint":"http://127.0.0.1:1","branch":"master","fallback_endpoint":"http://127.0.0.1:1","fallback_branch":"master"},`+
			`"update":{"endpoint":"http://127.0.0.1:1","branch":"master","fallback_endpoint":"http://127.0.0.1:1","fallback_branch":"master"}}`)
	var hits int32
	assertCompilesFromLocal(t, root, argvLog, &hits)
}

// TestCompileActionRefusesCorruptLocalZip：随包的那份被改坏（长度一样、哈希不符）且源不可达 ⇒
// **明确失败**，日志里给全期望与实际，什么都不解压，判据也不说"能编"（免得点下去白等）。
func TestCompileActionRefusesCorruptLocalZip(t *testing.T) {
	root, _ := localCompilePack(t, false)

	// 把随包的 go 整包改坏一位（长度不变：大小这关过得去，必须由 sha256 拦下）。
	packPath := toolchain.LocalPackagePath(root, toolchain.Package{Name: GoPackage, URL: "tools/tools-go.zip"})
	body, err := os.ReadFile(packPath)
	if err != nil {
		t.Fatal(err)
	}
	goodSHA := sha256HexForTest(body)
	body[len(body)/2] ^= 0xFF
	if err := os.WriteFile(packPath, body, 0o644); err != nil {
		t.Fatal(err)
	}
	badSHA := sha256HexForTest(body)
	if goodSHA == badSHA {
		t.Fatal("测试自身有问题：翻一位后的哈希不该相同")
	}
	// 源不可达：本地那份又不能用了 ⇒ 只能明确失败。
	mkfile(t, filepath.Join(root, "launcher.settings.json"),
		`{"selfupdate":{"endpoint":"http://127.0.0.1:1","branch":"master","fallback_endpoint":"http://127.0.0.1:1","fallback_branch":"master"},`+
			`"update":{"endpoint":"http://127.0.0.1:1","branch":"master","fallback_endpoint":"http://127.0.0.1:1","fallback_branch":"master"}}`)

	// 决策层也要判否：否则界面会说"能编"，玩家点下去才发现编不起来。
	if CompileEnvAvailable(root) {
		t.Error("随包的 go 整包校验不符时，CompileEnvAvailable 必须是 false")
	}

	log := logbus.New(300)
	ready, _, err := Ensure(context.Background(), root, log, nil)
	if err == nil {
		t.Fatal("本地那份坏了、源又不可达时必须报错（绝不拿坏文件解压）")
	}
	if ready {
		t.Error("失败时不该报告就绪")
	}
	text := logTextForTest(log)
	for _, want := range []string{"校验不过，不采用", goodSHA, badSHA, fmt.Sprintf("实际 size=%d", len(body))} {
		if !strings.Contains(text, want) {
			t.Errorf("日志里应当有 %q（期望/实际必须说清）：\n%s", want, text)
		}
	}
	if isFileOrDirForTest(GoExePath(root)) {
		t.Error("校验不符时不该解压出任何东西")
	}
}

// isFileOrDirForTest 判断路径存在（文件或目录都算）。
func isFileOrDirForTest(p string) bool {
	_, err := os.Stat(p)
	return err == nil
}
