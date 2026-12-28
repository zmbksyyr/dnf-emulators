package update

import (
	"context"
	"errors"
	"io"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"sync"
	"sync/atomic"
	"testing"
	"time"

	"dfolauncher/internal/nethealth"
)

// 本文件钉住"403 到底是谁的错"这件事（业主 2026-10-05 现场：下拉更新报 403）。
//
// 原来四种 403（配额用尽 / 突发限流 / 被直接拒绝 / 缺 User-Agent）在代码里全都汇成
// 一句 "HTTP 403" 或 "被上游 WAF/防盗链拦截"，玩家拿不到任何下一步；这里逐条钉死
// 它们各自的文案、**要不要重试**，以及请求数（重试就是配额与时间的双重浪费）。

// requestLog 记录每个出站请求的 User-Agent 与路径。
type requestLog struct {
	mu    sync.Mutex
	uas   []string
	paths []string
}

func (l *requestLog) wrap(inner http.Handler) http.Handler {
	return http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		l.mu.Lock()
		l.uas = append(l.uas, r.Header.Get("User-Agent"))
		l.paths = append(l.paths, r.URL.Path)
		l.mu.Unlock()
		inner.ServeHTTP(w, r)
	})
}

func (l *requestLog) count(pred func(path string) bool) int {
	l.mu.Lock()
	defer l.mu.Unlock()
	n := 0
	for _, p := range l.paths {
		if pred(p) {
			n++
		}
	}
	return n
}

func (l *requestLog) all() int { return l.count(func(string) bool { return true }) }

func (l *requestLog) snapshot() (uas, paths []string) {
	l.mu.Lock()
	defer l.mu.Unlock()
	return append([]string(nil), l.uas...), append([]string(nil), l.paths...)
}

// 更新链路上的**每一个**请求都必须带产品 User-Agent（api 接口 + raw 文件 + 清单分页）。
//
// 为什么值得一条用例：仓库里原来一处都没设 UA，靠的是 Go 的缺省值 "Go-http-client/1.1"。
// 那份缺省值不会被 GitHub 拦（所以"少 UA"不是 403 的成因），但它认不出是谁在打接口 ——
// 上游按 IP 限流、封禁或排查滥用时只能看到一个匿名客户端。
func TestUpdateFlowSendsProductUserAgentEverywhere(t *testing.T) {
	log := &requestLog{}
	m := &mockGitLab{
		latestSHA: "bbbbbbbb",
		commits:   []map[string]any{commit("bbbbbbbb", "fix(server): 改动")},
		diffs: []map[string]any{
			{"new_path": "server/work/dfo-lan/a.go", "old_path": "server/work/dfo-lan/a.go"},
		},
		files: map[string]string{"server/work/dfo-lan/a.go": "package a // v2"},
	}
	srv := httptest.NewServer(log.wrap(m.handler(t)))
	defer srv.Close()

	root := t.TempDir()
	if err := os.MkdirAll(filepath.Join(root, "server", "work", "dfo-lan"), 0o755); err != nil {
		t.Fatal(err)
	}
	opt := Options{Endpoint: srv.URL + "/user/repo", Branch: "main", Root: root}
	if err := SetBaseline(root, opt.Endpoint, "main", "aaaaaaaa"); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(root, "server", "work", "dfo-lan", "a.go"),
		[]byte("package a // v1"), 0o644); err != nil {
		t.Fatal(err)
	}
	// 本地那份是上一次同步写下的：本地改动保护走台账（离线判据），本轮请求集合与从前一致。
	seedAppliedLedgerFiles(t, root, map[string]string{"server/work/dfo-lan/a.go": "package a // v1"})

	res, err := Check(context.Background(), opt)
	if err != nil {
		t.Fatalf("Check 失败：%v", err)
	}
	if _, err := Apply(context.Background(), opt, res); err != nil {
		t.Fatalf("Apply 失败：%v", err)
	}

	uas, paths := log.snapshot()
	if len(paths) == 0 {
		t.Fatal("整轮更新一个请求都没发出来，用例没有意义")
	}
	want := nethealth.UserAgent()
	for i, ua := range uas {
		if ua != want {
			t.Errorf("第 %d 个请求（%s）的 User-Agent 是 %q，期望 %q", i+1, paths[i], ua, want)
		}
		if ua == "" || strings.Contains(ua, "Go-http-client") {
			t.Errorf("第 %d 个请求（%s）带的是空值或 Go 的缺省标识：%q", i+1, paths[i], ua)
		}
	}
	if !strings.HasPrefix(want, "DFO115US-Launcher/") || !strings.Contains(want, "github.com") {
		t.Errorf("产品标识应形如 DFO115US-Launcher/<版本> (+<仓库地址>)，实际 %q", want)
	}
	// 覆盖面：清单（tree）、变更对比（compare）与文件本体（raw）三类请求都在其中。
	for _, probe := range []struct {
		name string
		pred func(string) bool
	}{
		{"文件清单", func(p string) bool { return strings.Contains(p, "/repository/tree") }},
		{"变更对比", func(p string) bool { return strings.Contains(p, "/repository/compare") }},
		{"文件本体", func(p string) bool { return strings.Contains(p, "/repository/files/") }},
	} {
		if log.count(probe.pred) == 0 {
			t.Errorf("%s 这类请求没被覆盖到（用例需要它）：%v", probe.name, paths)
		}
	}
}

