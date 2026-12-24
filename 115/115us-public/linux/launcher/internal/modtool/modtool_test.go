package modtool

import (
	"os"
	"path/filepath"
	"testing"
)

// 未知客户端不再被判"不可用"：版本准入交给 native 侧在注入前比对注入点指令
// （2026-10-03 与上游 MR !18 "放宽汉化资源兼容、保留注入点安全校验"对齐）。
// 这条用例是防回退的：曾经这里硬绑三份整文件哈希，把"换了客户端 / 客户端更新过 /
// 用别人整合包"的玩家挡在界面外（"当前客户端暂不支持"），而他们其实是能用的。
func TestExamineTreatsUnknownClientAsOriginal(t *testing.T) {
	p := filepath.Join(t.TempDir(), "DFO.exe")
	if err := os.WriteFile(p, []byte("not-a-known-client-build"), 0o644); err != nil {
		t.Fatal(err)
	}
	f, err := os.Open(p)
	if err != nil {
		t.Fatal(err)
	}
	defer f.Close()

	status, err := examine(f)
	if err != nil {
		t.Fatal(err)
	}
	if status != "original" {
		t.Fatalf("未知客户端应视为可安装（original），实际 %q", status)
	}
}
