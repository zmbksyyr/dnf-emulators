package buildenv

// 端到端：发布源**只提供 gopath-mod 的分片**（整包 404），而且主源不可达 ——
// buildenv.Ensure 仍必须把编译环境备齐，并且 Inventory.HaveModCache 必须为真。
//
// 为什么这条必须端到端（而不是只测 toolchain 的分片函数）：交接文档
// （docs/todo/launcher-gopath-mod-handover.md §5）的验收口径是
// "断网（或临时屏蔽发布源）时 `--build-server=ensure` → `--build-server=build` 仍成功"，
// 而 ensure 的判据就是 Probe/Ready —— 下载、拼装、校验、解压、check 五步里任何一步没接上，
// HaveModCache 都是 false，"能编译"也就是假的。
//
// 下载层刻意用**真的**那个（不是 fetchRecorder 替身）：这条用例要证明的正是
// "分片拼装这条路真的接在 buildenv.Ensure 上"，替身会把这句话变成自说自话。

import (
	"archive/zip"
	"bytes"
	"context"
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"strings"
	"testing"

	"dfolauncher/internal/logbus"
	"dfolauncher/internal/toolchain"
)

// sha256HexForTest 算十六进制小写 sha256（清单里的口径）。
func sha256HexForTest(b []byte) string {
	sum := sha256.Sum256(b)
	return hex.EncodeToString(sum[:])
}

// useRealFetch 把 fetch 装回"真的源链"（默认实现），并在测试结束时还原。
//
// 同包其它用例会把 fetch 换成替身（swapFetch），这里显式装回真实现，测试顺序不影响结论。
func useRealFetch(t *testing.T) {
	t.Helper()
	old := fetch
	fetch = func(ctx context.Context, root string, names []string, force bool, log *logbus.Bus,
		progress func(name string, done, total int64)) (toolchain.Outcome, error) {
		if force {
			return toolchain.EnsurePackagesForce(ctx, root, names, log, progress)
		}
		return toolchain.EnsurePackages(ctx, root, names, log, progress)
	}
	t.Cleanup(func() { fetch = old })
}

// testZip 造一份内存 zip（条目路径与真实包同构：相对 target）。
func testZip(t *testing.T, files map[string]string) []byte {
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

// splitParts 把整包切成 n 片（前 n-1 片等长，尾片吃余数）。
func splitParts(b []byte, n int) [][]byte {
	chunk := len(b)/n + 1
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

// testManifest 按发布清单的结构写一份替身清单（size/sha256 都是真值）。
func testManifest(t *testing.T, goZip, modZip, srcZip []byte) []byte {
	t.Helper()
	m := toolchain.Manifest{Schema: 1, Packages: []toolchain.Package{
		{Name: GoPackage, URL: "tools/tools-go.zip", Size: int64(len(goZip)),
			SHA256: sha256HexForTest(goZip), Files: 1, Check: "tools/go/bin/go.exe", Target: "tools"},
		{Name: GopathPackage, URL: "tools/tools-gopath-mod.zip", Size: int64(len(modZip)),
			SHA256: sha256HexForTest(modZip), Files: 1, Check: "tools/gopath/pkg/mod", Target: "tools"},
		{Name: SourcePackage, URL: "tools/tools-server-src.zip", Size: int64(len(srcZip)),
			SHA256: sha256HexForTest(srcZip), Files: 1, Check: "server/work/dfo-lan/go.mod",
			Target: "server/work/dfo-lan"},
	}}
	data, err := json.Marshal(m)
	if err != nil {
		t.Fatal(err)
	}
	return data
}

// logTextForTest 把日志总线里的行拼成一段可断言的字串。
func logTextForTest(b *logbus.Bus) string {
	var sb strings.Builder
	for _, e := range b.Snapshot() {
		fmt.Fprintf(&sb, "%s %s\n", e.Level, e.Text)
	}
	return sb.String()
}

// TestEnsureFromShardsSetsModCache：主源不可达 + 备用源只给分片 → Ensure 成功、
// HaveModCache=true、Ready()=true；第二次是零下载 no-op。
func TestEnsureFromShardsSetsModCache(t *testing.T) {
	root := t.TempDir()
	t.Setenv("DFO_TOOLS", "")
	useRealFetch(t)

	goZip := testZip(t, map[string]string{"go/bin/go.exe": "stub-go"})
	modZip := testZip(t, map[string]string{
		"gopath/pkg/mod/example.com/x@v1.0.0/go.mod": "module example.com/x\n",
	})
	srcZip := testZip(t, map[string]string{"go.mod": "module dfolan\n"})
	manifest := testManifest(t, goZip, modZip, srcZip)
	parts := splitParts(modZip, 2)

	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		switch r.URL.Path {
		case "/-/raw/master/tools/manifest.json":
			_, _ = w.Write(manifest)
		case "/-/raw/master/tools/tools-go.zip":
			_, _ = w.Write(goZip)
		case "/-/raw/master/tools/tools-server-src.zip":
			_, _ = w.Write(srcZip)
		case "/-/raw/master/tools/tools-gopath-mod.zip.part01":
			_, _ = w.Write(parts[0])
		case "/-/raw/master/tools/tools-gopath-mod.zip.part02":
			_, _ = w.Write(parts[1])
		default:
			// 整包 tools-gopath-mod.zip 就在这里 404 —— 逼出分片那条路（发布源现实形态）。
			http.NotFound(w, r)
		}
	}))
	defer srv.Close()

	// 唯一的源 = 替身（它只有分片；整包 tools-gopath-mod.zip 在那里 404，逼出分片那条路）。
	settings := fmt.Sprintf(
		`{"selfupdate":{"endpoint":%q,"branch":"master"},`+
			`"update":{"endpoint":%q,"branch":"master"}}`,
		srv.URL, srv.URL)
	if err := os.WriteFile(filepath.Join(root, "launcher.settings.json"), []byte(settings), 0o644); err != nil {
		t.Fatal(err)
	}

	log := logbus.New(200)
	ready, installed, err := Ensure(context.Background(), root, log, nil)
	if err != nil {
		t.Fatalf("分片这条路应当把编译环境备齐：%v\n日志：\n%s", err, logTextForTest(log))
	}
	if !ready || !installed {
		t.Fatalf("ready=%v installed=%v，应当都是 true\n日志：\n%s", ready, installed, logTextForTest(log))
	}
	iv := Probe(root)
	if !iv.HaveModCache {
		t.Fatalf("分片拼装成功后 HaveModCache 必须为真：%+v", iv)
	}
	if !iv.Ready() {
		t.Fatalf("三件应当齐备：%+v / %s", iv, iv.MissingText())
	}
	text := logTextForTest(log)
	for _, want := range []string{"分片", "已就位"} {
		if !strings.Contains(text, want) {
			t.Errorf("日志里应当有 %q：\n%s", want, text)
		}
	}

	// 第二次：已齐备 → 零下载 no-op（与既有语义一致）。
	ready2, installed2, err2 := Ensure(context.Background(), root, logbus.New(50), nil)
	if err2 != nil || !ready2 || installed2 {
		t.Fatalf("第二次应当是零开销 no-op：ready=%v installed=%v err=%v", ready2, installed2, err2)
	}
}
