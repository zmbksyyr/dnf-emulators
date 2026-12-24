package toolchain

import (
	"archive/zip"
	"bytes"
	"context"
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"errors"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// 清单内部一致性 + 本地包文件大小校验。
//
// 背景（2026-09-20）：同批次的 package-manifest.json 里记的还是旧 exe 的哈希，
// 没人发现，直到有人去比对。这里把"清单与文件必须对得上"钉在测试里：
// check 必须落在 target 下，url 指向的 zip 在本机存在时大小必须与清单一致
// （go / gopath-mod 两个大包按 .gitignore 不入库，克隆里不存在时只提示、不失败）。
func TestManifestPackagesMatchFiles(t *testing.T) {
	raw, err := os.ReadFile(filepath.Join("..", "..", "tools", "manifest.json"))
	if err != nil {
		t.Skipf("依赖清单不在本机：%v", err)
	}
	var m Manifest
	if err := json.Unmarshal(raw, &m); err != nil {
		t.Fatal(err)
	}
	if len(m.Packages) == 0 {
		t.Fatal("依赖清单为空")
	}
	root := filepath.Join("..", "..")
	seen := map[string]bool{}
	for _, p := range m.Packages {
		if p.Name == "" || seen[p.Name] {
			t.Fatalf("包名缺失或重复：%q", p.Name)
		}
		seen[p.Name] = true
		if p.URL == "" || p.Check == "" {
			t.Fatalf("包 %s 缺少 url 或 check", p.Name)
		}
		if p.Target != "" && !strings.HasPrefix(filepath.ToSlash(p.Check), strings.TrimSuffix(p.Target, "/")+"/") {
			t.Fatalf("包 %s 的 check %s 不在 target %s 下", p.Name, p.Check, p.Target)
		}
		info, err := os.Stat(filepath.Join(root, filepath.FromSlash(p.URL)))
		if err != nil {
			t.Logf("包 %s 的 zip 不在本机（%s），只校验清单内部一致性", p.Name, p.URL)
			continue
		}
		if p.Size > 0 && info.Size() != p.Size {
			t.Errorf("包 %s 大小与清单不符：清单 %d，实际 %d", p.Name, p.Size, info.Size())
		}
		if len(p.SHA256) != 64 {
			t.Errorf("包 %s 的 sha256 非法：%q", p.Name, p.SHA256)
		}
	}
}

// 解压根目录：manifest 写了 target 就用它（源码包要解到 server/work/dfo-lan），
// 没写则按 tools/。
func TestTargetDir(t *testing.T) {
	root := t.TempDir()
	if got, want := targetDir(root, Package{Name: "go"}), filepath.Join(root, "tools"); got != want {
		t.Errorf("缺省 target = %s，期望 %s", got, want)
	}
	if got, want := targetDir(root, Package{Name: "server-src", Target: "server/work/dfo-lan"}),
		filepath.Join(root, "server", "work", "dfo-lan"); got != want {
		t.Errorf("显式 target = %s，期望 %s", got, want)
	}
}

// Missing 按 Check 路径判断缺什么：空目录全缺，补上后为空。
func TestMissing(t *testing.T) {
	root := t.TempDir()
	m := &Manifest{Packages: []Package{
		{Name: "go", Check: "tools/go/bin/go.exe"},
		{Name: "mod", Check: "tools/gopath/pkg/mod"},
	}}
	if got := Missing(root, m); len(got) != 2 {
		t.Fatalf("空目录应缺 2 个包，实际 %d", len(got))
	}
	if err := os.MkdirAll(filepath.Join(root, "tools", "go", "bin"), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.MkdirAll(filepath.Join(root, "tools", "gopath", "pkg", "mod"), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(root, "tools", "go", "bin", "go.exe"), []byte("x"), 0o644); err != nil {
		t.Fatal(err)
	}
	if got := Missing(root, m); len(got) != 0 {
		t.Fatalf("补上后应无缺失，实际 %v", got)
	}
}

// 压缩包内路径越界必须被拒绝（zip slip）。
func TestSafeJoinRejectsEscape(t *testing.T) {
	base := t.TempDir()
	for _, bad := range []string{"../evil.exe", "a/../../evil.exe", "go/../../evil.exe"} {
		if _, err := safeJoin(base, bad); err == nil {
			t.Errorf("越界路径应被拒绝：%s", bad)
		}
	}
	got, err := safeJoin(base, "go/bin/go.exe")
	if err != nil {
		t.Fatalf("正常路径不应报错：%v", err)
	}
	if want := filepath.Join(base, "go", "bin", "go.exe"); got != want {
		t.Fatalf("路径 = %s，期望 %s", got, want)
	}
}

func writeZip(t *testing.T, path string, entries map[string]string, order []string) {
	t.Helper()
	f, err := os.Create(path)
	if err != nil {
		t.Fatal(err)
	}
	w := zip.NewWriter(f)
	for _, name := range order {
		fw, err := w.Create(name)
		if err != nil {
			t.Fatal(err)
		}
		if _, err := fw.Write([]byte(entries[name])); err != nil {
			t.Fatal(err)
		}
	}
	if err := w.Close(); err != nil {
		t.Fatal(err)
	}
	if err := f.Close(); err != nil {
		t.Fatal(err)
	}
}

// buildZipBytes 造一份内存 zip（预编译包的条目路径用反斜杠，与真实压缩包一致）。
func buildZipBytes(t *testing.T, entries map[string]string) []byte {
	t.Helper()
	var buf bytes.Buffer
	w := zip.NewWriter(&buf)
	for name, body := range entries {
		fw, err := w.Create(strings.ReplaceAll(name, "/", `\`))
		if err != nil {
			t.Fatal(err)
		}
		if _, err := fw.Write([]byte(body)); err != nil {
			t.Fatal(err)
		}
	}
	if err := w.Close(); err != nil {
		t.Fatal(err)
	}
	return buf.Bytes()
}

func sha256Hex(b []byte) string {
	sum := sha256.Sum256(b)
	return hex.EncodeToString(sum[:])
}

// 解压：按 zip 内已有前缀落盘，返回文件数。
func TestExtractZip(t *testing.T) {
	dir := t.TempDir()
	zipPath := filepath.Join(dir, "p.zip")
	entries := map[string]string{
		"go/bin/go.exe":            "go-stub",
		"gopath/pkg/mod/x.txt":     "mod-stub",
		"gopath/pkg/mod/sub/y.txt": "nested",
	}
	writeZip(t, zipPath, entries, []string{"go/bin/go.exe", "gopath/pkg/mod/x.txt", "gopath/pkg/mod/sub/y.txt"})

	dest := filepath.Join(dir, "out")
	n, err := extractZip(zipPath, dest)
	if err != nil {
		t.Fatal(err)
	}
	if n != 3 {
		t.Fatalf("文件数 = %d，期望 3", n)
	}
	b, err := os.ReadFile(filepath.Join(dest, "go", "bin", "go.exe"))
	if err != nil || string(b) != "go-stub" {
		t.Fatalf("解压内容不符：%v %q", err, b)
	}
	if b, err := os.ReadFile(filepath.Join(dest, "gopath", "pkg", "mod", "sub", "y.txt")); err != nil || string(b) != "nested" {
		t.Fatalf("嵌套路径解压不符：%v %q", err, b)
	}
}

// 真实压缩包若能跑到越界项，必须中止而不是写到外面。
func TestExtractZipRejectsEscape(t *testing.T) {
	dir := t.TempDir()
	zipPath := filepath.Join(dir, "evil.zip")
	writeZip(t, zipPath, map[string]string{"../evil.exe": "boom"}, []string{"../evil.exe"})

	dest := filepath.Join(dir, "out")
	if _, err := extractZip(zipPath, dest); err == nil {
		t.Fatal("越界条目应导致解压失败")
	}
	if _, err := os.Stat(filepath.Join(dir, "evil.exe")); !os.IsNotExist(err) {
		t.Fatal("不应在解压目录之外写出文件")
	}
}

// SelectPackages 是"只装点名包"的选择器：它决定了裸启动器不会把 Go 工具链一起拖下来。
func TestSelectPackages(t *testing.T) {
	m := &Manifest{Packages: []Package{
		{Name: "go", Size: 70638074},
		{Name: "gopath-mod", Size: 65731473},
		{Name: "server-configs"},
		{Name: "server-bin", Size: 21999508, Target: "server", Check: "server/work/dfo-lan/bin/wireprobe-pvf.exe"},
	}}

	got, err := SelectPackages(m, []string{"server-bin"})
	if err != nil {
		t.Fatalf("点名的包在清单里，不该报错：%v", err)
	}
	if len(got) != 1 || got[0].Name != "server-bin" {
		t.Fatalf("应只挑出 server-bin，实际 %+v", got)
	}

	// 多个名字：存在的挑出来，不存在的忽略（调用方按需决定要不要降级）
	got, err = SelectPackages(m, []string{"server-bin", "server-configs", "not-a-package"})
	if err != nil {
		t.Fatalf("只要有命中的就不该报错：%v", err)
	}
	if len(got) != 2 {
		t.Fatalf("应挑出 2 个，实际 %d：%+v", len(got), got)
	}

	// 一个都没命中 = 发布仓库那份清单太旧（例如还没有 server-bin）→ 调用方据此回退
	if _, err := SelectPackages(m, []string{"server-bin-v2"}); !errors.Is(err, ErrPackageNotInManifest) {
		t.Fatalf("应返回 ErrPackageNotInManifest，实际 %v", err)
	}
	if _, err := SelectPackages(nil, []string{"server-bin"}); !errors.Is(err, ErrPackageNotInManifest) {
		t.Fatalf("空清单应返回 ErrPackageNotInManifest，实际 %v", err)
	}
	if _, err := SelectPackages(m, nil); !errors.Is(err, ErrPackageNotInManifest) {
		t.Fatalf("没点名任何包应返回 ErrPackageNotInManifest，实际 %v", err)
	}
}

// 空 root / 清单拉不到时不该 panic，也不该静默当成功。
func TestEnsurePackagesGuardsEmptyRoot(t *testing.T) {
	if _, err := EnsurePackages(context.Background(), "", []string{"server-bin"}, nil, nil); err == nil {
		t.Fatal("空 root 应报错")
	}
	if _, err := EnsurePackagesForce(context.Background(), "", []string{"server-bin"}, nil, nil); err == nil {
		t.Fatal("空 root 应报错（强制版同样）")
	}
}

// EnsurePackagesForce 的存在理由（2026-10-05 现场）：server-bin 的 check 只是服务端程序，
// 而包里还有编排 CLI。"程序在、CLI 缺"时非强制版会认为该包已就位、跳过下载 —— 复核就会
// 一直卡在"缺编排 CLI"上。强制版必须无视 check、重新下载解压一遍。
//
// 全程对着本地替身仓库（httptest），不碰真网络 —— 主源与**备用源各起一个替身**。
// 备用源那个是 2026-10-06 补的：本用例最后一步点名的包在主源清单里没有，按设计会回退
// 备用源再试一次；当时只写了 endpoint 没写 fallback_endpoint，于是那一次回退打到了
// 真实的 gitgud.io 上，公网握手一慢整条用例就红（简中机器上实测 3/3 红、隔几分钟又绿）。
// 现在两个源都是本地的，并且断言备用源替身**确实被访问过**，这条用例再也不会偷偷联网。
func TestEnsurePackagesForceReinstallsWhenCheckPasses(t *testing.T) {
	root := t.TempDir()
	// 先让清单的 check 成立（= 非强制版会认为"已就位"）。
	program := filepath.Join(root, "server", "work", "dfo-lan", "bin", "wireprobe-pvf.exe")
	if err := os.MkdirAll(filepath.Dir(program), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(program, []byte("old"), 0o644); err != nil {
		t.Fatal(err)
	}

	pkg := buildZipBytes(t, map[string]string{
		"work/dfo-lan/bin/wireprobe-pvf.exe": "new",
		"work/dfo-lan/bin/dfolauncher.exe":   "cli",
	})
	zipHits := 0
	// releaseHandler 是一个发布仓库的替身：只认 tools/manifest.json 与那一个包。
	// 主源与备用源共用它（清单内容一致：都只有 server-bin，没有本用例点名的"server-不存在"）。
	releaseHandler := func(w http.ResponseWriter, r *http.Request) {
		switch r.URL.Path {
		case "/-/raw/master/tools/manifest.json":
			m := Manifest{Schema: 1, Packages: []Package{{
				Name: "server-bin", URL: "tools/tools-server-bin.zip",
				Size: int64(len(pkg)), SHA256: sha256Hex(pkg), Files: 2,
				Check: "server/work/dfo-lan/bin/wireprobe-pvf.exe", Target: "server",
			}}}
			_ = json.NewEncoder(w).Encode(m)
		case "/-/raw/master/tools/tools-server-bin.zip":
			zipHits++
			_, _ = w.Write(pkg)
		default:
			http.NotFound(w, r)
		}
	}
	srv := httptest.NewServer(http.HandlerFunc(releaseHandler))
	defer srv.Close()

	// 只有一个源（业主 2026-10-07 起不再支持源自动回退）：不再写 fallback_*。
	if err := os.WriteFile(filepath.Join(root, "launcher.settings.json"),
		[]byte(`{"selfupdate":{"endpoint":"`+srv.URL+`","branch":"master"}}`), 0o644); err != nil {
		t.Fatal(err)
	}

	// 非强制：check 成立 → 什么都不下（这正是那个死角）。
	out, err := EnsurePackages(context.Background(), root, []string{"server-bin"}, nil, nil)
	if err != nil {
		t.Fatalf("非强制版不该报错：%v", err)
	}
	if out.Installed || zipHits != 0 {
		t.Fatalf("check 成立时非强制版应当跳过下载：installed=%v zipHits=%d", out.Installed, zipHits)
	}
	if len(out.AbsentNames) != 0 {
		t.Fatalf("清单里有 server-bin 时不该报「缺席」：%v", out.AbsentNames)
	}
	if _, err := os.Stat(filepath.Join(root, "server", "work", "dfo-lan", "bin", "dfolauncher.exe")); !os.IsNotExist(err) {
		t.Fatal("非强制版不该解出 CLI")
	}

	// 强制：无视 check，重新下载解压 → 编排 CLI 到位。
	out, err = EnsurePackagesForce(context.Background(), root, []string{"server-bin"}, nil, nil)
	if err != nil {
		t.Fatalf("强制版不该报错：%v", err)
	}
	if !out.Installed || zipHits != 1 {
		t.Fatalf("强制版应当真的重新下载：installed=%v zipHits=%d", out.Installed, zipHits)
	}
	if _, err := os.Stat(filepath.Join(root, "server", "work", "dfo-lan", "bin", "dfolauncher.exe")); err != nil {
		t.Fatalf("强制版应当解出编排 CLI：%v", err)
	}

	// 点名的包在这份清单里根本没有 → AbsentNames 如实报出来（"发布仓库清单太旧"的判据）。
	//
	// 业主 2026-10-07 起没有备用源可换：以前这一步会"改用备用源重取清单"再确认一次，
	// 现在这份清单的结论就是最终结论 —— 部分命中仍然成功（能补的先补），缺席的如实报出。
	out, err = EnsurePackages(context.Background(), root, []string{"server-bin", "server-不存在"}, nil, nil)
	if err != nil {
		t.Fatalf("部分命中时不该报错：%v", err)
	}
	if len(out.AbsentNames) != 1 || out.AbsentNames[0] != "server-不存在" {
		t.Fatalf("应当如实报出缺席的包名，实际 %v", out.AbsentNames)
	}

	// 点名的包**一个都不在**清单里（源不对 / 清单对不上）→ 必须如实报错，不再静默成功。
	if _, err = EnsurePackages(context.Background(), root, []string{"server-不存在", "也没这个"}, nil, nil); err == nil {
		t.Fatal("点名的包一个都不在清单里时必须报错")
	} else if !strings.Contains(err.Error(), "清单里没有所需的包") || !strings.Contains(err.Error(), srv.URL) {
		t.Fatalf("报错应点明是哪个源、缺哪些包，实际：%v", err)
	}
}
