package diag

import (
	"archive/zip"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// TestExportBundlesRunDirAndSkipsStorage 验证诊断包会收齐关键证据，
// 同时不会把存档目录（pgdata 等）打进去。
func TestExportBundlesRunDirAndSkipsStorage(t *testing.T) {
	appDir := t.TempDir()
	logsDir := filepath.Join(appDir, "logs")
	if err := os.MkdirAll(logsDir, 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(logsDir, "launcher-20260919.log"), []byte("hello\n"), 0o644); err != nil {
		t.Fatal(err)
	}

	runDir := filepath.Join(t.TempDir(), "roles_demo_20260919_170555_593160_next37")
	if err := os.MkdirAll(runDir, 0o755); err != nil {
		t.Fatal(err)
	}
	for name, body := range map[string]string{
		"client.log":  "JOB_PROCESS pid=1 path=DFO.exe\n",
		"gateway.err": "gateway noisy\n",
		"helper.out":  "[ETC] INIT>> script checksum: xx\n",
	} {
		if err := os.WriteFile(filepath.Join(runDir, name), []byte(body), 0o644); err != nil {
			t.Fatal(err)
		}
	}
	// 存档/数据库目录体积大且含隐私，必须被跳过
	archive := filepath.Join(runDir, "storage", "pgdata")
	if err := os.MkdirAll(archive, 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(archive, "1234"), []byte("secret"), 0o644); err != nil {
		t.Fatal(err)
	}

	path, err := Export(Options{AppDir: appDir, Root: `D:\115us`, RunDir: runDir, Version: "test-version"})
	if err != nil {
		t.Fatalf("Export 失败：%v", err)
	}
	if filepath.Dir(path) != filepath.Join(appDir, "diagnostics") {
		t.Errorf("诊断包落点 = %s，want %s", path, filepath.Join(appDir, "diagnostics"))
	}

	names := zipNames(t, path)
	for _, want := range []string{
		"README.txt",
		"summary.txt",
		"launcher-logs/launcher-20260919.log",
		"runtime-run/client.log",
		"runtime-run/gateway.err",
		"runtime-run/helper.out",
	} {
		if !names[want] {
			t.Errorf("诊断包缺少 %s（实际条目：%v）", want, names)
		}
	}
	for name := range names {
		if strings.Contains(name, "pgdata") || strings.Contains(name, "storage") {
			t.Errorf("存档目录不应入包：%s", name)
		}
	}
}

// TestExportWithoutRunDir 验证"从没启动过"时也能导出（只有启动器日志与摘要）。
func TestExportWithoutRunDir(t *testing.T) {
	appDir := t.TempDir()
	path, err := Export(Options{AppDir: appDir, Version: "test-version"})
	if err != nil {
		t.Fatalf("Export 失败：%v", err)
	}
	names := zipNames(t, path)
	if !names["summary.txt"] {
		t.Errorf("缺少 summary.txt（实际：%v）", names)
	}
	for name := range names {
		if strings.HasPrefix(name, "runtime-run/") {
			t.Errorf("没有运行目录时不应有 runtime-run/ 条目：%s", name)
		}
	}
}

// TestExportRejectsEmptyAppDir 验证缺少数据目录时明确报错，而不是产出空包。
func TestExportRejectsEmptyAppDir(t *testing.T) {
	if _, err := Export(Options{}); err == nil {
		t.Fatal("appDir 为空时应返回错误")
	}
}

func zipNames(t *testing.T, path string) map[string]bool {
	t.Helper()
	r, err := zip.OpenReader(path)
	if err != nil {
		t.Fatalf("打开诊断包失败：%v", err)
	}
	defer r.Close()
	names := make(map[string]bool, len(r.File))
	for _, f := range r.File {
		names[f.Name] = true
	}
	return names
}