// 配额用尽的 403（GitHub：X-RateLimit-Remaining: 0 + X-RateLimit-Reset）
// 必须给出"什么时候能好、现在能做什么"，而且**不重试**（重试不会有不同结果，只会更慢）。
func TestCheck403QuotaExhaustedIsActionable(t *testing.T) {
	resetQuotaStates()
	t.Cleanup(resetQuotaStates)

	reset := time.Now().Add(47 * time.Minute).Truncate(time.Second)
	log := &requestLog{}
	srv := httptest.NewServer(log.wrap(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		w.Header().Set("X-RateLimit-Limit", "60")
		w.Header().Set("X-RateLimit-Remaining", "0")
		w.Header().Set("X-RateLimit-Reset", strconv.FormatInt(reset.Unix(), 10))
		w.Header().Set("Content-Type", "application/json")
		w.WriteHeader(http.StatusForbidden)
		_, _ = io.WriteString(w, `{"message":"API rate limit exceeded for 203.0.113.7.",`+
			`"documentation_url":"https://docs.github.com/rest/overview/resources-in-the-rest-api#rate-limiting"}`)
	})))
	defer srv.Close()

	opt := Options{Endpoint: srv.URL + "/user/repo", Branch: "main", Root: t.TempDir()}
	_, err := Check(context.Background(), opt)
	if err == nil {
		t.Fatal("配额用尽必须如实失败，绝不能静默当成「已是最新」")
	}
	if !errors.Is(err, ErrRateLimited) {
		t.Errorf("应能按哨兵认出这是限流：%v", err)
	}
	if errors.Is(err, ErrUpstreamDenied) {
		t.Errorf("限流不该被当成「被拒绝」：%v", err)
	}
	msg := err.Error()
	for _, want := range []string{
		"剩余 0/60",                                // 配额现状
		reset.Local().Format("2006-01-02 15:04"), // 什么时候重置（玩家能对表）
		"重置",                                     // 说清是"等到重置"而不是"反复重试"
		"换",                                      // 给出此刻唯一能立刻解决的动作
		"上游限流或配额已用尽",                             // 分类明确
	} {
		if !strings.Contains(msg, want) {
			t.Errorf("配额用尽的文案里缺少 %q：\n%s", want, msg)
		}
	}
	if strings.Contains(msg, "WAF") || strings.Contains(msg, "防盗链") {
		t.Errorf("配额问题不能被说成被拦截（那会指去错误的排查方向）：\n%s", msg)
	}
	if got := log.all(); got != 1 {
		t.Errorf("配额 403 不该重试：期望 1 次请求，实际 %d 次（%v）", got, log.paths)
	}
}

