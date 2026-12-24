package update

import (
	"context"
	"errors"
	"fmt"
	"io"
	"net/http"
	"net/url"
	"strconv"
	"strings"
	"sync"
	"time"
)

// 本文件回答业主 2026-10-05 的现场问题：「下拉更新报 403，是不是 GitHub 并发太多被限流？」
//
// HTTP 403 至少有四种互不相干的来源，而**下一步该做什么完全不同**（等一小时 / 等几秒 /
// 换源 / 上报缺陷），所以必须按响应里的信号把它们分开，而不是统一报一句裸的 "HTTP 403"：
//
//	① 未登录接口配额用尽（GitHub：60 次/小时/IP）
//	   403 + X-RateLimit-Remaining: 0 + X-RateLimit-Reset
//	   → 等到重置时刻；同址的镜像源换过去也没用（配额按站点+IP 算）。
//	② 二级/突发限流（GitHub 的 secondary rate limit；GitLab 的未登录 API 节流）
//	   403/429 + Retry-After（GitLab 另带 RateLimit-* 系列头）
//	   → 按 Retry-After 退避；下载路径可以自动重试。
//	③ 请求被直接拒绝（WAF/防盗链/需要登录/代理拦截）
//	   403/451，**一个限流信号都没有**
//	   → 重试没有意义，如实报错并指路换源；绝不重试（把"被拦"打成"被封"更糟）。
//	④ 缺 User-Agent（GitHub administrative rules 的 403，响应体点名 "User-Agent header"）
//	   → 这是启动器自身的缺陷，要能被一眼认出来。2026-10-05 本机实测：不带 UA 的
//	     api.github.com 请求正是 403 + 这句原文；现在的请求由 nethealth.WrapTransport
//	     统一补上产品 UA（Go 的缺省值 "Go-http-client/1.1" 不会被这个 403 拦下，
//	     但换成产品标识才认得出是我们）。
//
// 另一件现场事实（同样 2026-10-05 本机实测）：默认源 github.com/suiyuxuan64-ship-it/115
// 已改名成 KinkOwO/115，api.github.com 对旧路径回 **301 → /repositories/<id>**。Go 会自动
// 跟随，功能不受影响，但**重定向那一跳也算一次配额**（实测 remaining 按跳数递减）：
// 每逻辑调用 2 次配额，一次默认刷新的 4 次逻辑调用 = 8 次配额。见 releaseRefsTTL 的注释。

// 失败哨兵：调用方（sources 的类别、测试）据此判断"这次是限流还是被拦"，
// 不再依赖错误文案里的字眼。
var (
	// ErrRateLimited 表示上游限流或配额用尽（403 带信号 / 429 / 503）。
	ErrRateLimited = errors.New("上游限流或配额已用尽")
	// ErrUpstreamDenied 表示上游直接拒绝了请求（403/451，且没有任何限流信号）——
	// 重试没有意义，必须如实失败。
	ErrUpstreamDenied = errors.New("上游直接拒绝了该请求（不是限流）")
)

// rateInfo 是一次响应里读到的限流/配额信号（响应没给的字段保持零值 / -1）。
type rateInfo struct {
	Status     int
	RetryAfter time.Duration // Retry-After（秒数或 HTTP 日期）
	Remaining  int           // 剩余配额；只有在 HasQuota 为真时才有意义
	Limit      int           // 配额上限；-1 表示响应里没给
	// HasQuota 表示响应里**确实**给了剩余配额。
	//
	// 为什么单独一个布尔而不是"用 -1 表示未知"：rateInfo 的零值必须是"什么都不知道"，
	// 否则 rateInfo{Status: 403} 这种字面量会被当成"剩余 0 = 配额用尽"，
	// 把一次"被拒绝"错报成"配额用尽"（2026-10-05 自测时踩到过）。
	HasQuota bool
	Reset    time.Time // 配额重置时刻（可能是 Unix 时间戳或 HTTP 日期）
	Body     string    // 截断后的响应体（用于识别上游的固定文案与 GitHub 的二级限流）
}

