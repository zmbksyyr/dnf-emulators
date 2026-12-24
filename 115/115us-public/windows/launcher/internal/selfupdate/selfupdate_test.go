package selfupdate

import (
	"context"
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"testing"

	"dfolauncher/internal/config"
)

// 防止 config 与 selfupdate 两处默认值漂移。
//
// 业主 2026-10-07 定稿"更新源固定为主源、其它源删除、不再支持自动回退"之后，这里只核对
// 唯一源的地址/分支一致；备用源与源矩阵已不存在（再写一条"两端备用源不同"的断言只会
// 描述一个被删掉的功能）。
func TestDefaultEndpointConsistency(t *testing.T) {
	ep, br := config.SelfUpdateSource(t.TempDir())
	if ep != DefaultEndpoint || br != DefaultBranch {
		t.Fatalf("默认更新源不一致：config=%q/%q，selfupdate=%q/%q", ep, br, DefaultEndpoint, DefaultBranch)
	}
	// 服务端侧（预编译包/清单）与启动器自更新侧是两个不同的仓库，缺省值不能混。
	sep, sbr := config.ReleaseSource(t.TempDir())
	if sep == DefaultEndpoint {
		t.Fatalf("服务端侧的源不该与启动器自更新侧相同（%q）：两端是两个仓库", sep)
	}
	if sep != "https://gitgud.io/fuckworld/115" || sbr != "main" {
		t.Fatalf("服务端侧缺省源应为 fuckworld/115 @ main，实际 %q @ %q", sep, sbr)
	}
}

func TestCompareVersions(t *testing.T) {
	cases := []struct {
		a, b string
		want int
	}{
		{"1.0.0", "1.0.0", 0},
		{"v1.0.0", "1.0.0", 0},
		{"1.0", "1.0.0", 0},
		{"1.0.0", "1.0.1", -1},
		{"1.2.0", "1.1.9", 1},
		{"2.0.0", "1.9.9", 1},
		{"1.0.0-beta2", "1.0.0", -1},
		{"1.0.0", "1.0.0-beta2", 1},
		{"1.0.0-beta2", "1.0.0-beta10", -1},
		{"1.0.0-beta10", "1.0.0-beta2", 1},
		{"1.0.0-rc1", "1.0.0-beta9", 1},
		{"1.0.0-beta2", "1.0.0-beta2", 0},
	}
	for _, c := range cases {
		if got := CompareVersions(c.a, c.b); got != c.want {
			t.Errorf("CompareVersions(%q,%q) = %d, want %d", c.a, c.b, got, c.want)
		}
	}
}

// 检查更新：有新版 / 相同版本；清单支持 BOM。
func TestCheck(t *testing.T) {
	m := Manifest{
		Version: "1.0.0-beta3", ExeURL: "DFOLauncher.exe",
		ExeSize: 100, ExeSHA256: "abc", Notes: "修复若干问题",
	}
	data, _ := json.Marshal(m)
	withBOM := append([]byte{0xEF, 0xBB, 0xBF}, data...)

	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.URL.Path == "/-/raw/master/version.json" {
			_, _ = w.Write(withBOM)
			return
		}
		http.NotFound(w, r)
	}))
	defer srv.Close()

	st, err := Check(context.Background(), srv.URL, "master", "1.0.0-beta2")
	if err != nil {
		t.Fatalf("Check 失败：%v", err)
	}
	if !st.HasUpdate || st.Latest != "1.0.0-beta3" || st.Notes == "" {
		t.Fatalf("检查结果不符：%+v", st)
	}

	st2, err := Check(context.Background(), srv.URL, "master", "1.0.0-beta3")
	if err != nil {
		t.Fatal(err)
	}
	if st2.HasUpdate {
		t.Fatalf("相同版本不应报告更新：%+v", st2)
	}
}