// 没有任何限流信号的 403 = 被直接拒绝：如实失败、**一次都不重试**，并说清重试没用。
func TestCheck403WithoutRateLimitSignalsIsBlocked(t *testing.T) {
	log := &requestLog{}
	srv := httptest.NewServer(log.wrap(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		w.WriteHeader(http.StatusForbidden) // 既没有配额头，也没有 Retry-After，正文为空
	})))
	defer srv.Close()

	opt := Options{Endpoint: srv.URL + "/user/repo", Branch: "main", Root: t.TempDir()}
	_, err := Check(context.Background(), opt)
	if err == nil {
		t.Fatal("被拒绝必须如实失败")
	}
	if !errors.Is(err, ErrUpstreamDenied) {
		t.Errorf("应能按哨兵认出这是「被直接拒绝」：%v", err)
	}
	if errors.Is(err, ErrRateLimited) {
		t.Errorf("没有配额/限流信号时不能当成限流：%v", err)
	}
	msg := err.Error()
	for _, want := range []string{"没有任何配额", "换", "不会对这类拒绝重试"} {
		if !strings.Contains(msg, want) {
			t.Errorf("被拒绝的文案里缺少 %q：\n%s", want, msg)
		}
	}
	if got := log.all(); got != 1 {
		t.Errorf("被拒绝的 403 绝不能重试：期望 1 次请求，实际 %d 次（%v）", got, log.paths)
	}
}

// 下载路径上的"被拒绝"403 同样只发一次请求（原来也是 fatal，但文案说不清是拦还是限流）。
func TestDownload403BlockedFailsOnceWithoutRetry(t *testing.T) {
	speedUpRetries(t)
	resetQuotaStates()
	t.Cleanup(resetQuotaStates)

	var calls atomic.Int32
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		calls.Add(1)
		w.WriteHeader(http.StatusForbidden)
	}))
	defer srv.Close()

	dst := filepath.Join(t.TempDir(), "f.txt")
	err := downloadFile(context.Background(), srv.Client(), API{Base: srv.URL}, "server/a.go", "ref", dst)
	if err == nil {
		t.Fatal("被拒绝时必须失败")
	}
	if !errors.Is(err, ErrUpstreamDenied) {
		t.Errorf("应认出这是「被直接拒绝」：%v", err)
	}
	if !strings.Contains(err.Error(), "没有任何配额") {
		t.Errorf("文案应说清「没有限流信号」：%v", err)
	}
	if got := calls.Load(); got != 1 {
		t.Errorf("被拒绝的下载不该重试：实际请求 %d 次", got)
	}
}

// 403 带的是 GitLab 那套头（RateLimit-*，gitgud.io 实测就是这套）时：
// 既认出是配额，又**不要**为了等一小时而在这里空转（4 次重试 × 5 分钟会把玩家钉在进度条上）。
func TestDownload403GitLabQuotaHeadersFailFastInsteadOfHanging(t *testing.T) {
	speedUpRetries(t)
	resetQuotaStates()
	t.Cleanup(resetQuotaStates)

	reset := time.Now().Add(30 * time.Minute)
	var calls atomic.Int32
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		calls.Add(1)
		w.Header().Set("RateLimit-Limit", "300")
		w.Header().Set("RateLimit-Remaining", "0")
		w.Header().Set("RateLimit-Reset", strconv.FormatInt(reset.Unix(), 10))
		w.Header().Set("RateLimit-Name", "throttle_unauthenticated_api")
		w.WriteHeader(http.StatusForbidden)
		_, _ = io.WriteString(w, "Retry later")
	}))
	defer srv.Close()

	dst := filepath.Join(t.TempDir(), "f.txt")
	err := downloadFile(context.Background(), srv.Client(), API{Base: srv.URL}, "server/a.go", "ref", dst)
	if err == nil {
		t.Fatal("配额用尽时必须失败")
	}
	if !errors.Is(err, ErrRateLimited) {
		t.Errorf("GitLab 的 RateLimit-* 头也应被认成限流：%v", err)
	}
	if !strings.Contains(err.Error(), "剩余 0/300") {
		t.Errorf("文案应带上 GitLab 风格的配额现状：%v", err)
	}
	if got := calls.Load(); got != 1 {
		t.Errorf("等待时间远超可自动重试的上限，应立刻如实报错而不是空转：实际请求 %d 次", got)
	}
}