const (
	unknownInt = -1
	// rateInfoBodyLimit 是错误文案里保留的响应体长度（只为识别文案，不做展示）。
	rateInfoBodyLimit = 256
)

// rateLimitBodyKeys 是"上游自己承认在限流"的正文关键字（小写比较）。
//
// GitHub 的二级限流正文是 "You have exceeded a secondary rate limit"；配额用尽正文是
// "API rate limit exceeded for <IP>"。两个都不带 X-RateLimit-Remaining: 0 之外的信息，
// 所以正文是必要的第二判据。
var rateLimitBodyKeys = []string{
	"rate limit", "ratelimit", "secondary rate", "too many requests", "abuse", "slow down",
	"retry later", "throttle",
}

// userAgentBodyKey 是"上游因为缺 User-Agent 拒绝"的正文关键字（GitHub 固定文案）。
const userAgentBodyKey = "user-agent header"

// readRateInfo 从一次响应里读出限流信号。
//
// 同时认两套头（2026-10-05 实测）：
//
//	GitHub：X-RateLimit-Limit / X-RateLimit-Remaining / X-RateLimit-Reset（Unix 秒）
//	GitLab（含 gitgud.io）：RateLimit-Limit / RateLimit-Remaining / RateLimit-Reset
//	                       （实测 gitgud.io 回 `ratelimit-remaining: 899`，
//	                        header 名大小写不敏感，值也是 Unix 秒）
//
// Retry-After 两种形态都认（秒数与 HTTP 日期）：GitHub 的二级限流与 GitLab 的节流都
// 可能用日期形态。
func readRateInfo(resp *http.Response, body []byte) rateInfo {
	ri := rateInfo{Status: resp.StatusCode, Remaining: unknownInt, Limit: unknownInt}
	if resp == nil {
		return ri
	}
	h := resp.Header
	ri.RetryAfter = retryAfterOf(resp)
	ri.Remaining = headerInt(h, "X-RateLimit-Remaining", "RateLimit-Remaining")
	ri.HasQuota = ri.Remaining != unknownInt
	ri.Limit = headerInt(h, "X-RateLimit-Limit", "RateLimit-Limit")
	ri.Reset = headerTime(h, "X-RateLimit-Reset", "RateLimit-Reset", "RateLimit-ResetTime")
	if len(body) > 0 {
		snippet := body
		if len(snippet) > rateInfoBodyLimit {
			snippet = snippet[:rateInfoBodyLimit]
		}
		ri.Body = strings.Join(strings.Fields(string(snippet)), " ")
	}
	return ri
}

// headerInt 按顺序取第一个能解析成整数的头；都没有时返回 unknownInt。
func headerInt(h http.Header, names ...string) int {
	for _, n := range names {
		v := strings.TrimSpace(h.Get(n))
		if v == "" {
			continue
		}
		if n, err := strconv.Atoi(v); err == nil {
			return n
		}
	}
	return unknownInt
}

// headerTime 按顺序取第一个能解析成时刻的头。
//
// 值的两种形态都要认：Unix 秒（GitHub 与 GitLab 实测都是它）与 HTTP 日期。
// 旧的 GitLab 文档里有把 RateLimit-Reset 说成"剩余秒数"的版本，所以小数值按
// "从现在起 N 秒"解释 —— 两种形态都能落到一个未来时刻上。
func headerTime(h http.Header, names ...string) time.Time {
	for _, n := range names {
		v := strings.TrimSpace(h.Get(n))
		if v == "" {
			continue
		}
		if secs, err := strconv.ParseInt(v, 10, 64); err == nil {
			if secs <= 0 {
				continue
			}
			if secs < 1_000_000_000 { // 小数值：按"从现在起 N 秒"解释
				return time.Now().Add(time.Duration(secs) * time.Second)
			}
			return time.Unix(secs, 0)
		}
		if t, err := http.ParseTime(v); err == nil {
			return t
		}
	}
	return time.Time{}
}

