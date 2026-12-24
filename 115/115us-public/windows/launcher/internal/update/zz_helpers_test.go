package update

// 跨用例共用的测试小工具（原先在 fallback_test.go 里；那份用例随业主 2026-10-07 的
// "不再支持源自动回退"整体删除，但 stage_test.go / syncbaseline_test.go 一直在用 logText）。

import (
	"fmt"
	"strings"

	"dfolauncher/internal/logbus"
)

// logText 把日志总线里的行拼成一段可断言的字串。
func logText(b *logbus.Bus) string {
	var sb strings.Builder
	for _, e := range b.Snapshot() {
		fmt.Fprintf(&sb, "%s %s\n", e.Level, e.Text)
	}
	return sb.String()
}
