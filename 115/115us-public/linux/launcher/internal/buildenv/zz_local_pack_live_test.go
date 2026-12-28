package buildenv

// 真实端到端（业主盘上的形态）：tools\ 下**只有发布方随包的 zip**（整包，或依赖缓存的 4 个分片），
// 一个都没解压（tools\go\bin\go.exe 与 tools\gopath\pkg\mod 都不存在），发布源连不上 ⇒
// 点「编译服务端」/「更新到最新」时应当**就地解压**，然后真的编出两个程序，全程**零网络请求**。
//
// 开关（默认 Skip：这条用例要拷 146 MB、解压约 600 MB、真编一次服务端，不该混进常规 go test）：
//
//	$env:DFO_LOCAL_PACK_SRC="C:\Game\dof\115us\115"        # **只读**的源包根（含 tools\manifest.json 与 tools\tools-*.zip）
//	$env:DFO_LOCAL_PACK_ROOT="C:\Users\...\Temp\dfo-local-pack-e2e"   # 落地的临时包根（会被写/被解压）
//	go test -count=1 -run TestLocalPackEndToEnd -v -timeout 90m ./internal/buildenv/
//
// 两条硬约束：
//   - **绝不写业主的整合包**：源目录只读，落地全在 DFO_LOCAL_PACK_ROOT（幂等：已就位的不重拷、
//     已解压的不重解压）；
//   - 发布源是一个"所有路径 404、并统计请求数"的进程内替身 ⇒ 请求数必须是 0 —— 这是
//     "就地解压"与"又偷偷联网了"之间唯一的机器可验证区别。

