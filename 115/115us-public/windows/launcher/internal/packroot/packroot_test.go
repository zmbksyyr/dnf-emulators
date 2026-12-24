package packroot

import (
	"crypto/sha256"
	"encoding/hex"
	"errors"
	"fmt"
	"io/fs"
	"os"
	"path/filepath"
	"sort"
	"strings"
	"testing"
	"time"

	"dfolauncher/internal/config"
)

// ---------- 现场复现用的目录构造 ----------

// makeEmptyDir 造一个"只有启动器 exe"的空目录（业主现场：C:\115us 里前后都只有那一个文件）。
func makeEmptyDir(t *testing.T, exeName string) (string, string) {
	t.Helper()
	dir := t.TempDir()
	exe := filepath.Join(dir, exeName)
	if err := os.WriteFile(exe, []byte("MZ"), 0o755); err != nil {
		t.Fatal(err)
	}
	return dir, exe
}

// makePackageLike 造一个"看起来就是整合包"的目录：server/work/dfo-lan/… + tools/，
// 还带上启动器会去清理的那些现场文件（roles_persist_*、pvf-cache/*.pvfc）与设置文件。
func makePackageLike(t *testing.T, root string) {
	t.Helper()
	files := map[string][]byte{
		"launcher.settings.json":                                  []byte(`{"update":{"endpoint":"https://example.invalid/other-pack"}}`),
		"server/launcher.local.json":                              []byte(`{"client_dir":"D:/别的机器上的客户端","server_binary":"work/dfo-lan/bin/wireprobe-pvf.exe"}`),
		"server/work/dfo-lan/runtime/roles_persist_20261005.bin":  []byte("roles"),
		"server/runtime/pvf-cache/Script.pvfc":                    []byte("pvf-cache"),
		"server/work/dfo-lan/bin/wireprobe-pvf.exe":               []byte("MZ"),
		"server/work/dfo-lan/bin/dfolauncher.exe":                 []byte("MZ"),
		"server/launcher.example.json":                            []byte(`{}`),
		"tools/manifest.json":                                     []byte(`{"packages":[]}`),
		"tools/gopath/pkg/mod/cache/download/example.com/@v/list": []byte(""),
		"tools/go/bin/go.exe":                                     []byte("NOT-A-PE-POISON"),
	}
	for rel, data := range files {
		p := filepath.Join(root, filepath.FromSlash(rel))
		if err := os.MkdirAll(filepath.Dir(p), 0o755); err != nil {
			t.Fatal(err)
		}
		if err := os.WriteFile(p, data, 0o644); err != nil {
			t.Fatal(err)
		}
	}
}

// ---------- 指纹（改前/改后逐文件对比） ----------

// fingerprint 给整棵目录树拍指纹：相对路径 → 类型 + 大小 + mtime + sha256。
//
// 用 mtime + 内容哈希（而不是只看存在性）：业主的判据是"另几份整合包的目录 mtime/内容完全没变"。
func fingerprint(t *testing.T, root string) map[string]string {
	t.Helper()
	out := map[string]string{}
	err := filepath.WalkDir(root, func(p string, d fs.DirEntry, err error) error {
		if err != nil {
			return err
		}
		rel, rerr := filepath.Rel(root, p)
		if rerr != nil {
			return rerr
		}
		info, ierr := d.Info()
		if ierr != nil {
			return ierr
		}
		if d.IsDir() {
			out[filepath.ToSlash(rel)+"/"] = fmt.Sprintf("dir  mtime=%d", info.ModTime().UnixNano())
			return nil
		}
		data, rerr := os.ReadFile(p)
		if rerr != nil {
			return rerr
		}
		sum := sha256.Sum256(data)
		out[filepath.ToSlash(rel)] = fmt.Sprintf("file size=%d mtime=%d sha256=%s",
			info.Size(), info.ModTime().UnixNano(), hex.EncodeToString(sum[:]))
		return nil
	})
	if err != nil {
		t.Fatalf("给目录拍指纹失败（%s）：%v", root, err)
	}
	return out
}

// diffFingerprint 返回两份指纹的差异（为空表示逐文件完全一致）。
func diffFingerprint(before, after map[string]string) []string {
	var out []string
	keys := map[string]bool{}
	for k := range before {
		keys[k] = true
	}
	for k := range after {
		keys[k] = true
	}
	sorted := make([]string, 0, len(keys))
	for k := range keys {
		sorted = append(sorted, k)
	}
	sort.Strings(sorted)
	for _, k := range sorted {
		b, okB := before[k]
		a, okA := after[k]
		switch {
		case !okB:
			out = append(out, "新增 "+k+" —— "+a)
		case !okA:
			out = append(out, "消失 "+k+" —— "+b)
		case a != b:
			out = append(out, "改动 "+k+"\n      改前 "+b+"\n      改后 "+a)
		}
	}
	return out
}