// throttleStatus 报告这个状态码是不是"限流/拒绝"这一类（需要看信号才能定性）。
func (ri rateInfo) throttleStatus() bool {
	switch ri.Status {
	case http.StatusForbidden, http.StatusTooManyRequests, http.StatusUnavailableForLegalReasons:
		return true
	}
	return false
}

// rateLimited 判断这次响应是不是限流（而不是"被直接拒绝"）。
func (ri rateInfo) rateLimited() bool {
	if !ri.throttleStatus() {
		return false
	}
	if ri.Status == http.StatusTooManyRequests {
		return true // 429 本身就是"请求太多"，不需要别的信号
	}
	if ri.HasQuota && ri.Remaining == 0 { // 配额明确用尽
		return true
	}
	if ri.HasQuota && ri.Remaining > 0 && ri.Limit > 0 && ri.Remaining <= 1 && ri.Reset.After(time.Now()) {
		// 只剩最后一次：上游马上就会回 403，预先按"配额用尽"处理，文案更准确
		return true
	}
	if ri.RetryAfter > 0 { // 上游点名要我们等
		return true
	}
	lb := strings.ToLower(ri.Body)
	for _, k := range rateLimitBodyKeys {
		if strings.Contains(lb, k) {
			return true
		}
	}
	return false
}

// uaRequired 报告上游是不是因为"请求没带 User-Agent"而拒绝（GitHub 的固定文案）。
func (ri rateInfo) uaRequired() bool {
	return strings.Contains(strings.ToLower(ri.Body), userAgentBodyKey)
}

// waitHint 返回"建议等多久"：优先 Retry-After（上游点名要我们等的时间），
// 其次到配额重置时刻；都没有时返回 0。
//
// 为什么不取两者里更晚的那个：X-RateLimit-Reset 描述的是**主配额窗口**，
// 而 Retry-After 描述的是这一次被限流要等多久（二级限流尤其如此）——
// 两者同时出现时，按 Retry-After 走才是上游真正要的。
func (ri rateInfo) waitHint() time.Duration {
	if ri.RetryAfter > 0 {
		return ri.RetryAfter
	}
	if !ri.Reset.IsZero() {
		if d := time.Until(ri.Reset); d > 0 {
			return d
		}
	}
	return 0
}

// quotaExhausted 报告"已知这份配额已经用尽、且重置时刻还没到"。
//
// 只用于**装饰性**请求的取舍（例如 GitHub 标签列表的时间补齐：那纯粹为了排序好看），
// 关键请求一律照发 —— 宁可拿到上游的 403，也不靠本地推算去猜"打不通"。
func (ri rateInfo) quotaExhausted() bool {
	if !ri.HasQuota || ri.Remaining != 0 {
		return false
	}
	if ri.Reset.IsZero() {
		return false
	}
	return ri.Reset.After(time.Now())
}

// humanDuration 把时长写成"多久之后"（文案用；只为让玩家一眼能对表）。
func humanDuration(d time.Duration) string {
	if d < 0 {
		d = 0
	}
	switch {
	case d < time.Minute:
		return fmt.Sprintf("约 %d 秒", int(d.Seconds()+0.5))
	case d < time.Hour:
		return fmt.Sprintf("约 %d 分钟", int(d.Minutes()+0.5))
	default:
		return fmt.Sprintf("约 %d 小时 %d 分钟", int(d.Hours()), int(d.Minutes())%60)
	}
}