// 缺 User-Agent 的 403（GitHub 的 administrative rules）要能被单独认出来并点名是启动器缺陷。
func TestDescribeHTTPFailureRecognizesMissingUserAgent(t *testing.T) {
	const body = `Request forbidden by administrative rules. Please make sure your request has a User-Agent header` +
		` (https://docs.github.com/en/rest/using-the-rest-api/troubleshooting-the-rest-api#user-agent-required).`
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		w.WriteHeader(http.StatusForbidden)
		_, _ = io.WriteString(w, body)
	}))
	defer srv.Close()

	resp, err := srv.Client().Get(srv.URL)
	if err != nil {
		t.Fatal(err)
	}
	defer resp.Body.Close()
	data, _ := io.ReadAll(resp.Body)
	got := HTTPFailureError(srv.URL, resp, data).Error()
	if !strings.Contains(got, "User-Agent") || !strings.Contains(got, "启动器自身的缺陷") {
		t.Errorf("应点名「缺客户端标识」这一类并说明是启动器缺陷：%v", got)
	}
	if errors.Is(HTTPFailureError(srv.URL, resp, data), ErrRateLimited) {
		t.Errorf("缺 UA 不是限流：%v", got)
	}
}

// 头解析：GitHub 的 X-RateLimit-*（Unix 秒）与 GitLab 的 RateLimit-*（Unix 秒 / HTTP 日期）都要认。
func TestReadRateInfoParsesBothHeaderDialects(t *testing.T) {
	reset := time.Now().Add(time.Hour).Truncate(time.Second)
	build := func(set func(http.Header), body string) rateInfo {
		rec := httptest.NewRecorder()
		set(rec.Header())
		rec.WriteHeader(http.StatusForbidden)
		if body != "" {
			_, _ = rec.WriteString(body)
		}
		return readRateInfo(rec.Result(), []byte(body))
	}
	const quotaBody = "API rate limit exceeded for 1.2.3.4"

	gh := build(func(h http.Header) {
		h.Set("X-RateLimit-Limit", "60")
		h.Set("X-RateLimit-Remaining", "0")
		h.Set("X-RateLimit-Reset", strconv.FormatInt(reset.Unix(), 10))
	}, quotaBody)
	if gh.Remaining != 0 || gh.Limit != 60 || !gh.Reset.Equal(reset) {
		t.Fatalf("GitHub 头解析不对：%+v", gh)
	}
	if !gh.rateLimited() || !gh.quotaExhausted() {
		t.Fatalf("GitHub 配额用尽应判为限流且已用尽：%+v", gh)
	}
	if gh.uaRequired() {
		t.Error("这条正文不是缺 UA 的文案")
	}

	gl := build(func(h http.Header) {
		h.Set("RateLimit-Limit", "300")
		h.Set("RateLimit-Remaining", "0")
		h.Set("RateLimit-Reset", strconv.FormatInt(reset.Unix(), 10))
		h.Set("RateLimit-ResetTime", reset.UTC().Format(http.TimeFormat))
	}, "Retry later")
	if gl.Remaining != 0 || gl.Limit != 300 || !gl.Reset.Equal(reset) {
		t.Fatalf("GitLab 头解析不对：%+v", gl)
	}
	if !gl.rateLimited() {
		t.Fatalf("GitLab 配额用尽应判为限流：%+v", gl)
	}

	// Retry-After 的两种形态（秒数与 HTTP 日期）。
	secs := build(func(h http.Header) { h.Set("Retry-After", "30") }, "")
	if secs.RetryAfter != 30*time.Second {
		t.Errorf("Retry-After 秒数形态解析不对：%v", secs.RetryAfter)
	}
	if !secs.rateLimited() {
		t.Error("带 Retry-After 的 403 是限流（不需要配额头）")
	}
	date := build(func(h http.Header) {
		h.Set("Retry-After", time.Now().Add(45*time.Second).UTC().Format(http.TimeFormat))
	}, "")
	if date.RetryAfter <= 0 {
		t.Errorf("Retry-After 日期形态没解析出来：%v", date.RetryAfter)
	}

	// 一个字都没有的 403：不是限流，是被拒绝。
	bare := build(func(http.Header) {}, "")
	if bare.rateLimited() {
		t.Error("没有任何信号的 403 不能判成限流")
	}
	if bare.quotaExhausted() {
		t.Error("没有配额头就不能说配额已用尽（那是猜）")
	}
}
