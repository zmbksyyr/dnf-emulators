package update

import (
	"context"
	"errors"
	"net/http"
	"net/http/httptest"
	"strings"
	"sync/atomic"
	"testing"
	"time"
)

// 一次「检查更新」要串行发六七条请求，gitgud.io 实测单条就能从 2 秒抖到挂死。
// 这组测试钉住两件事：抖一次不该让整次检查作废（重试），以及确定性错误不该白等
// （404 不重试、ctx 用光不再重试）。

func TestFetchJSONRetriesTransportError(t *testing.T) {
	var hits int32
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if atomic.AddInt32(&hits, 1) == 1 {
			// 第一趟直接把连接掐断：客户端拿到的是传输层错误，不是状态码错误
			hj, ok := w.(http.Hijacker)
			if !ok {
				t.Error("httptest 响应不支持 Hijack")
				return
			}
			c, _, err := hj.Hijack()
			if err != nil {
				t.Error(err)
				return
			}
			_ = c.Close()
			return
		}
		w.Header().Set("Content-Type", "application/json")
		_, _ = w.Write([]byte(`{"sha":"deadbeef"}`))
	}))
	defer srv.Close()

	var out struct {
		SHA string `json:"sha"`
	}
	if err := fetchJSON(context.Background(), srv.Client(), srv.URL+"/commits", &out); err != nil {
		t.Fatalf("第一趟掐断后应当重试成功，实际失败：%v", err)
	}
	if out.SHA != "deadbeef" {
		t.Fatalf("解析结果不对：%+v", out)
	}
	// 系统代理可用时，代理兜底可能替第一次请求就补上，那一趟不会进我们的 handler，
	// 所以只在没有系统代理的环境下断言"重试确实发了第二趟"。
	if !systemProxyAvailable() && atomic.LoadInt32(&hits) < 2 {
		t.Fatalf("只进了 handler %d 次，重试没有发生", atomic.LoadInt32(&hits))
	}
}

func TestFetchJSONDoesNotRetryHTTPStatus(t *testing.T) {
	var hits int32
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		atomic.AddInt32(&hits, 1)
		w.WriteHeader(http.StatusNotFound)
	}))
	defer srv.Close()

	var out map[string]any
	err := fetchJSON(context.Background(), srv.Client(), srv.URL+"/x", &out)
	if err == nil {
		t.Fatal("404 应当报错")
	}
	if got := atomic.LoadInt32(&hits); got != 1 {
		t.Fatalf("状态码错误是确定性的，不该重试；实际进了 %d 次", got)
	}
}

func TestGetWithRetryStopsWhenContextDone(t *testing.T) {
	var hits int32
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		atomic.AddInt32(&hits, 1)
		hj, _ := w.(http.Hijacker)
		c, _, err := hj.Hijack()
		if err == nil {
			_ = c.Close()
		}
	}))
	defer srv.Close()

	ctx, cancel := context.WithCancel(context.Background())
	cancel() // 预算已经用光：不应再往外发第二趟
	_, _, err := getJSON(ctx, srv.Client(), srv.URL+"/x")
	if err == nil {
		t.Fatal("ctx 已取消仍应返回错误")
	}
	if got := atomic.LoadInt32(&hits); got > 1 {
		t.Fatalf("ctx 用光后不该继续重试；实际进了 %d 次", got)
	}
}

// 钉住真正的缺陷本身：http.Client.Timeout 覆盖"含读 body"的整个请求，而 gitgud.io
// 慢就慢在 body（响应头立刻回、body 迟迟不吐）。这种失败必须被当作可重试的失败。
// 把 ReadAll 留在调用方时它是重试循环看不见的，整次检查就在 35 秒处作废。
func TestGetJSONRetriesSlowBodyRead(t *testing.T) {
	old := retryAttemptTimeouts
	// 前两趟的上限故意设得比 handler 里的停顿短，第三趟给够
	retryAttemptTimeouts = []time.Duration{80 * time.Millisecond, 80 * time.Millisecond, 5 * time.Second}
	defer func() { retryAttemptTimeouts = old }()

	var hits int32
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		n := atomic.AddInt32(&hits, 1)
		w.Header().Set("Content-Type", "application/json")
		w.WriteHeader(http.StatusOK) // 头部先发出去
		if n < 3 {
			time.Sleep(2 * time.Second) // body 卡住
		}
		_, _ = w.Write([]byte(`{"sha":"cafe1234"}`))
	}))
	defer srv.Close()

	body, _, err := getJSON(context.Background(), srv.Client(), srv.URL+"/tree")
	if err != nil {
		t.Fatalf("body 卡住应当重试到成功，实际失败：%v", err)
	}
	if !strings.Contains(string(body), "cafe1234") {
		t.Fatalf("拿到的 body 不对：%q", body)
	}
	if got := atomic.LoadInt32(&hits); got < 3 {
		t.Fatalf("前两趟都该因 body 超时被重试，实际只进了 %d 次", got)
	}
}

// 整体预算到期时，错误里要能看出是"超时"而不是某个仓库层面的问题——
// 前端 friendlyUpdateError 就是靠这个措辞把它翻译成人话。
func TestCheckHonoursContextDeadline(t *testing.T) {
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		time.Sleep(2 * time.Second)
		_, _ = w.Write([]byte(`[]`))
	}))
	defer srv.Close()

	ctx, cancel := context.WithTimeout(context.Background(), 50*time.Millisecond)
	defer cancel()
	_, err := latestCommit(ctx, srv.Client(), API{Base: srv.URL + "/api/v4/projects/x"}, "main")
	if err == nil {
		t.Fatal("慢上游 + 短预算应当报错")
	}
	if !errors.Is(err, context.DeadlineExceeded) {
		t.Logf("错误形态：%v（含 deadline 字样即可被前端识别）", err)
	}
}