// 替换自身：重命名法（旧程序 → <exe>.old，新程序就位），并验证 CleanupOld。
//
// exe 名用**真实产物名**（含中文）：自更新不该假设任何固定文件名 —— 产物名改过一次
// （DFOLauncher.exe → DFO-115US单机一键启动器.exe），老玩家的文件名还可能停在旧名上。
func TestApplyReplacesSelf(t *testing.T) {
	const exeName = "DFO-115US单机一键启动器.exe"
	dir := t.TempDir()
	exePath := filepath.Join(dir, exeName)
	if err := os.WriteFile(exePath, []byte("old-binary"), 0o755); err != nil {
		t.Fatal(err)
	}

	newBin := []byte("new-binary-content")
	sum := sha256.Sum256(newBin)
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.URL.Path == "/-/raw/master/"+exeName {
			_, _ = w.Write(newBin)
			return
		}
		http.NotFound(w, r)
	}))
	defer srv.Close()

	m := Manifest{
		Version: "9.9.9", ExeURL: exeName,
		ExeSize: int64(len(newBin)), ExeSHA256: hex.EncodeToString(sum[:]),
	}
	if err := Apply(context.Background(), srv.URL, "master", m, exePath, nil); err != nil {
		t.Fatalf("Apply 失败：%v", err)
	}

	got, err := os.ReadFile(exePath)
	if err != nil || string(got) != "new-binary-content" {
		t.Fatalf("替换后内容不符：%v %q", err, got)
	}
	old, err := os.ReadFile(oldTempPath(exePath))
	if err != nil || string(old) != "old-binary" {
		t.Fatalf(".old 应保留旧程序：%v %q", err, old)
	}

	if !CleanupOld(exePath) {
		t.Fatal("有 .old 残留时 CleanupOld 应返回 true")
	}
	if _, err := os.Stat(oldTempPath(exePath)); !os.IsNotExist(err) {
		t.Fatal("CleanupOld 后 .old 应被删除")
	}
}

// 哈希不符：拒绝且不动原程序。
func TestApplyRejectsBadHash(t *testing.T) {
	dir := t.TempDir()
	exePath := filepath.Join(dir, "DFO-115US单机一键启动器.exe")
	if err := os.WriteFile(exePath, []byte("old-binary"), 0o755); err != nil {
		t.Fatal(err)
	}
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		_, _ = w.Write([]byte("tampered-payload"))
	}))
	defer srv.Close()

	m := Manifest{Version: "9.9.9", ExeURL: "DFO-115US单机一键启动器.exe", ExeSHA256: "deadbeef"}
	if err := Apply(context.Background(), srv.URL, "master", m, exePath, nil); err == nil {
		t.Fatal("哈希不符应失败")
	}
	got, _ := os.ReadFile(exePath)
	if string(got) != "old-binary" {
		t.Fatalf("失败时原程序不应被改动：%q", got)
	}
}

// 清单没写 exe_url 时按"当前运行的这个程序叫什么"兜底，而不是写死历史名 DFOLauncher.exe。
func TestApplyFallsBackToCurrentExeName(t *testing.T) {
	const exeName = "DFO-115US单机一键启动器.exe"
	dir := t.TempDir()
	exePath := filepath.Join(dir, exeName)
	if err := os.WriteFile(exePath, []byte("old-binary"), 0o755); err != nil {
		t.Fatal(err)
	}
	newBin := []byte("new-binary-content")
	sum := sha256.Sum256(newBin)
	var hits int
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.URL.Path == "/-/raw/master/"+exeName {
			hits++
			_, _ = w.Write(newBin)
			return
		}
		http.NotFound(w, r)
	}))
	defer srv.Close()

	m := Manifest{Version: "9.9.9", ExeSize: int64(len(newBin)), ExeSHA256: hex.EncodeToString(sum[:])}
	if err := Apply(context.Background(), srv.URL, "master", m, exePath, nil); err != nil {
		t.Fatalf("Apply 失败：%v", err)
	}
	if hits != 1 {
		t.Fatalf("应按当前 exe 名去取包，实际命中 %d 次", hits)
	}
	if got, _ := os.ReadFile(exePath); string(got) != "new-binary-content" {
		t.Fatalf("替换后内容不符：%q", got)
	}
}

// 启动清理：新命名的残留（.old / .new / .new.part）与历史固定名（DFOLauncher.*.exe）
// 都要清掉；没有残留时返回 false，调用方据此决定是否写日志。
func TestCleanupOldRemovesLeftovers(t *testing.T) {
	dir := t.TempDir()
	exePath := filepath.Join(dir, "DFO-115US单机一键启动器.exe")
	stale := []string{
		oldTempPath(exePath),
		newTempPath(exePath),
		newTempPath(exePath) + ".part",
		filepath.Join(dir, "DFOLauncher.old.exe"),
		filepath.Join(dir, "DFOLauncher.new.exe"),
	}
	for _, p := range stale {
		if err := os.WriteFile(p, []byte("x"), 0o644); err != nil {
			t.Fatal(err)
		}
	}
	if !CleanupOld(exePath) {
		t.Fatal("有残留时应返回 true")
	}
	for _, p := range stale {
		if _, err := os.Stat(p); !os.IsNotExist(err) {
			t.Errorf("残留未清理：%s", p)
		}
	}
	if CleanupOld(exePath) {
		t.Error("没有残留时应返回 false")
	}
}
