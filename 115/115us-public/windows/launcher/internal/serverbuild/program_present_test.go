package serverbuild

import (
	"os"
	"path/filepath"
	"testing"

	"dfolauncher/internal/config"
)

// ProgramPresent 是"要不要下预编译包 / 要不要就地编译"的分水岭，必须只认盘上真实存在的程序。
//
// 反例来自 2026-10-05 实测：用 Available（判"能不能编译"，返回 Go 路径）会让机器上只要有 Go
// 就永远走编译，tools-server-bin.zip 这个预编译包形同虚设。
func TestProgramPresent(t *testing.T) {
	root := t.TempDir()

	if ProgramPresent(root) {
		t.Fatal("空整合包不该认为已有服务端程序")
	}
	if ProgramPresent("") {
		t.Fatal("空 root 不该认为已有服务端程序")
	}

	dst := filepath.Join(root, "server", filepath.FromSlash(config.DefaultServerBinary))
	if err := os.MkdirAll(filepath.Dir(dst), 0o755); err != nil {
		t.Fatal(err)
	}

	// 0 字节：被安全软件清零 / 写坏的半截文件，不能算可用
	if err := os.WriteFile(dst, nil, 0o644); err != nil {
		t.Fatal(err)
	}
	if ProgramPresent(root) {
		t.Fatal("0 字节程序不该算可用")
	}

	if err := os.WriteFile(dst, []byte("MZ fake"), 0o644); err != nil {
		t.Fatal(err)
	}
	if !ProgramPresent(root) {
		t.Fatal("有非空程序时应认为可用")
	}

	// 该路径上是目录（而不是文件）也不算可用
	if err := os.Remove(dst); err != nil {
		t.Fatal(err)
	}
	if err := os.MkdirAll(dst, 0o755); err != nil {
		t.Fatal(err)
	}
	if ProgramPresent(root) {
		t.Fatal("路径是目录时不该算可用")
	}
}

// ServerProgramPath 与 ProgramPresent 同源：报错文案里写的"该放到哪儿"就是判定用的那个路径，
// 两者走样会让玩家按提示放了文件却依然报缺。
func TestServerProgramPathMatchesProgramPresent(t *testing.T) {
	root := t.TempDir()
	if got := ServerProgramPath(""); got != "" {
		t.Fatalf("空 root 应返回空串，实际 %q", got)
	}
	want := filepath.Join(root, "server", filepath.FromSlash(config.DefaultServerBinary))
	if got := ServerProgramPath(root); got != want {
		t.Fatalf("默认档应指向 %q，实际 %q", want, got)
	}
	if err := os.MkdirAll(filepath.Dir(want), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(want, []byte("MZ"), 0o644); err != nil {
		t.Fatal(err)
	}
	if !ProgramPresent(root) {
		t.Fatal("ServerProgramPath 指向的文件存在时，ProgramPresent 必须为真")
	}
	// 配置显式指向另一个程序：路径与判定一起跟着走。
	if err := os.WriteFile(filepath.Join(root, "server", "launcher.local.json"),
		[]byte(`{"server_binary":"work/dfo-lan/bin/other.exe"}`), 0o644); err != nil {
		t.Fatal(err)
	}
	other := filepath.Join(root, "server", "work", "dfo-lan", "bin", "other.exe")
	if got := ServerProgramPath(root); got != other {
		t.Fatalf("配置指向的程序应被采纳：want %q got %q", other, got)
	}
	if ProgramPresent(root) {
		t.Fatal("配置指向的程序不存在时不该算可用")
	}
}

// 配置里显式指定的 server_binary 优先于默认位置 —— 这正是 JSON 档（候选版）与直读档（PVF 程序）
// 的分叉点，判错会导致"预编译包下回来了却仍说没程序"。
func TestProgramPresentHonoursConfiguredBinary(t *testing.T) {
	root := t.TempDir()
	if err := os.MkdirAll(filepath.Join(root, "server"), 0o755); err != nil {
		t.Fatal(err)
	}
	// 默认位置放一个程序（模拟老包里的 wireprobe-pvf.exe）
	def := filepath.Join(root, "server", filepath.FromSlash(config.DefaultServerBinary))
	if err := os.MkdirAll(filepath.Dir(def), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(def, []byte("MZ"), 0o644); err != nil {
		t.Fatal(err)
	}
	// 配置指向另一个（尚不存在的）程序：此时"配置指向的那个"才是判据
	cfg := `{"client_dir":"C:/nope","server_binary":"work/dfo-lan/bin/other.exe"}`
	if err := os.WriteFile(filepath.Join(root, "server", "launcher.local.json"), []byte(cfg), 0o644); err != nil {
		t.Fatal(err)
	}
	if ProgramPresent(root) {
		t.Fatal("配置指向的程序不存在时，不该因为默认位置上有一个就算可用")
	}
	other := filepath.Join(root, "server", "work", "dfo-lan", "bin", "other.exe")
	if err := os.WriteFile(other, []byte("MZ"), 0o644); err != nil {
		t.Fatal(err)
	}
	if !ProgramPresent(root) {
		t.Fatal("配置指向的程序到位后应认为可用")
	}
}
