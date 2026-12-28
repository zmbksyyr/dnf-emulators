package update

import (
	"context"
	"fmt"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"testing"
)

// speedUpRetries 把重试退避设为 0，避免用例白等十几秒。
func speedUpRetries(t *testing.T) {
	t.Helper()
	old := downloadBackoffBase
	downloadBackoffBase = 0
	t.Cleanup(func() { downloadBackoffBase = old })
}

// 下载中途失败（HTTP 500，玩家实测过）要重试，并从断点续传把文件拉完整。
func TestDownloadFileRetriesWithResume(t *testing.T) {
	speedUpRetries(t)
	const body = "0123456789abcdef"
	calls := 0
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		calls++
		if calls == 1 {
			// 第一次：500，模拟偶发失败（此时断点文件已存在，所以这次请求也带了 Range）
			http.Error(w, "boom", http.StatusInternalServerError)
			return
		}
		rng := r.Header.Get("Range")
		if rng == "" {
			t.Errorf("重试时应带 Range 续传，实际没有")
			_, _ = w.Write([]byte(body))
			return
		}
		var start int
		if _, err := fmt.Sscanf(rng, "bytes=%d-", &start); err != nil {
			t.Errorf("Range 头格式异常: %q", rng)
		}
		w.WriteHeader(http.StatusPartialContent)
		_, _ = w.Write([]byte(body[start:]))
	}))
	defer srv.Close()

	dst := filepath.Join(t.TempDir(), "equipment-full.data")
	// 预置半截文件，模拟"上次下载断在这里"
	if err := os.WriteFile(dst+".part", []byte(body[:5]), 0o644); err != nil {
		t.Fatal(err)
	}

	if err := downloadFile(context.Background(), srv.Client(), API{Base: srv.URL},
		"configs/equipment-full.data", "main", dst); err != nil {
		t.Fatalf("应重试并最终成功：%v", err)
	}
	got, err := os.ReadFile(dst)
	if err != nil {
		t.Fatal(err)
	}
	if string(got) != body {
		t.Fatalf("内容不完整（应拼成 %q）：%q", body, got)
	}
	if calls != 2 {
		t.Fatalf("应恰好请求 2 次（1 次失败 + 1 次续传），实际 %d", calls)
	}
	if _, err := os.Stat(dst + ".part"); !os.IsNotExist(err) {
		t.Fatal("成功后不应留下 .part 临时文件")
	}
}

// 404（上游确实没有这个文件）是确定性错误，不该重试。
func TestDownloadFileNoRetryOn404(t *testing.T) {
	speedUpRetries(t)
	calls := 0
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		calls++
		w.WriteHeader(http.StatusNotFound)
	}))
	defer srv.Close()

	dst := filepath.Join(t.TempDir(), "x.bin")
	if err := downloadFile(context.Background(), srv.Client(), API{Base: srv.URL}, "nope.bin", "main", dst); err == nil {
		t.Fatal("404 应返回错误")
	}
	if calls != 1 {
		t.Fatalf("404 不应重试，实际请求 %d 次", calls)
	}
}

// 重试都失败时：不产出成品文件，且错误信息里说明半截文件还在（可续传）。
func TestDownloadFileKeepsPartOnPersistentFailure(t *testing.T) {
	speedUpRetries(t)
	calls := 0
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		calls++
		w.WriteHeader(http.StatusInternalServerError)
	}))
	defer srv.Close()

	dst := filepath.Join(t.TempDir(), "x.bin")
	err := downloadFile(context.Background(), srv.Client(), API{Base: srv.URL}, "x.bin", "main", dst)
	if err == nil {
		t.Fatal("持续 500 应返回错误")
	}
	if calls != downloadAttempts {
		t.Fatalf("应尝试 %d 次，实际 %d", downloadAttempts, calls)
	}
	if _, statErr := os.Stat(dst); statErr == nil {
		t.Fatal("失败时不应产出成品文件")
	}
}
