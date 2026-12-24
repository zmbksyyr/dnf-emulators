package modlib

import (
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// 本文件钉住「mod 包自带 pwsh7」这条约定。
//
// 引擎的脚本型动作（pvf.merge / pvf.verify / resource 的 npk.index）只认 pwsh 7，
// 定位顺序是「显式路径 → PATH → <客户端父目录>\tools\pwsh7」。界面装 mod 时从前不传显式
// 路径，于是**没装 PowerShell 7 的机器会在计划阶段就被阻断**（layerplan.go:644-646）。
// 让 mod 把便携版打进包里即可自足：界面导入是解压到库目录，所以 tools/pwsh7/pwsh.exe
// 解压后就是真实文件；引擎对显式路径只判"文件存在"（exec.go:67-73）。

func TestBundledPwshFoundUnderModDir(t *testing.T) {
	dir := t.TempDir()
	p := filepath.Join(dir, "tools", "pwsh7")
	if err := os.MkdirAll(p, 0o755); err != nil {
		t.Fatal(err)
	}
	exe := filepath.Join(p, "pwsh.exe")
	if err := os.WriteFile(exe, []byte("stub"), 0o644); err != nil {
		t.Fatal(err)
	}
	if got := bundledPwsh(dir); got != exe {
		t.Fatalf("bundledPwsh() = %q, want %q", got, exe)
	}
}

func TestBundledPwshAbsentReturnsEmpty(t *testing.T) {
	if got := bundledPwsh(t.TempDir()); got != "" {
		t.Fatalf("空目录应返回空串（表示交给引擎自己探测），实际 %q", got)
	}
}

// TestBundledPwshIgnoresDirectory：同名的是**目录**时不能拿去当解释器
// （exec.go 的 resolvePwsh 对显式路径只做 !IsDir 判断，这里必须与它同口径）。
func TestBundledPwshIgnoresDirectory(t *testing.T) {
	dir := t.TempDir()
	if err := os.MkdirAll(filepath.Join(dir, "tools", "pwsh7", "pwsh.exe"), 0o755); err != nil {
		t.Fatal(err)
	}
	if got := bundledPwsh(dir); got != "" {
		t.Fatalf("目录不应被当成解释器，实际 %q", got)
	}
}

// writeScriptModDir 落一个**带 pvf 层脚本动作**的最小合法 mod（脚本型动作在计划阶段就要 pwsh）。
func writeScriptModDir(t *testing.T, root, id string) string {
	t.Helper()
	dir := filepath.Join(root, id)
	if err := os.MkdirAll(filepath.Join(dir, "pvf"), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(dir, "pvf", "check.ps1"), []byte("# stub\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	man := map[string]any{
		"schema":      2,
		"id":          id,
		"version":     "1.0.0",
		"name":        "带 pvf 脚本动作的样例",
		"permissions": []string{"exec.script", "pvf.merge"},
		"layers": map[string]any{"pvf": map[string]any{"ops": []any{map[string]any{
			"kind":     "verify",
			"script":   "pvf/check.ps1",
			"readOnly": true,
		}}}},
	}
	b, err := json.MarshalIndent(man, "", "  ")
	if err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(dir, "mod.json"), b, 0o644); err != nil {
		t.Fatal(err)
	}
	return dir
}

// TestInstallUsesBundledPwsh：DryRun 下求解计划，断言包内那份被找到并记了一行可审计的说明。
// 用 stub 而不是真 pwsh 是**故意的**：计划阶段只判"文件存在"（exec.go:67-73），
// 拿真解释器反而会把这个用例变成"本机装没装 PowerShell 7"的环境测试。
func TestInstallUsesBundledPwsh(t *testing.T) {
	root := t.TempDir()
	client := t.TempDir()
	id := "with.pwsh"
	dir := writeScriptModDir(t, root, id)
	p := filepath.Join(dir, "tools", "pwsh7")
	if err := os.MkdirAll(p, 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(p, "pwsh.exe"), []byte("stub"), 0o644); err != nil {
		t.Fatal(err)
	}

	s := &Store{Dir: root, Client: client, Root: root}
	res, err := s.Install([]string{id}, OpOptions{DryRun: true})
	if err != nil {
		t.Fatalf("Install: %v", err)
	}
	if len(res.Steps) != 1 {
		t.Fatalf("steps = %d, want 1", len(res.Steps))
	}
	st := res.Steps[0]
	joined := strings.Join(st.Lines, "\n")
	if !strings.Contains(joined, "使用本包自带的 pwsh7") {
		t.Fatalf("步骤里没有记录包内 pwsh：lines=%q", joined)
	}
	if st.Blocked || strings.Contains(joined+st.Error, "找不到 pwsh 7") {
		t.Fatalf("包内自带 pwsh 时不应被 pwsh 门禁阻断：blocked=%v err=%q lines=%q",
			st.Blocked, st.Error, joined)
	}
}
