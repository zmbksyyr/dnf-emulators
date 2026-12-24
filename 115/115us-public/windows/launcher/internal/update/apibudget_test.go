package update

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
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

// 本文件钉住两件事：
//
//	① 一次刷新到底要花掉多少次接口调用 —— 未登录的 GitHub 配额只有 60 次/小时/IP，
//	   而**重定向也算一跳**（实测：默认源已被改名，旧地址 301 → /repositories/<id>），
//	   所以每一次多余的调用都是"更早点到 403"；
//	② 在途请求数有确定上限 —— 业主怀疑的"并发太多被限流"在 GitHub 二级限流口径里成立
//	   （官方要求串行发请求），所以这个上限必须是被钉住的常数，而不是随调用点增长。

// 一次刷新 = 3 次接口调用（最新提交 + 变更对比 + 文件清单），而且**应用阶段不再重复取清单**。
//
// 原来"检查 → 应用"这条路上同一份清单会被要三次（Check / Apply 前 / 应用后对账），
// 按提交 SHA 命中进程内缓存后才只有一次。这条用例把它钉住：多一次都要报出来。
//
// 注意提交 SHA 必须是**完整 40 位**：清单缓存只对不可变的 ref 生效（分支名会移动，
// 缓存它会拿到过期清单）。真实上游给的就是 40 位 SHA，所以这条路径在生产上必然命中。
func TestOneRefreshMakesThreeAPICallsAndApplyReusesTheTree(t *testing.T) {
	const (
		newSHA = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"
		oldSHA = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
	)
	log := &requestLog{}
	m := &mockGitLab{
		latestSHA: newSHA,
		commits:   []map[string]any{commit(newSHA, "fix(server): 改动")},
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
	if err := SetBaseline(root, opt.Endpoint, "main", oldSHA); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(root, "server", "work", "dfo-lan", "a.go"),
		[]byte("package a // v1"), 0o644); err != nil {
		t.Fatal(err)
	}
	// 本地那份是**上一次同步写下的**（应用台账）⇒ 本地改动保护走离线判据，不额外打接口。
	// 这条同时钉住"本地改动保护不吃接口预算"：只有台账里没有这个路径时它才会去问基线清单。
	seedAppliedLedgerFiles(t, root, map[string]string{"server/work/dfo-lan/a.go": "package a // v1"})

	// GitLab 方言下"文件本体"也走 /api/v4/... 前缀（/repository/files/<path>/raw），
	// 那是**不计接口配额**的下载，必须与真正的接口调用分开数。
	isRaw := func(p string) bool { return strings.Contains(p, "/repository/files/") }
	isAPI := func(p string) bool { return strings.Contains(p, "/api/v4/") && !isRaw(p) }
	isTree := func(p string) bool { return strings.Contains(p, "/repository/tree") }

	res, err := Check(context.Background(), opt)
	if err != nil {
		t.Fatalf("Check 失败：%v", err)
	}
	if got := log.count(isAPI); got != 3 {
		t.Errorf("一次刷新的接口调用应为 3 次（最新提交 + 变更对比 + 文件清单），实际 %d 次：%v", got, log.paths)
	}
	if got := log.count(isTree); got != 1 {
		t.Errorf("文件清单只该取一遍，实际 %d 次：%v", got, log.paths)
	}

	if _, err := Apply(context.Background(), opt, res); err != nil {
		t.Fatalf("Apply 失败：%v", err)
	}
	if got := log.count(isAPI); got != 3 {
		t.Errorf("应用阶段不该再打接口（Check 取到的清单必须按提交 SHA 复用），实际总共 %d 次：%v",
			got, log.paths)
	}
	if got := log.count(isTree); got != 1 {
		t.Errorf("应用阶段又取了一遍文件清单（对账本该命中缓存），实际 %d 次：%v", got, log.paths)
	}
	if got := log.count(isRaw); got != 1 {
		t.Errorf("应用阶段唯一的额外请求应只有文件本体，实际 %d 次：%v", got, log.paths)
	}

	// 再点一次「检查更新」（已在最新上）：只剩下"问一次最新提交"这一次调用，清单仍走缓存。
	before := log.count(isAPI)
	res2, err := Check(context.Background(), opt)
	if err != nil {
		t.Fatalf("第二次 Check 失败：%v", err)
	}
	if res2.HasUpdate {
		t.Fatalf("刚应用完不该再有更新：%+v", res2)
	}
	if got := log.count(isAPI) - before; got != 1 {
		t.Errorf("已是最新时一次刷新只该花 1 次接口调用（清单按 SHA 复用），实际 %d 次：%v",
			got, log.paths[before:])
	}
}

