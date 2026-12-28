package update

import (
	"context"
	"net/http"
	"net/http/httptest"
	"net/url"
	"os"
	"path/filepath"
	"strings"
	"sync"
	"sync/atomic"
	"testing"
	"time"
)

// TestApplyDownloadsInParallel 验证 Apply 的下载阶段真的在并发：
//
// 服务器在收到第二个并发请求前不发任何响应（release 闸门），若下载仍是串行的，
// 第二个请求永远不会到达，测试超时失败；若并发正常，两个请求同时在场即放行。
func TestApplyDownloadsInParallel(t *testing.T) {
	speedUpRetries(t)
	const nFiles = 6

	var (
		inflight atomic.Int32
		ready    = make(chan struct{})
		release  = make(chan struct{})
		once     sync.Once
	)
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if strings.Contains(r.URL.Path, "/repository/tree") {
			// 合并版 Apply 完成后会做全量对账（ReconcileTree）：返回空清单即通过
			_, _ = w.Write([]byte("[]"))
			return
		}
		if !strings.Contains(r.URL.Path, "/repository/files/") {
			w.WriteHeader(http.StatusNotFound)
			return
		}
		if inflight.Add(1) >= 2 {
			once.Do(func() { close(ready) })
		}
		<-release // 测试确认并发后再放行
		rest := r.URL.Path[strings.Index(r.URL.Path, "/repository/files/")+len("/repository/files/"):]
		rest = strings.TrimSuffix(rest, "/raw")
		p, err := url.PathUnescape(rest)
		if err != nil {
			http.Error(w, "bad path", http.StatusBadRequest)
			return
		}
		_, _ = w.Write([]byte("content-" + p))
	}))
	defer srv.Close()

	root := t.TempDir()
	res := CheckResult{
		Endpoint: srv.URL + "/user/repo",
		Branch:   "main",
		Remote:   Commit{SHA: "cafebabe"},
	}
	for i := 0; i < nFiles; i++ {
		res.Files = append(res.Files, FileChange{
			Path:   "server/f" + string(rune('0'+i)) + ".txt",
			Action: ActionAdd,
		})
	}

	doneCh := make(chan error, 1)
	go func() {
		_, err := Apply(context.Background(), Options{Root: root}, res)
		doneCh <- err
	}()

	select {
	case <-ready:
		// 并发成立：至少两个请求已同时在场
	case <-time.After(5 * time.Second):
		close(release) // 先放行，避免泄漏的请求卡住服务器清理
		t.Fatal("未检测到并发下载：第二个请求迟迟没有到达（下载仍是串行的）")
	}
	close(release)
	if err := <-doneCh; err != nil {
		t.Fatalf("Apply 失败：%v", err)
	}
	for i := 0; i < nFiles; i++ {
		name := "server/f" + string(rune('0'+i)) + ".txt"
		if !fileExists(filepath.Join(root, filepath.FromSlash(name))) {
			t.Fatalf("文件未落地：%s", name)
		}
	}
}

// TestRateGateParksAndReleases 验证限流闸门：park 后 wait 必须等到冷却结束，冷却结束后立即放行。
func TestRateGateParksAndReleases(t *testing.T) {
	var g rateGate
	g.park(300 * time.Millisecond)

	start := time.Now()
	if err := g.wait(context.Background()); err != nil {
		t.Fatalf("wait 不应报错：%v", err)
	}
	if elapsed := time.Since(start); elapsed < 250*time.Millisecond {
		t.Errorf("park 后 wait 应等到冷却结束，实际只等了 %v", elapsed)
	}

	start = time.Now()
	if err := g.wait(context.Background()); err != nil {
		t.Fatalf("冷却结束后 wait 不应报错：%v", err)
	}
	if elapsed := time.Since(start); elapsed > 100*time.Millisecond {
		t.Errorf("冷却结束后应立即放行，实际等了 %v", elapsed)
	}
}

// TestApplySucceedsAfterRateLimit 验证并发下载遇到一次 429 后能整体成功：
// 一个请求被限流 → 闸门刹车 → 各自重试 → 全部文件落地，闸门不会造成死锁。
func TestApplySucceedsAfterRateLimit(t *testing.T) {
	speedUpRetries(t)
	oldWait := downloadRateLimitWait
	downloadRateLimitWait = 30 * time.Millisecond
	t.Cleanup(func() { downloadRateLimitWait = oldWait })

	var calls atomic.Int32
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if strings.Contains(r.URL.Path, "/repository/tree") {
			// 合并版 Apply 完成后会做全量对账（ReconcileTree）：返回空清单即通过
			_, _ = w.Write([]byte("[]"))
			return
		}
		if !strings.Contains(r.URL.Path, "/repository/files/") {
			w.WriteHeader(http.StatusNotFound)
			return
		}
		if calls.Add(1) == 1 {
			w.WriteHeader(http.StatusTooManyRequests) // 只限流一次
			return
		}
		_, _ = w.Write([]byte("ok"))
	}))
	defer srv.Close()

	root := t.TempDir()
	res := CheckResult{
		Endpoint: srv.URL + "/user/repo",
		Branch:   "main",
		Remote:   Commit{SHA: "deadc0de"},
	}
	for _, name := range []string{"a.txt", "b.txt", "c.txt", "d.txt"} {
		res.Files = append(res.Files, FileChange{Path: "server/" + name, Action: ActionAdd})
	}

	out, err := Apply(context.Background(), Options{Root: root}, res)
	if err != nil {
		t.Fatalf("限流后整体重试应当成功：%v", err)
	}
	if out.Added != 4 {
		t.Fatalf("应落地 4 个文件，实际 Added=%d", out.Added)
	}
	for _, name := range []string{"a.txt", "b.txt", "c.txt", "d.txt"} {
		got, err := os.ReadFile(filepath.Join(root, "server", name))
		if err != nil || string(got) != "ok" {
			t.Fatalf("文件内容不对：%s（%q，%v）", name, got, err)
		}
	}
}
