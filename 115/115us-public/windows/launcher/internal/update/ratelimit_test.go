package update

import (
	"context"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"sync/atomic"
	"testing"
	"time"
)

// 上游返回 429 + Retry-After 时，必须等够它要求的时间再重试
// （玩家实测场景：一次更新上百个文件，raw 请求太密被按 IP 限流）。
func TestDownloadFileHonorsRetryAfter(t *testing.T) {
	speedUpRetries(t)
	oldWait := downloadRateLimitWait
	downloadRateLimitWait = 5 * time.Millisecond
	t.Cleanup(func() { downloadRateLimitWait = oldWait })

	var calls int32
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if atomic.AddInt32(&calls, 1) == 1 {
			w.Header().Set("Retry-After", "1")
			w.WriteHeader(http.StatusTooManyRequests)
			return
		}
		_, _ = w.Write([]byte("payload"))
	}))
	defer srv.Close()

	dst := filepath.Join(t.TempDir(), "f.txt")
	start := time.Now()
	if err := downloadFile(context.Background(), srv.Client(), API{Base: srv.URL}, "server/x.txt", "ref", dst); err != nil {
		t.Fatalf("第二次应当成功：%v", err)
	}
	if elapsed := time.Since(start); elapsed < time.Second {
		t.Errorf("应等满 Retry-After=1s 再重试，实际只等了 %v", elapsed)
	}
	b, err := os.ReadFile(dst)
	if err != nil || string(b) != "payload" {
		t.Fatalf("内容不对：%q（%v）", b, err)
	}
	if got := atomic.LoadInt32(&calls); got != 2 {
		t.Errorf("应当只重试一次，实际请求 %d 次", got)
	}
}

// 429 不带 Retry-After 时，用 downloadRateLimitWait 兜底（而不是用 1 秒量级的普通退避）。
func TestDownloadFileRateLimitFallbackWait(t *testing.T) {
	speedUpRetries(t)
	oldWait := downloadRateLimitWait
	downloadRateLimitWait = 40 * time.Millisecond
	t.Cleanup(func() { downloadRateLimitWait = oldWait })

	var calls int32
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if atomic.AddInt32(&calls, 1) <= 2 {
			w.WriteHeader(http.StatusTooManyRequests)
			return
		}
		_, _ = w.Write([]byte("ok"))
	}))
	defer srv.Close()

	dst := filepath.Join(t.TempDir(), "f.txt")
	start := time.Now()
	if err := downloadFile(context.Background(), srv.Client(), API{Base: srv.URL}, "server/y.txt", "ref", dst); err != nil {
		t.Fatalf("第三次应当成功：%v", err)
	}
	// 两次限流、各等 40ms
	if elapsed := time.Since(start); elapsed < 80*time.Millisecond {
		t.Errorf("限流等待没有生效，只等了 %v", elapsed)
	}
}
