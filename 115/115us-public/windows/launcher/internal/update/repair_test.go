package update

import (
	"context"
	"strings"
	"testing"
)

func TestToServerRel(t *testing.T) {
	cases := map[string]string{
		"server/work/dfo_probe_tools/probe.exe":           "server/work/dfo_probe_tools/probe.exe",
		`server\work\dfo_probe_tools\probe.exe`:           "server/work/dfo_probe_tools/probe.exe",
		`D:\115us\server\work\dfo_probe_tools\probe.exe`:  "server/work/dfo_probe_tools/probe.exe",
		"/server/work/dfo_probe_tools/probe.exe":          "server/work/dfo_probe_tools/probe.exe",
		"":                                                "",
	}
	for in, want := range cases {
		if got := toServerRel(in); got != want {
			t.Errorf("toServerRel(%q) = %q，期望 %q", in, got, want)
		}
	}
}

func TestFetchServerFileRejectsOutsideServer(t *testing.T) {
	outside := []string{
		"client/DFO.exe",
		"tools/redis/redis-server.exe",
		"launcher.settings.json",
		"/etc/passwd",
		"docs/设计文档.md",
	}
	for _, p := range outside {
		if _, err := FetchServerFile(context.Background(), Options{Root: t.TempDir()}, p); err == nil {
			t.Errorf("越界路径 %q 应当被拒绝", p)
		} else if !strings.Contains(err.Error(), "server/") {
			t.Errorf("越界路径 %q 的错误信息不明确：%v", p, err)
		}
	}
	if _, err := FetchServerFile(context.Background(), Options{Root: t.TempDir()}, ""); err == nil {
		t.Error("空路径应当被拒绝")
	}
}