// quotaText 是"配额还剩多少 / 什么时候重置"的一句话。
func (ri rateInfo) quotaText() string {
	parts := []string{}
	if ri.HasQuota {
		if ri.Limit != unknownInt && ri.Limit > 0 {
			parts = append(parts, fmt.Sprintf("剩余 %d/%d", ri.Remaining, ri.Limit))
		} else {
			parts = append(parts, fmt.Sprintf("剩余 %d", ri.Remaining))
		}
	}
	if !ri.Reset.IsZero() {
		parts = append(parts, fmt.Sprintf("将在 %s 重置（%s后）",
			ri.Reset.Local().Format("2006-01-02 15:04"), humanDuration(time.Until(ri.Reset))))
	}
	if len(parts) == 0 {
		return ""
	}
	return strings.Join(parts, "，")
}

// describeHTTPFailure 把一次非 200 响应翻译成**可执行的人话**（含下一步该做什么）。
//
// 文案口径（业主 2026-10-05：不许裸状态码）：
//   - 先说清这次是"限流"还是"被拒绝"还是"源自己出错"，三者对玩家的含义完全不同；
//   - 再给出能立刻做的事，而不是"检查网络后重试"这种放之四海的空话；
//   - 最后括注地址与状态码，供维护者定位。
//
// 注意：这里的文案会被界面原样显示，而界面的 humanUpdateError 会按关键字（404/分支/网络…）
// 再包一层提示。所以这里的用词刻意避开那些关键字，免得玩家看到的正文被替换成别的建议。
func describeHTTPFailure(u string, ri rateInfo) error {
	addr := fmt.Sprintf("\n  地址：%s", u)
	switch {
	case ri.uaRequired():
		return fmt.Errorf("%w：上游因为请求缺少客户端标识（User-Agent）而拒绝（HTTP %d）。"+
			"这是启动器自身的缺陷，请把这一行原样上报给维护者，不要反复重试。%s",
			ErrUpstreamDenied, ri.Status, addr)
	case ri.rateLimited():
		quota := ri.quotaText()
		if quota == "" {
			quota = fmt.Sprintf("HTTP %d", ri.Status)
		}
		wait := ri.waitHint()
		when := "上游要求的等待时间之后"
		if wait > 0 {
			when = fmt.Sprintf("%s后（%s）", humanDuration(wait),
				time.Now().Add(wait).Local().Format("15:04"))
		}
		return fmt.Errorf("%w：HTTP %d（%s）。\n"+
			"  处理：① 等到 %s 再操作 —— 未登录的接口配额按 IP 每小时重置，这期间重试结果一样；"+
			"② 想马上继续，就在设置页把「更新源」换成另一个站点的源（GitLab 官方源 / 自建镜像）："+
			"配额按站点+IP 算，同址的镜像换过去也没用；"+
			"③ 更新只要不点「检查更新」就不会消耗这份配额，启动器的提交订阅与文件下载本来就不走接口。%s",
			ErrRateLimited, ri.Status, quota, when, addr)
	case ri.throttleStatus():
		return fmt.Errorf("%w：HTTP %d，响应里没有任何配额/限流信息。\n"+
			"  处理：① 换一个更新源是最快的办法（设置页「更新源」）；"+
			"② 若开着代理或安全软件，确认它放行该站点；"+
			"③ 启动器不会对这类拒绝重试，反复点击不会有不同结果。%s",
			ErrUpstreamDenied, ri.Status, addr)
	case ri.Status == http.StatusServiceUnavailable:
		return fmt.Errorf("取上游数据失败：HTTP %d（该源暂时不可用，不是本地问题）。\n"+
			"  处理：稍后重试；一直如此就在设置页换一个更新源。%s", ri.Status, addr)
	default:
		return fmt.Errorf("取上游数据失败：HTTP %d。\n"+
			"  处理：稍后重试；一直如此就在设置页换一个更新源。%s", ri.Status, addr)
	}
}

// ---- 并发上限：同一站点同时最多几个在途请求 ----

