package sourcecheck

import (
	"context"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// 白名单：只认服务端源码目录里的 .go；bin/ runtime/ 与目录外一律拒绝。
func TestAllowedPaths(t *testing.T) {
	ok := []string{
		"server/work/dfo-lan/internal/inventory/vault_upstream.go",
		"server/work/dfo-lan/cmd/wireprobe/main.go",
	}
	for _, p := range ok {
		if !allowed(p) {
			t.Errorf("应允许清理：%s", p)
		}
	}
	bad := []string{
		"server/work/dfo-lan/bin/wireprobe-handoff-source.exe", // 产物
		"server/work/dfo-lan/bin/x.go",                          // bin 下的也别碰
		"server/work/dfo-lan/runtime/storage/local.go",          // 运行数据
		"server/work/dfo-lan/docs/readme.md",                    // 非 .go
		"tools/go/bin/go.exe",                                   // 目录外
		"../evil.go",                                            // 越界
	}
	for _, p := range bad {
		if allowed(p) {
			t.Errorf("不应允许清理：%s", p)
		}
	}
}

// Clean 只删允许的文件，且对不存在的文件宽容。
func TestCleanOnlyAllowed(t *testing.T) {
	root := t.TempDir()
	keep := filepath.Join(root, "server", "work", "dfo-lan", "internal", "inventory", "vault.go")
	drop := filepath.Join(root, "server", "work", "dfo-lan", "internal", "inventory", "vault_upstream.go")
	outside := filepath.Join(root, "tools", "go", "keep.go")
	for _, p := range []string{keep, drop, outside} {
		if err := os.MkdirAll(filepath.Dir(p), 0o755); err != nil {
			t.Fatal(err)
		}
		if err := os.WriteFile(p, []byte("package x\n"), 0o644); err != nil {
			t.Fatal(err)
		}
	}

	removed, err := Clean(root, []File{
		{Rel: "server/work/dfo-lan/internal/inventory/vault_upstream.go"},
		{Rel: "server/work/dfo-lan/internal/inventory/not_there.go"}, // 不存在：跳过
		{Rel: "tools/go/keep.go"},                                    // 目录外：跳过
	})
	if err != nil {
		t.Fatal(err)
	}
	if len(removed) != 1 || !strings.HasSuffix(removed[0], "vault_upstream.go") {
		t.Fatalf("应只删掉残留那个文件，实际 %v", removed)
	}
	if _, err := os.Stat(drop); !os.IsNotExist(err) {
		t.Error("残留文件应已被删除")
	}
	if _, err := os.Stat(keep); err != nil {
		t.Errorf("正常文件不该被动：%v", err)
	}
	if _, err := os.Stat(outside); err != nil {
		t.Errorf("目录外的文件不该被动：%v", err)
	}
}

// 对账：本地有、上游没有的 .go 才被报出来；上游有的、非 .go 的都不算。
func TestFindExtraAgainstMockUpstream(t *testing.T) {
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if !strings.Contains(r.URL.Path, "/repository/tree") {
			w.WriteHeader(http.StatusNotFound)
			return
		}
		// 上游只有 vault.go 与 main.go
		_, _ = w.Write([]byte(`[
			{"path":"server/work/dfo-lan/internal/inventory/vault.go","type":"blob","id":"1111111111111111111111111111111111111111"},
			{"path":"server/work/dfo-lan/cmd/wireprobe/main.go","type":"blob","id":"2222222222222222222222222222222222222222"},
			{"path":"server/work/dfo-lan/internal/inventory","type":"tree"}
		]`))
	}))
	defer srv.Close()

	root := t.TempDir()
	write := func(rel string) {
		p := filepath.Join(root, filepath.FromSlash(rel))
		if err := os.MkdirAll(filepath.Dir(p), 0o755); err != nil {
			t.Fatal(err)
		}
		if err := os.WriteFile(p, []byte("package x\n"), 0o644); err != nil {
			t.Fatal(err)
		}
	}
	write("server/work/dfo-lan/internal/inventory/vault.go")          // 上游也有
	write("server/work/dfo-lan/internal/inventory/vault_upstream.go") // 残留：应被报出
	write("server/work/dfo-lan/bin/leftover.go")                      // bin 下：跳过
	write("server/work/dfo-lan/runtime/notes.txt")                    // 非 .go

	extras, err := FindExtra(context.Background(), root, srv.URL+"/owner/repo", "main")
	if err != nil {
		t.Fatal(err)
	}
	if len(extras) != 1 {
		t.Fatalf("应只报出 1 个残留文件，实际 %v", extras)
	}
	if !strings.HasSuffix(extras[0].Rel, "vault_upstream.go") {
		t.Fatalf("报出的文件不对：%s", extras[0].Rel)
	}
}

// 上游清单取不到时必须报错（绝不能在清单不完整时下"这些是多余人"的结论）。
func TestFindExtraFailsWhenUpstreamUnavailable(t *testing.T) {
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		w.WriteHeader(http.StatusInternalServerError)
	}))
	defer srv.Close()

	root := t.TempDir()
	if _, err := FindExtra(context.Background(), root, srv.URL+"/owner/repo", "main"); err == nil {
		t.Fatal("上游清单不可用时必须返回错误")
	}
}