// stableFingerprint 连拍两次直到完全一致：Windows 的目录 mtime 是**延迟落盘**的（建树之后
// 还会继续抖动几十毫秒，杀软实时扫描时会拖得更久），刚建出来就拍基线会把文件系统自己的抖动
// 算成「别的包被动过」。返回 (指纹, 是否稳定)。
func stableFingerprint(t *testing.T, root string, tries int) (map[string]string, bool) {
	t.Helper()
	prev := fingerprint(t, root)
	for i := 0; i < tries; i++ {
		time.Sleep(100 * time.Millisecond)
		cur := fingerprint(t, root)
		if len(diffFingerprint(prev, cur)) == 0 {
			return cur, true
		}
		prev = cur
	}
	return prev, false
}

// withoutDirMtime 抹掉目录项的 mtime（只留"这个目录还在"）：文件系统抖动时的降级对比口径。
func withoutDirMtime(m map[string]string) map[string]string {
	out := make(map[string]string, len(m))
	for k, v := range m {
		if strings.HasPrefix(v, "dir ") {
			out[k] = "dir"
			continue
		}
		out[k] = v
	}
	return out
}

// ---------- ① 只用 exe 所在目录；别的整合包一律不碰 ----------

// TestResolveUsesExeDirAndNeverTouchesAnotherPackage 是业主现场那条复现的回归用例：
//
//	A = 只有启动器 exe 的空目录；B = 一份"看起来就是整合包"的目录（在同一个测试里同时存在）。
//	要求：解析出来的包根**只能是 A**，而且启动器那些会写盘的动作全部落在 A 里，B 逐文件零变化。
func TestResolveUsesExeDirAndNeverTouchesAnotherPackage(t *testing.T) {
	base := t.TempDir()
	a := filepath.Join(base, "115us") // 业主现场的空目录
	b := filepath.Join(base, "别的整合包") // 业主机器上已有的那份包
	if err := os.MkdirAll(a, 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.MkdirAll(b, 0o755); err != nil {
		t.Fatal(err)
	}
	exeA := filepath.Join(a, "DFO-115US单机一键启动器.exe")
	if err := os.WriteFile(exeA, []byte("MZ"), 0o755); err != nil {
		t.Fatal(err)
	}
	makePackageLike(t, b)

	// 拍基线前先等目录时间戳稳定（见 stableFingerprint 的说明）。
	beforeB, beforeStable := stableFingerprint(t, b, 30)
	t.Logf("B（别的整合包）改前指纹共 %d 项（稳定=%v），例如：", len(beforeB), beforeStable)
	for _, k := range sampleKeys(beforeB, 4) {
		t.Logf("    %s => %s", k, beforeB[k])
	}

	// ① 解析：exe 在 A 里 → 包根必须是 A（不是 B，也不是 A 的上级、更不是"上次记住的目录"）
	got, err := Resolve(exeA, Override{})
	if err != nil {
		t.Fatalf("解析包根失败：%v", err)
	}
	if got.Path != filepath.Clean(a) {
		t.Fatalf("包根 = %q，want %q（exe 所在目录）", got.Path, filepath.Clean(a))
	}
	if got.Source != SourceExeDir {
		t.Fatalf("来源 = %q，want %q", got.Source, SourceExeDir)
	}
	t.Logf("启动日志第一行会是：%s", got.LogLine())

	// ② 启动器会做的写盘动作，全部用**解析出来的包根**（与 cmd/launcher 同一条口径）
	if _, err := config.SetClientDir(got.Path, filepath.Join(got.Path, "client")); err != nil {
		t.Fatalf("写 launcher.local.json 失败：%v", err)
	}
	settings := config.SettingsPath(got.Path)
	if err := os.MkdirAll(filepath.Dir(settings), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(settings, []byte(`{"update":{"endpoint":"https://example.invalid/self"}}`), 0o644); err != nil {
		t.Fatal(err)
	}
	binDir := filepath.Join(got.Path, "server", "work", "dfo-lan", "bin")
	if err := os.MkdirAll(binDir, 0o755); err != nil {
		t.Fatal(err)
	}
	for _, name := range []string{"wireprobe-pvf.exe", "dfolauncher.exe"} {
		if err := os.WriteFile(filepath.Join(binDir, name), []byte("MZ"), 0o755); err != nil {
			t.Fatal(err)
		}
	}

	// ③ A 里必须真的长出东西（现场缺陷：空目录里一个文件都没生成）
	for _, rel := range []string{
		"launcher.settings.json",
		"server/launcher.local.json",
		"server/work/dfo-lan/bin/wireprobe-pvf.exe",
	} {
		if _, serr := os.Stat(filepath.Join(got.Path, filepath.FromSlash(rel))); serr != nil {
			t.Fatalf("包根里应当生成 %s：%v", rel, serr)
		}
	}

	// ④ B 必须零变化：文件名集合 + 大小 + mtime + sha256（目录 mtime 视文件系统是否稳定一并比）
	afterB, afterStable := stableFingerprint(t, b, 30)
	cmpBefore, cmpAfter := beforeB, afterB
	scope := "文件名集合 + 大小 + mtime + sha256（含目录 mtime）"
	if !beforeStable || !afterStable {
		cmpBefore, cmpAfter = withoutDirMtime(beforeB), withoutDirMtime(afterB)
		scope = "文件名集合 + 大小 + mtime + sha256（这台机器目录 mtime 有延迟落盘抖动，目录只比存在性）"
	}
	if diff := diffFingerprint(cmpBefore, cmpAfter); len(diff) > 0 {
		t.Fatalf("别的整合包被动过了（%d 处）：\n%s", len(diff), strings.Join(diff, "\n"))
	}
	t.Logf("B 改后指纹共 %d 项：与改前一致（对比口径：%s）", len(afterB), scope)
}

// TestResolveDoesNotSearchUpwardForPackage 钉住"向上查找"这条老行为已删除：
//
//	祖先目录 A\.. 里放着 server/ 与 tools/（旧逻辑会把它认成包根），exe 在 A\empty 里 ——
//	新行为必须返回 A\empty 本身。
func TestResolveDoesNotSearchUpwardForPackage(t *testing.T) {
	base := t.TempDir()
	ancestor := filepath.Join(base, "115us")
	nested := filepath.Join(ancestor, "empty")
	if err := os.MkdirAll(nested, 0o755); err != nil {
		t.Fatal(err)
	}
	makePackageLike(t, ancestor)
	exe := filepath.Join(nested, "DFO-115US单机一键启动器.exe")
	if err := os.WriteFile(exe, []byte("MZ"), 0o755); err != nil {
		t.Fatal(err)
	}

	got, err := Resolve(exe, Override{})
	if err != nil {
		t.Fatalf("解析包根失败：%v", err)
	}
	if got.Path != filepath.Clean(nested) {
		t.Fatalf("包根 = %q，want %q（exe 所在目录；不得向上找含 server/ 与 tools/ 的祖先）", got.Path, filepath.Clean(nested))
	}
}

// ---------- ② 显式覆盖仍然生效 ----------

// TestResolveExplicitRootWins 验收/自检要用的显式指定：--root 压过 exe 所在目录。
func TestResolveExplicitRootWins(t *testing.T) {
	a, exeA := makeEmptyDir(t, "DFO-115US单机一键启动器.exe")
	b := filepath.Join(t.TempDir(), "指定目录")
	if err := os.MkdirAll(b, 0o755); err != nil {
		t.Fatal(err)
	}

	got, err := Resolve(exeA, Override{Path: b, Source: SourceRootFlag})
	if err != nil {
		t.Fatalf("解析包根失败：%v", err)
	}
	if got.Path != filepath.Clean(b) {
		t.Fatalf("包根 = %q，want %q（--root 指定的目录）", got.Path, filepath.Clean(b))
	}
	if got.Source != SourceRootFlag {
		t.Fatalf("来源 = %q，want %q", got.Source, SourceRootFlag)
	}
	if want := fmt.Sprintf("使用的整合包：%s（--root 指定）", filepath.Clean(b)); got.LogLine() != want {
		t.Fatalf("日志行 = %q，want %q", got.LogLine(), want)
	}
	// 显式指定时 exe 所在目录不参与判断（A 里没有任何整合包标志也不影响）
	if got.Path == filepath.Clean(a) {
		t.Fatal("显式指定没有生效：仍在用 exe 所在目录")
	}
}

// TestResolveExplicitRootMustExist 显式指定写错目录要当场报错，而不是悄悄回退。
func TestResolveExplicitRootMustExist(t *testing.T) {
	_, exeA := makeEmptyDir(t, "DFO-115US单机一键启动器.exe")
	missing := filepath.Join(t.TempDir(), "not-there")
	if _, err := Resolve(exeA, Override{Path: missing, Source: SourceRootFlag}); err == nil {
		t.Fatal("指定了不存在的目录却解析成功（会让脚本以为钉死了包根）")
	} else {
		t.Logf("错误文案（原样）：%v", err)
	}
}

// TestResolveFallsBackToCwd 取不到 exe 自身路径时退回当前工作目录，并且**来源要如实写明**。
func TestResolveFallsBackToCwd(t *testing.T) {
	cwd, err := os.Getwd()
	if err != nil {
		t.Fatal(err)
	}
	got, err := Resolve("", Override{})
	if err != nil {
		t.Fatalf("解析包根失败：%v", err)
	}
	if got.Path != filepath.Clean(cwd) {
		t.Fatalf("包根 = %q，want 当前工作目录 %q", got.Path, filepath.Clean(cwd))
	}
	if got.Source != SourceCwd {
		t.Fatalf("来源 = %q，want %q（日志必须写明这是兜底，不是发现）", got.Source, SourceCwd)
	}
	t.Logf("兜底时的日志行：%s", got.LogLine())
}

// ---------- ③ 可写性检查 ----------

// TestCheckWritableAcceptsWritableDirAndLeavesNoTrace 可写目录要放行，而且探针不留垃圾文件。
func TestCheckWritableAcceptsWritableDirAndLeavesNoTrace(t *testing.T) {
	dir, _ := makeEmptyDir(t, "DFO-115US单机一键启动器.exe")
	before, err := os.ReadDir(dir)
	if err != nil {
		t.Fatal(err)
	}
	if err := CheckWritable(dir); err != nil {
		t.Fatalf("可写目录被判成不可写：%v", err)
	}
	after, err := os.ReadDir(dir)
	if err != nil {
		t.Fatal(err)
	}
	if len(after) != len(before) {
		t.Fatalf("探针留下了文件：改前 %d 项，改后 %d 项", len(before), len(after))
	}
}

// TestCheckWritableRejectsReadOnlyDirWithActionableMessage 不可写目录必须给出**中文可执行**报错。
//
// 为什么用注入点：Windows 上目录的只读位并不阻止写入，而 ACL 拒绝依赖运行账户是否提权；
// 注入点能让"不可写"这件事稳定复现（probeWrite 是包内变量，生产代码里就是真的建一个临时文件）。
func TestCheckWritableRejectsReadOnlyDirWithActionableMessage(t *testing.T) {
	dir, _ := makeEmptyDir(t, "DFO-115US单机一键启动器.exe")
	restore := probeWrite
	probeWrite = func(string) error { return errors.New("Access is denied.") }
	defer func() { probeWrite = restore }()

	err := CheckWritable(dir)
	if err == nil {
		t.Fatal("不可写目录没有报错（会静默把服务端写到别处或写不进去）")
	}
	msg := err.Error()
	if !strings.Contains(msg, NotWritableHint) {
		t.Fatalf("报错里没有可执行出路（%q）：%s", NotWritableHint, msg)
	}
	if !strings.Contains(msg, dir) {
		t.Fatalf("报错里没有写清是哪个目录：%s", msg)
	}
	t.Logf("不可写目录的报错原文：\n%s", msg)
}

// TestCheckWritableRejectsEmptyOrMissingDir 连目录都定不下来时同样要给可执行报错。
func TestCheckWritableRejectsEmptyOrMissingDir(t *testing.T) {
	for _, dir := range []string{"", filepath.Join(t.TempDir(), "not-there")} {
		err := CheckWritable(dir)
		if err == nil {
			t.Fatalf("目录 %q 被判成可写", dir)
		}
		if !strings.Contains(err.Error(), NotWritableHint) {
			t.Fatalf("目录 %q 的报错缺少可执行出路：%v", dir, err)
		}
	}
}

// ---------- ④ 日志行口径 ----------

func TestRootLogLine(t *testing.T) {
	cases := []struct {
		root Root
		want string
	}{
		{Root{Path: `C:\115us`, Source: SourceExeDir}, `使用的整合包：C:\115us（启动器所在目录）`},
		{Root{Path: `D:\包`, Source: SourceRootFlag}, `使用的整合包：D:\包（--root 指定）`},
		{Root{Path: "", Source: SourceExeDir}, `使用的整合包：（无法确定）`},
	}
	for _, tc := range cases {
		if got := tc.root.LogLine(); got != tc.want {
			t.Fatalf("日志行 = %q，want %q", got, tc.want)
		}
	}
}

// sampleKeys 取前 n 个键（日志里举例用，排序保证输出稳定）。
func sampleKeys(m map[string]string, n int) []string {
	keys := make([]string, 0, len(m))
	for k := range m {
		keys = append(keys, k)
	}
	sort.Strings(keys)
	if len(keys) > n {
		keys = keys[:n]
	}
	return keys
}
