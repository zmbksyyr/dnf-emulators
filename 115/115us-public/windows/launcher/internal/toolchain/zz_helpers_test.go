package toolchain

// 本文件只放**跨用例共用的测试小工具**（原先散在 fallback_test.go 里）。
//
// 为什么要单独一份：自动回退那套已验证行为随业主 2026-10-07 的"不再支持源自动回退"整体删除，
// fallback_test.go 连带被删；但 local_test.go / shard_test.go 一直在用这里的几个助手
// （serveSource 的**请求计数**是"零网络/零下载"这类断言的唯一机器可验证依据）。

import (
	"fmt"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"strings"
	"testing"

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

// serveSource 起一个替身源，并返回**请求计数器**（用它证明"这一次真的没联网"）。
func serveSource(t *testing.T, handler http.HandlerFunc) (*httptest.Server, *int) {
	t.Helper()
	hits := 0
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		hits++
		handler(w, r)
	}))
	t.Cleanup(srv.Close)
	return srv, &hits
}

// writeSources 把被测目录的发布源写成指定地址。
//
// 只有一个源（业主 2026-10-07 起不再支持源自动回退／源切换），所以 update 段与 selfupdate 段
// 都写同一个地址；fallback_* 一个字都不写 —— 那两个键已不被任何代码读取。
func writeSources(t *testing.T, root, primary string) {
	t.Helper()
	settings := fmt.Sprintf(
		`{"selfupdate":{"endpoint":%q,"branch":"master"},`+
			`"update":{"endpoint":%q,"branch":"master"}}`,
		primary, primary)
	if err := os.WriteFile(filepath.Join(root, "launcher.settings.json"), []byte(settings), 0o644); err != nil {
		t.Fatal(err)
	}
}

func isFileForTest(p string) bool {
	st, err := os.Stat(p)
	return err == nil && !st.IsDir()
}

// readFile 读一个文件为字符串（读不到直接失败）。
func readFile(t *testing.T, p string) string {
	t.Helper()
	b, err := os.ReadFile(p)
	if err != nil {
		t.Fatalf("读 %s 失败：%v", p, err)
	}
	return string(b)
}