// 提交订阅（atom）可用时**一次接口调用都不花** —— 这是"取最新提交"这一步不烧配额的保证。
//
// 现场背景（见 latestCommit 的注释）：2026-10-05 18:51 正是 api.github.com 的 403 把
// 「以此为起点」顶掉的，改走提交订阅后这一步不再计入配额。
func TestLatestCommitPrefersAtomAndSpendsNoQuota(t *testing.T) {
	var apiCalls atomic.Int32
	apiSrv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		apiCalls.Add(1)
		w.WriteHeader(http.StatusForbidden)
		_, _ = io.WriteString(w, "接口不该被调用：atom 已经给得出最新提交")
	}))
	defer apiSrv.Close()

	var atomCalls atomic.Int32
	const feed = `<?xml version="1.0" encoding="UTF-8"?>
<feed xmlns="http://www.w3.org/2005/Atom">
  <entry>
    <id>tag:github.com,2008:Grit::Commit/6fc705714c08a679ff5c52b501dc7c91940410d5</id>
    <title>Merge branch 'main' into 'main'</title>
    <updated>2026-10-04T16:53:24Z</updated>
    <author><name>RicardoLz</name></author>
  </entry>
</feed>`
	atomSrv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		atomCalls.Add(1)
		w.Header().Set("Content-Type", "application/atom+xml; charset=utf-8")
		_, _ = io.WriteString(w, feed)
	}))
	defer atomSrv.Close()

	old := commitAtom
	commitAtom = func(API, string) string { return atomSrv.URL + "/u/r/commits/main.atom" }
	t.Cleanup(func() { commitAtom = old })

	a := API{Base: apiSrv.URL, GitHub: true, RawBase: atomSrv.URL}
	c, err := latestCommit(context.Background(), nethealth.Client(10*time.Second), a, "main")
	if err != nil {
		t.Fatalf("应走提交订阅拿到最新提交：%v", err)
	}
	if len(c.SHA) != 40 || c.Title == "" {
		t.Fatalf("提交订阅解析结果不对：%+v", c)
	}
	if got := apiCalls.Load(); got != 0 {
		t.Errorf("提交订阅可用时不该碰 api 接口（那是唯一的配额来源），实际调用 %d 次", got)
	}
	if got := atomCalls.Load(); got != 1 {
		t.Errorf("提交订阅应只取一次，实际 %d 次", got)
	}
}

// 同一站点的在途请求数必须有确定上限：GitHub 的二级限流明确针对"并发发请求"。
//
// 用例把分页并发调到 8（原来的 treePageWorkers）再观察：无论上游有多少页要取，
// 同时在途的请求都不能超过 apiMaxInFlight。
func TestUpstreamTreeInFlightRequestsAreBounded(t *testing.T) {
	oldWorkers := treePageWorkers
	treePageWorkers = 8 // 原来的并发度：闸门必须把它压下来
	t.Cleanup(func() { treePageWorkers = oldWorkers })
	if apiMaxInFlight >= treePageWorkers {
		t.Fatalf("用例前提不成立：闸门上限 %d 必须小于分页并发 %d", apiMaxInFlight, treePageWorkers)
	}

	const pages = 14 // 每页装满 100 条 → 一定会走并发分页
	var (
		mu        sync.Mutex
		inFlight  int
		maxFlight int
		served    int
	)
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if !strings.Contains(r.URL.Path, "/repository/tree") {
			http.NotFound(w, r)
			return
		}
		mu.Lock()
		inFlight++
		served++
		if inFlight > maxFlight {
			maxFlight = inFlight
		}
		mu.Unlock()

		time.Sleep(15 * time.Millisecond) // 拉宽并发窗口，让"在途数"真的测得出来

		w.Header().Set("X-Total-Pages", strconv.Itoa(pages))
		w.Header().Set("Content-Type", "application/json")
		entries := make([]map[string]string, 0, 100)
		for i := 0; i < 100; i++ { // 目录条目也算页内条目（GitLab 真实形态）
			entries = append(entries, map[string]string{"path": fmt.Sprintf("server/dir%03d", i), "type": "tree", "id": "d"})
		}
		_ = json.NewEncoder(w).Encode(entries)

		mu.Lock()
		inFlight--
		mu.Unlock()
	}))
	defer srv.Close()

	if _, err := UpstreamTree(context.Background(), srv.Client(), API{Base: srv.URL}, "main", "server"); err != nil {
		t.Fatalf("UpstreamTree 失败：%v", err)
	}

	mu.Lock()
	gotMax, gotServed := maxFlight, served
	mu.Unlock()
	if gotMax > apiMaxInFlight {
		t.Errorf("同一站点同时在途 %d 个请求，超过上限 %d 个 —— 并发正是二级限流针对的行为",
			gotMax, apiMaxInFlight)
	}
	if gotMax < 2 {
		t.Errorf("用例没有真的产生并发（最大在途 %d），钉不住这个上限", gotMax)
	}
	if gotServed != pages {
		t.Errorf("应取满 %d 页，实际 %d 页", pages, served)
	}
}