import (
	"context"
	"fmt"
	"io"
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

// realPackToolNames 是这条用例关心的三个随包包（服务端程序与配置不属于编译环境，不在这里点）。
var realPackToolNames = []string{GoPackage, GopathPackage, SourcePackage}

// localPackSourceRoot 是 DFO_LOCAL_PACK_SRC 指到的**源包根**（只读；含 tools\manifest.json 与
// tools\tools-*.zip）。为空时跳过整条用例。
func localPackSourceRoot(t *testing.T) string {
	t.Helper()
	src := strings.TrimSpace(os.Getenv("DFO_LOCAL_PACK_SRC"))
	if src == "" {
		t.Skip("设置 DFO_LOCAL_PACK_SRC=<源包根：含 tools\\manifest.json 与 tools\\tools-*.zip> 启用（会真编一次服务端）")
	}
	if _, err := toolchain.LoadLocalManifest(src); err != nil {
		t.Skipf("DFO_LOCAL_PACK_SRC=%s 不是可用的源包根：%v", src, err)
	}
	return src
}

// TestLocalPackEndToEnd 是两条真实形态各跑一遍：整包 / 依赖缓存只有 4 个分片。
func TestLocalPackEndToEnd(t *testing.T) {
	src := localPackSourceRoot(t)
	base := strings.TrimSpace(os.Getenv("DFO_LOCAL_PACK_ROOT"))
	if base == "" {
		base = filepath.Join(t.TempDir(), "pack")
	}
	t.Setenv("DFO_TOOLS", "")

	for _, mode := range []struct {
		name   string
		shards bool
	}{
		{"whole", false},
		{"shards", true},
	} {
		t.Run(mode.name, func(t *testing.T) {
			root := filepath.Join(base, mode.name)
			prepareLocalPack(t, src, root, mode.shards)
			assertRealBuildFromLocal(t, root)
		})
	}
}

// prepareLocalPack 把源包根里那几个随包包拷到临时包根（幂等），
// shards=true 时把依赖缓存切成 4 片（复现发布源上/业主盘上的"只存分片"形态）。
func prepareLocalPack(t *testing.T, srcRoot, root string, shards bool) {
	t.Helper()
	m, err := toolchain.LoadLocalManifest(srcRoot)
	if err != nil {
		t.Fatalf("读源包根里的清单失败：%v", err)
	}
	mkdirAllForTest(t, filepath.Join(root, "tools"))
	// 清单原样带过去（它是"这份包自述的版本"，校验本地文件靠它）。
	copyFileForTest(t, toolchain.LocalManifestPath(srcRoot), toolchain.LocalManifestPath(root))

	byName := map[string]toolchain.Package{}
	for _, p := range m.Packages {
		byName[p.Name] = p
	}
	for _, name := range realPackToolNames {
		p, ok := byName[name]
		if !ok {
			t.Fatalf("源清单里没有 %s 包", name)
		}
		local := toolchain.LocalPackagePath(root, p)
		srcFile := toolchain.LocalPackagePath(srcRoot, p)
		if !isFileOrDirForTest(srcFile) || isDirAtForTest(srcFile) {
			t.Skipf("源包根里没有 %s（%s）—— 这条用例要的就是「随包的包文件就在盘上」那种形态", name, srcFile)
		}
		if shards && name == GopathPackage {
			// 整包不在：切成 4 片（.part01…04），并确保整包文件不存在（这才叫"只有分片"）。
			removeFileForTest(local)
			splitIntoShards(t, srcFile, local, 4)
			continue
		}
		if st, err := os.Stat(local); err == nil && st.Size() == p.Size {
			continue // 已经拷过（幂等）
		}
		copyFileForTest(t, srcFile, local)
	}
}

// splitIntoShards 把一个文件按大小均分切成 n 片写到 <dest>.partNN（与发布源的约定一致：
// 前 n-1 片等长、尾片吃余数，两位补零）。
func splitIntoShards(t *testing.T, src, dest string, n int) {
	t.Helper()
	st, err := os.Stat(src)
	if err != nil {
		t.Fatal(err)
	}
	chunk := st.Size()/int64(n) + 1
	in, err := os.Open(src)
	if err != nil {
		t.Fatal(err)
	}
	defer in.Close()
	buf := make([]byte, 1<<20)
	var written int64
	for i := 1; i <= n; i++ {
		path := dest + fmt.Sprintf(".part%02d", i)
		out, err := os.Create(path)
		if err != nil {
			t.Fatal(err)
		}
		want := chunk
		if i == n {
			want = st.Size() - written
		}
		left := want
		for left > 0 {
			read := int64(len(buf))
			if left < read {
				read = left
			}
			nr, rerr := in.Read(buf[:read])
			if nr > 0 {
				if _, werr := out.Write(buf[:nr]); werr != nil {
					t.Fatal(werr)
				}
				left -= int64(nr)
				written += int64(nr)
			}
			if rerr == io.EOF {
				break
			}
			if rerr != nil {
				t.Fatal(rerr)
			}
		}
		if err := out.Close(); err != nil {
			t.Fatal(err)
		}
	}
}

// assertRealBuildFromLocal 跑真的 Ensure → Build，断言零请求，并把关键日志与产物如实打出来。
func assertRealBuildFromLocal(t *testing.T, root string) {
	t.Helper()

	var hits int32
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		atomic.AddInt32(&hits, 1)
		t.Logf("（不该发生的网络请求）%s", r.URL.Path)
		http.NotFound(w, r)
	}))
	defer srv.Close()
	mkfile(t, filepath.Join(root, "launcher.settings.json"), fmt.Sprintf(
		`{"selfupdate":{"endpoint":%q,"branch":"master","fallback_endpoint":%q,"fallback_branch":"master"},`+
			`"update":{"endpoint":%q,"branch":"master","fallback_endpoint":%q,"fallback_branch":"master"}}`,
		srv.URL, srv.URL, srv.URL, srv.URL))

	log := logbus.New(4000)
	defer log.Close()

	ready, installed, err := Ensure(context.Background(), root, log, nil)
	if err != nil {
		t.Fatalf("随包的 zip 应当能就地解压出编译环境：%v\n日志：\n%s", err, logTextForTest(log))
	}
	if !ready || !installed {
		t.Fatalf("ready=%v installed=%v，应当都是 true", ready, installed)
	}
	iv := Probe(root)
	if !iv.HaveGo || !iv.HaveModCache || !iv.HaveGoMod {
		t.Fatalf("解压后三件应当齐备：%+v（%s）", iv, iv.MissingText())
	}
	if got := atomic.LoadInt32(&hits); got != 0 {
		t.Fatalf("就地解压这条路上一个请求都不该发，实际 %d 次", got)
	}
	t.Logf("解压后：go=%s；modcache=%s；source=%s", GoExePath(root), ModCacheDir(root), ModuleDir(root))

	res, err := Build(context.Background(), root, log)
	if err != nil {
		t.Fatalf("就地解压之后应当编得出来：%v\n日志：\n%s", err, logTextForTest(log))
	}
	if got := atomic.LoadInt32(&hits); got != 0 {
		t.Fatalf("编译过程也不该联网，实际请求 %d 次", got)
	}
	for _, item := range []struct {
		what string
		path string
		base string
	}{
		{"服务端程序", res.ServerExe, "wireprobe-pvf.exe"},
		{"会话编排 CLI", res.CLIExe, "dfolauncher.exe"},
	} {
		st, statErr := os.Stat(item.path)
		if statErr != nil || st.Size() == 0 {
			t.Fatalf("%s 没有产物：%s（%v）", item.what, item.path, statErr)
		}
		if filepath.Base(item.path) != item.base {
			t.Errorf("%s 的落点不对：%s", item.what, item.path)
		}
		t.Logf("产物：%s（%s，%d 字节，%.1f MB）", item.what, item.path, st.Size(), float64(st.Size())/(1024*1024))
	}
	if res.ElapsedMS <= 0 {
		t.Errorf("编译耗时应当为正：%d", res.ElapsedMS)
	}
	t.Logf("编译耗时：%.1f 秒；已清理构建缓存：%d 字节", float64(res.ElapsedMS)/1000, res.CacheFreedBytes)

	// 关键日志行（"就地解压 / 零下载"是这条路的证据行）。
	var kept []string
	goLines := 0
	for _, line := range log.Snapshot() {
		switch {
		case strings.Contains(line.Text, "就地解压"), strings.Contains(line.Text, "零下载"),
			strings.Contains(line.Text, "已就位"), strings.Contains(line.Text, "编译环境"),
			strings.Contains(line.Text, "从源码编译完成"):
			kept = append(kept, line.Level+" "+line.Text)
		case strings.HasPrefix(line.Text, "[go]") && goLines < 3:
			goLines++
			kept = append(kept, line.Level+" "+line.Text)
		}
	}
	if len(kept) > 60 {
		kept = append(kept[:60], "…（更多日志略）")
	}
	t.Logf("关键日志：\n%s", strings.Join(kept, "\n"))
	for _, want := range []string{"就地解压", "零下载"} {
		if !strings.Contains(logTextForTest(log), want) {
			t.Errorf("日志里应当有 %q", want)
		}
	}
}

func mkdirAllForTest(t *testing.T, dir string) {
	t.Helper()
	if err := os.MkdirAll(dir, 0o755); err != nil {
		t.Fatal(err)
	}
}

func isDirAtForTest(p string) bool {
	st, err := os.Stat(p)
	return err == nil && st.IsDir()
}

func removeFileForTest(p string) {
	_ = os.Remove(p)
}

// copyFileForTest 拷贝文件（幂等调用方自己判断；这里只负责搬字节，目标已存在就覆盖）。
func copyFileForTest(t *testing.T, src, dst string) {
	t.Helper()
	in, err := os.Open(src)
	if err != nil {
		t.Fatal(err)
	}
	defer in.Close()
	mkdirAllForTest(t, filepath.Dir(dst))
	out, err := os.Create(dst)
	if err != nil {
		t.Fatal(err)
	}
	if _, err := io.Copy(out, in); err != nil {
		_ = out.Close()
		t.Fatal(err)
	}
	if err := out.Close(); err != nil {
		t.Fatal(err)
	}
}
