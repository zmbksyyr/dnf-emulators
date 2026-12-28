package run

import (
	"strings"
	"testing"
)

// 额外环境变量合并：同名（Windows 下变量名不区分大小写）以 extra 为准，且只保留一份。
func TestWithEnvOverridesCaseInsensitively(t *testing.T) {
	base := []string{"PATH=C:\\x", "dfo_odyssey_mode=1", "TEMP=C:\\t"}
	extra := []string{"DFO_ODYSSEY_MODE=0"}
	got := withEnv(base, extra)

	hits := 0
	for _, kv := range got {
		if strings.EqualFold(kv, "DFO_ODYSSEY_MODE=0") {
			hits++
		}
		if strings.EqualFold(kv, "dfo_odyssey_mode=1") {
			t.Errorf("旧值应被移除，实际仍在：%v", got)
		}
	}
	if hits != 1 {
		t.Fatalf("新值应恰好出现一次，实际 %d：%v", hits, got)
	}
	if len(got) != 3 {
		t.Fatalf("长度应为 3（两个保留 + 一个新值），实际 %d：%v", len(got), got)
	}
}

// 没有额外变量时原样返回（不复制、不改动）。
func TestWithEnvWithoutExtra(t *testing.T) {
	base := []string{"A=1", "B=2"}
	if got := withEnv(base, nil); len(got) != 2 || got[0] != "A=1" || got[1] != "B=2" {
		t.Fatalf("应原样返回，实际 %v", got)
	}
}

// 只追加、不覆盖：extra 里的新键不应动到 base 的其它键。
func TestWithEnvAppendsNewKeys(t *testing.T) {
	got := withEnv([]string{"A=1"}, []string{"B=2"})
	if len(got) != 2 || got[0] != "A=1" || got[1] != "B=2" {
		t.Fatalf("期望 [A=1 B=2]，实际 %v", got)
	}
}