// githubRefsHandler 模拟 GitHub 的 tags / branches / commits/{sha} 三个端点。
//
// 为什么 tags 需要逐条补时间：GitHub 的 /tags 只给名字与提交 SHA，不给时间，而界面要按
// 提交时间从新到旧排序 —— 这**每个标签一次**的调用就是发布通道的主要配额开销。
func githubRefsHandler(log *requestLog, tags int) http.Handler {
	inner := http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		w.Header().Set("Content-Type", "application/json")
		p := r.URL.Path
		switch {
		case strings.HasSuffix(p, "/tags"):
			out := make([]map[string]any, 0, tags)
			for i := 0; i < tags; i++ {
				sha := strings.Repeat(strconv.Itoa(i+1), 40)
				out = append(out, map[string]any{"name": fmt.Sprintf("v1.0.%d", i), "commit": map[string]any{"sha": sha}})
			}
			_ = json.NewEncoder(w).Encode(out)
		case strings.HasSuffix(p, "/branches"):
			_ = json.NewEncoder(w).Encode([]map[string]any{})
		case strings.Contains(p, "/commits/"):
			sha := p[strings.LastIndex(p, "/")+1:]
			when := "2026-09-18T10:00:00Z"
			if strings.HasPrefix(sha, "1") { // v1.0.0（第一个标签）给一个更新的时间
				when = "2026-10-01T10:00:00Z"
			}
			_ = json.NewEncoder(w).Encode(map[string]any{
				"sha": sha,
				"commit": map[string]any{
					"message": "提交 " + sha[:4],
					"author":  map[string]any{"name": "上游", "date": when},
				},
			})
		default:
			http.NotFound(w, r)
		}
	})
	if log == nil {
		return inner
	}
	return log.wrap(inner)
}

// 发布通道的清单在 30 秒内只真联网一次（版本下拉与「跟随最新」会各要一遍），
// 且缓存不能与调用方共享条目（调用方会往上写 Latest/Current）。
func TestReleaseRefsIsReusedWithinTTL(t *testing.T) {
	resetRefsCache()
	resetQuotaStates()
	t.Cleanup(func() { resetRefsCache(); resetQuotaStates() })

	log := &requestLog{}
	srv := httptest.NewServer(githubRefsHandler(log, 2))
	defer srv.Close()

	api := API{Base: srv.URL, GitHub: true, RawBase: srv.URL}
	e1, err := ListReleaseRefs(context.Background(), srv.Client(), api)
	if err != nil {
		t.Fatalf("取发布清单失败：%v", err)
	}
	first := log.all()
	// 标签 1 次 + 分支 1 次 + 每个标签补一次提交详情（2 个标签）= 4 次
	if first != 4 {
		t.Errorf("一遍发布清单应为 4 次接口调用（标签+分支+2 个标签补时间），实际 %d 次：%v", first, log.paths)
	}
	if len(e1) != 2 {
		t.Fatalf("应有 2 个标签：%+v", e1)
	}
	if e1[0].When == "" {
		t.Error("标签时间应被补齐（否则无法按时间排序、也算不出哪个是最新）")
	}
	if e1[0].Name != "v1.0.0" {
		t.Errorf("应按提交时间从新到旧：%+v", e1)
	}

	// 调用方会往条目上写 Latest/Current：先改一遍，再确认缓存没被污染。
	e1[0].Title, e1[0].Latest = "被调用方改过", false
	e2, err := ListReleaseRefs(context.Background(), srv.Client(), api)
	if err != nil {
		t.Fatalf("第二次取发布清单失败：%v", err)
	}
	if got := log.all(); got != first {
		t.Errorf("30 秒内第二次取同一份清单不该再联网：%d → %d 次：%v", first, got, log.paths)
	}
	if e2[0].Title == "被调用方改过" {
		t.Error("缓存与调用方共享了条目：一次写 Latest 会把缓存也改坏")
	}
}