// apiMaxInFlight 是"同一站点同时最多几个在途的接口请求"。
//
// 为什么必须有：业主怀疑的"并发太多被限流"在 GitHub 的二级限流口径里是成立的 ——
// 官方明确要求"串行发请求、不要并发"。启动器在这方面原来至少有三处并发源：
// GitLab 的清单分页（8 路，treePageWorkers）、GitHub 的标签时间补齐（4 路）、
// 文件下载（4 路，走 raw 不算接口配额但同样打在同一个站点上）。
//
// 取 4：既明显低于 GitLab 分页原来的 8 路，也不至于把清单抓取拖垮（分页结果有缓存，
// 一次更新只真拉一遍）；同时把"最坏情况"变成一个可以写进测试的确定值。
var apiMaxInFlight = 4

var apiGates = struct {
	sync.Mutex
	m map[string]chan struct{}
}{m: map[string]chan struct{}{}}

// hostOf 取 URL 的站点（解析失败时用整条 URL 当键，退化成"每个地址一个闸门"）。
func hostOf(u string) string {
	parsed, err := url.Parse(u)
	if err != nil || parsed.Host == "" {
		return u
	}
	return strings.ToLower(parsed.Host)
}

// apiGateFor 返回某站点的闸门（按需创建，容量 apiMaxInFlight）。
func apiGateFor(u string) chan struct{} {
	host := hostOf(u)
	apiGates.Lock()
	defer apiGates.Unlock()
	g, ok := apiGates.m[host]
	if !ok {
		g = make(chan struct{}, apiMaxInFlight)
		apiGates.m[host] = g
	}
	return g
}

// apiAcquire 取一个在途名额；ctx 取消时立刻返回错误（不排队等到超时）。
func apiAcquire(ctx context.Context, u string) (func(), error) {
	g := apiGateFor(u)
	select {
	case g <- struct{}{}:
		return func() { <-g }, nil
	case <-ctx.Done():
		return nil, ctx.Err()
	}
}

// ---- 已知配额状态：用于跳过纯装饰性的请求 ----

// quotaStates 记录每个站点"最近一次读到的配额状态"。
//
// 只用来省掉**装饰性**请求（GitHub 标签列表的时间补齐）；关键请求一律照发，
// 免得本地推算出错时把一次本该成功的更新判死。
var quotaStates = struct {
	sync.Mutex
	m map[string]rateInfo
}{m: map[string]rateInfo{}}

// noteQuota 记录一次响应里的配额状态（只记带信号的响应，免得把 404 之类当成"配额没了"）。
func noteQuota(u string, ri rateInfo) {
	if !ri.HasQuota && ri.Reset.IsZero() {
		return
	}
	host := hostOf(u)
	quotaStates.Lock()
	defer quotaStates.Unlock()
	prev, ok := quotaStates.m[host]
	// 同一次重置窗口里取"更少"的那个：并发请求的响应可能乱序回来，用旧值覆盖新值会误判。
	if ok && prev.Reset.Equal(ri.Reset) && prev.HasQuota && ri.HasQuota && prev.Remaining < ri.Remaining {
		return
	}
	quotaStates.m[host] = ri
}

// quotaExhaustedNow 报告"这个站点已知配额已尽且还没重置"。
func quotaExhaustedNow(u string) bool {
	host := hostOf(u)
	quotaStates.Lock()
	ri, ok := quotaStates.m[host]
	quotaStates.Unlock()
	if !ok {
		return false
	}
	return ri.quotaExhausted()
}

// resetQuotaStates 只给测试用：清掉进程内的配额记忆。
func resetQuotaStates() {
	quotaStates.Lock()
	quotaStates.m = map[string]rateInfo{}
	quotaStates.Unlock()
}

// readBodySnippet 读一小段响应体（错误分类用；读失败就当没有正文）。
func readBodySnippet(body io.Reader) []byte {
	if body == nil {
		return nil
	}
	data, err := io.ReadAll(io.LimitReader(body, 4096))
	if err != nil {
		return nil
	}
	return data
}
