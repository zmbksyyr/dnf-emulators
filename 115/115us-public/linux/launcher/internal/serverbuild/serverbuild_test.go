package serverbuild

import (
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"
)

// 路径约定必须与 server/AGENTS.md 的候选版产物名一致（启动器据此写回 server_binary）。
func TestCandidatePathAndModuleDir(t *testing.T) {
	root := filepath.Join("D:", "整合包")
	if got, want := CandidatePath(root),
		filepath.Join(root, "server", "work", "dfo-lan", "bin", "wireprobe-handoff-source.exe"); got != want {
		t.Errorf("CandidatePath = %s，期望 %s", got, want)
	}
	if got, want := ModuleDir(root), filepath.Join(root, "server", "work", "dfo-lan"); got != want {
		t.Errorf("ModuleDir = %s，期望 %s", got, want)
	}
	if got, want := PVFDefaultPath(root),
		filepath.Join(root, "server", "work", "dfo-lan", "bin", "wireprobe-pvf.exe"); got != want {
		t.Errorf("PVFDefaultPath = %s，期望 %s", got, want)
	}
}

// 首次构建：PVF 直读程序不存在时应从候选版复制出来（上游 Build-Server.ps1 同规则）。
func TestSyncPVFDefaultCopiesWhenMissing(t *testing.T) {
	root := t.TempDir()
	cand := CandidatePath(root)
	if err := os.MkdirAll(filepath.Dir(cand), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(cand, []byte("candidate-bytes"), 0o755); err != nil {
		t.Fatal(err)
	}

	syncPVFDefault(root, cand, nil)

	got, err := os.ReadFile(PVFDefaultPath(root))
	if err != nil {
		t.Fatalf("PVF 直读程序应被补齐：%v", err)
	}
	if string(got) != "candidate-bytes" {
		t.Fatalf("内容应等于候选版，实际 %q", got)
	}
}

// 已存在时保留：盘上那份可能是已实机验收的正式程序，不能被普通重编悄悄替换。
func TestSyncPVFDefaultPreservesExisting(t *testing.T) {
	root := t.TempDir()
	cand := CandidatePath(root)
	if err := os.MkdirAll(filepath.Dir(cand), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(cand, []byte("new-candidate"), 0o755); err != nil {
		t.Fatal(err)
	}
	dst := PVFDefaultPath(root)
	if err := os.WriteFile(dst, []byte("confirmed-accepted-build"), 0o755); err != nil {
		t.Fatal(err)
	}

	syncPVFDefault(root, cand, nil)

	got, err := os.ReadFile(dst)
	if err != nil {
		t.Fatal(err)
	}
	if string(got) != "confirmed-accepted-build" {
		t.Fatalf("已存在的 PVF 程序不应被覆盖，实际 %q", got)
	}
}

// 显式发布：PVF 直读模式下 profile 的 binary 就是 wireprobe-pvf.exe，
// 源码改完必须真的把它换掉，否则跑的仍是旧程序（next143 的实机现场）。
func TestPublishPVFDefaultReplacesAndBacksUp(t *testing.T) {
	root := t.TempDir()
	cand := CandidatePath(root)
	if err := os.MkdirAll(filepath.Dir(cand), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(cand, []byte("fixed-build"), 0o755); err != nil {
		t.Fatal(err)
	}
	dst := PVFDefaultPath(root)
	if err := os.WriteFile(dst, []byte("stale-build"), 0o755); err != nil {
		t.Fatal(err)
	}

	if err := PublishPVFDefault(root, nil); err != nil {
		t.Fatalf("发布失败：%v", err)
	}

	got, err := os.ReadFile(dst)
	if err != nil {
		t.Fatal(err)
	}
	if string(got) != "fixed-build" {
		t.Fatalf("正式程序应被替换为新构建，实际 %q", got)
	}
	// 旧程序必须留一份备份，可回滚。
	entries, err := os.ReadDir(filepath.Dir(dst))
	if err != nil {
		t.Fatal(err)
	}
	backedUp := false
	for _, e := range entries {
		if strings.HasPrefix(e.Name(), "wireprobe-pvf.exe.previous-") {
			b, rerr := os.ReadFile(filepath.Join(filepath.Dir(dst), e.Name()))
			if rerr != nil {
				t.Fatal(rerr)
			}
			if string(b) != "stale-build" {
				t.Fatalf("备份内容应是旧构建，实际 %q", b)
			}
			backedUp = true
		}
	}
	if !backedUp {
		t.Fatal("旧 PVF 程序应被备份成 *.previous-<时间戳>")
	}
}

// 内容已一致时：不产生多余备份、不重复写盘，但**必须刷新时间戳**。
//
// 业主 2026-10-07 现场：只改了客户端侧的倍率、服务端源码一个字节没动，重打 mod 包之后
// 点了「强制编译服务端」，编出来与盘上那颗逐字节相同 ⇒ 这里原样返回 ⇒ 程序 mtime 不动
// ⇒ MOD 列表一直显示「未生效（需编译服务端）」，点多少次都修不好。
// 时间戳是"重编过没有"的对外观测口（internal/modlib 判据③），所以这里钉住：
// 内容不许被重写、备份不许产生，但 mtime 必须被推到这次构建。
func TestPublishPVFDefaultNoopWhenIdentical(t *testing.T) {
	root := t.TempDir()
	cand := CandidatePath(root)
	if err := os.MkdirAll(filepath.Dir(cand), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(cand, []byte("same-build"), 0o755); err != nil {
		t.Fatal(err)
	}
	dst := PVFDefaultPath(root)
	if err := os.WriteFile(dst, []byte("same-build"), 0o755); err != nil {
		t.Fatal(err)
	}
	// 把盘上那颗摆到"两天前"：正是"上次编完之后一直没重编"的形状。
	old := time.Now().Add(-48 * time.Hour)
	if err := os.Chtimes(dst, old, old); err != nil {
		t.Fatal(err)
	}

	if err := PublishPVFDefault(root, nil); err != nil {
		t.Fatalf("发布失败：%v", err)
	}

	entries, err := os.ReadDir(filepath.Dir(dst))
	if err != nil {
		t.Fatal(err)
	}
	for _, e := range entries {
		if strings.HasPrefix(e.Name(), "wireprobe-pvf.exe.previous-") {
			t.Fatalf("内容一致时不应产生备份，实际出现了 %s", e.Name())
		}
	}

	body, err := os.ReadFile(dst)
	if err != nil {
		t.Fatal(err)
	}
	if string(body) != "same-build" {
		t.Fatalf("内容一致时不该重写内容，实际 %q", body)
	}
	fi, err := os.Stat(dst)
	if err != nil {
		t.Fatal(err)
	}
	if !fi.ModTime().After(old.Add(24 * time.Hour)) {
		t.Fatalf("内容一致时也必须刷新时间戳（否则「重编」在面板上永远看不出来）：mtime 仍是 %s",
			fi.ModTime().Format(time.RFC3339))
	}
}

// 候选版不存在时明确报错，不能静默成功。
func TestPublishPVFDefaultFailsWithoutCandidate(t *testing.T) {
	root := t.TempDir()
	if err := PublishPVFDefault(root, nil); err == nil {
		t.Fatal("候选版不存在时应报错")
	}
}

// 只保留最近一次备份：每发布一次都留一份，会让玩家的 bin/ 里攒下几十个 .previous-*。
// 新程序确实就位后收敛成一份 —— 保留的必须正好是刚被替换掉的那一版。
func TestPublishPVFDefaultKeepsOnlyLatestBackup(t *testing.T) {
	root := t.TempDir()
	cand := CandidatePath(root)
	if err := os.MkdirAll(filepath.Dir(cand), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(cand, []byte("new-build"), 0o755); err != nil {
		t.Fatal(err)
	}
	dst := PVFDefaultPath(root)
	if err := os.WriteFile(dst, []byte("running-build"), 0o755); err != nil {
		t.Fatal(err)
	}
	dir := filepath.Dir(dst)
	for _, name := range []string{
		"wireprobe-pvf.exe.previous-20260901-090000",
		"wireprobe-pvf.exe.previous-20260902-090000",
		"wireprobe-pvf.exe.previous-20260903-090000",
	} {
		if err := os.WriteFile(filepath.Join(dir, name), []byte("stale"), 0o755); err != nil {
			t.Fatal(err)
		}
	}

	if err := PublishPVFDefault(root, nil); err != nil {
		t.Fatalf("发布失败：%v", err)
	}

	backups := previousBackups(t, dir)
	if len(backups) != 1 {
		t.Fatalf("应只保留最近一次备份，实际 %d 个：%v", len(backups), backups)
	}
	got, err := os.ReadFile(filepath.Join(dir, backups[0]))
	if err != nil {
		t.Fatal(err)
	}
	if string(got) != "running-build" {
		t.Fatalf("保留的备份应是刚被替换的那一版，实际 %q", got)
	}
}

// 没编出新程序（候选版缺失 → 发布直接报错）时，历史备份与正式程序都不能动 ——
// 玩家还得靠上一次的备份回滚。
func TestPublishPVFDefaultKeepsBackupsWhenNoCandidate(t *testing.T) {
	root := t.TempDir()
	dst := PVFDefaultPath(root)
	if err := os.MkdirAll(filepath.Dir(dst), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(dst, []byte("running-build"), 0o755); err != nil {
		t.Fatal(err)
	}
	dir := filepath.Dir(dst)
	for _, name := range []string{
		"wireprobe-pvf.exe.previous-20260901-090000",
		"wireprobe-pvf.exe.previous-20260902-090000",
	} {
		if err := os.WriteFile(filepath.Join(dir, name), []byte("history"), 0o755); err != nil {
			t.Fatal(err)
		}
	}

	if err := PublishPVFDefault(root, nil); err == nil {
		t.Fatal("候选版不存在时应报错")
	}
	if got := previousBackups(t, dir); len(got) != 2 {
		t.Fatalf("编译没产出新程序时历史备份应原样保留，实际 %d 个：%v", len(got), got)
	}
	if b, err := os.ReadFile(dst); err != nil || string(b) != "running-build" {
		t.Fatalf("正式程序不应被动过：%q（err=%v）", b, err)
	}
}

func previousBackups(t *testing.T, dir string) []string {
	t.Helper()
	entries, err := os.ReadDir(dir)
	if err != nil {
		t.Fatal(err)
	}
	var out []string
	for _, e := range entries {
		if strings.HasPrefix(e.Name(), "wireprobe-pvf.exe.previous-") {
			out = append(out, e.Name())
		}
	}
	return out
}

// 缺少源码目录时不能报告"可编译"：按钮必须提前判断出来，而不是让玩家点了才失败。
func TestAvailableRequiresModule(t *testing.T) {	root := t.TempDir()
	if _, ok := Available(root); ok {
		t.Fatal("缺少 server/work/dfo-lan 时不应报告可用")
	}

	goExe := filepath.Join(root, "tools", "go", "bin", "go.exe")
	if err := os.MkdirAll(filepath.Dir(goExe), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(goExe, []byte("stub"), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.MkdirAll(ModuleDir(root), 0o755); err != nil {
		t.Fatal(err)
	}
	got, ok := Available(root)
	if !ok || got != goExe {
		t.Fatalf("应报告可用并指向包内 go，实际 %q ok=%v", got, ok)
	}
}

// 编译环境：关心的键各出现一次（不覆盖系统里已有的同名值），GOPATH/GOCACHE 落到包内。
func TestBuildEnvOverrides(t *testing.T) {
	root := t.TempDir()
	gopath := filepath.Join(root, "tools", "gopath")
	if err := os.MkdirAll(gopath, 0o755); err != nil {
		t.Fatal(err)
	}
	t.Setenv("GOPROXY", "")
	t.Setenv("GOSUMDB", "")

	count, values := map[string]int{}, map[string]string{}
	for _, kv := range buildEnv(root) {
		k, v, _ := strings.Cut(kv, "=")
		key := strings.ToUpper(k)
		count[key]++
		values[key] = v
	}
	for _, key := range []string{"GOFLAGS", "GOTOOLCHAIN", "CGO_ENABLED", "GOPATH", "GOCACHE", "GOPROXY", "GOSUMDB"} {
		if count[key] != 1 {
			t.Errorf("%s 应恰好出现一次，实际 %d", key, count[key])
		}
	}
	if values["GOPROXY"] != defaultProxy {
		t.Errorf("GOPROXY = %q，期望回退到 %q", values["GOPROXY"], defaultProxy)
	}
	if values["GOPATH"] != gopath {
		t.Errorf("GOPATH = %q，期望 %q", values["GOPATH"], gopath)
	}
	if values["GOTOOLCHAIN"] != "local" {
		t.Errorf("GOTOOLCHAIN = %q，期望 local（不因 go.mod 版本要求去下载工具链）", values["GOTOOLCHAIN"])
	}
}