// 配额**已知**用尽时，纯装饰性的"给标签补时间"要跳过：30 次调用打过去只会拿到 30 个 403。
//
// 关键请求（标签与分支列表本身）照发 —— 宁可拿到上游的 403，也不靠本地推算猜。
func TestEnrichTagDatesIsSkippedWhenQuotaIsKnownExhausted(t *testing.T) {
	resetRefsCache()
	resetQuotaStates()
	t.Cleanup(func() { resetRefsCache(); resetQuotaStates() })

	log := &requestLog{}
	srv := httptest.NewServer(githubRefsHandler(log, 2))
	defer srv.Close()

	// 模拟"上一轮刷新已经撞上 403"：配额 0，一小时后才重置。
	noteQuota(srv.URL, rateInfo{Remaining: 0, Limit: 60, HasQuota: true, Reset: time.Now().Add(time.Hour)})
	if !quotaExhaustedNow(srv.URL) {
		t.Fatal("用例前提：配额应已知用尽")
	}

	if _, err := ListReleaseRefs(context.Background(), srv.Client(), API{Base: srv.URL, GitHub: true, RawBase: srv.URL}); err != nil {
		t.Fatalf("取发布清单失败：%v", err)
	}
	if got := log.all(); got != 2 {
		t.Errorf("配额已知用尽时应只发标签+分支两次必需请求（跳过补充时间），实际 %d 次：%v", got, log.paths)
	}
}

// 配额状态只记"带信号的响应"，而且同一重置窗口内取更小的剩余值（并发响应会乱序回来）。
func TestNoteQuotaKeepsTightestValueWithinWindow(t *testing.T) {
	resetQuotaStates()
	t.Cleanup(resetQuotaStates)

	reset := time.Now().Add(time.Hour)
	noteQuota("https://api.github.com/x", rateInfo{Remaining: 5, Limit: 60, HasQuota: true, Reset: reset})
	// 乱序回来的一条"更旧、剩余更多"的响应不能把状态写回去
	noteQuota("https://api.github.com/x", rateInfo{Remaining: 9, Limit: 60, HasQuota: true, Reset: reset})
	if quotaExhaustedNow("https://api.github.com/x") {
		t.Fatal("还剩 5 次时不该判成已用尽")
	}
	noteQuota("https://api.github.com/x", rateInfo{Remaining: 0, Limit: 60, HasQuota: true, Reset: reset})
	if !quotaExhaustedNow("https://api.github.com/x") {
		t.Fatal("剩余 0 且重置时刻未到时应判成已用尽")
	}
	// 不带任何信号的成功响应（例如 raw 站点的 200）不该覆盖已知状态
	noteQuota("https://api.github.com/x", rateInfo{Remaining: unknownInt})
	if !quotaExhaustedNow("https://api.github.com/x") {
		t.Fatal("无信号的响应不该把已知的配额状态抹掉")
	}
	// 重置时刻已过 → 不再算"已用尽"（否则会把玩家钉死在等待里）
	noteQuota("https://api.github.com/x", rateInfo{Remaining: 0, Limit: 60, HasQuota: true, Reset: time.Now().Add(-time.Minute)})
	if quotaExhaustedNow("https://api.github.com/x") {
		t.Fatal("重置时刻已过就不该判成已用尽")
	}
}

// rateInfo 的**零值**必须是"什么都不知道"：否则 rateInfo{Status: 403} 这种字面量会被
// 当成"剩余 0 = 配额用尽"，把一次"被直接拒绝"错报成"配额用尽"（自测时确实踩到过）。
func TestZeroValueRateInfoIsNotQuotaExhausted(t *testing.T) {
	ri := rateInfo{Status: http.StatusForbidden}
	if ri.rateLimited() {
		t.Error("零值 rateInfo 不能判成限流")
	}
	if ri.quotaExhausted() {
		t.Error("零值 rateInfo 不能判成配额用尽")
	}
	err := describeHTTPFailure("https://api.github.com/x", ri)
	if !errors.Is(err, ErrUpstreamDenied) {
		t.Errorf("没有信号时应按「被直接拒绝」上报：%v", err)
	}
	if errors.Is(err, ErrRateLimited) {
		t.Errorf("没有信号时不能按「限流」上报：%v", err)
	}
	if strings.Contains(err.Error(), "剩余") {
		t.Errorf("没有任何配额信息时不该编出配额数字：%v", err)
	}
}
