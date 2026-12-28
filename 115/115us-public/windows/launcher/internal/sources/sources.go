// Package sources 收敛"这一次是从哪个源取的"这件事，并给出统一的日志与失败分类。
//
// 业主 2026-10-07 定稿：**每个用途只有一个源，没有备用源、没有自动回退**。
//
//	服务端（依赖清单 tools/manifest.json 与各预编译包、服务端源码跟随）：
//	    gitgud.io/fuckworld/115 @ main
//	启动器自更新（version.json + 启动器 exe）：
//	    gitgud.io/yh9/115us-dfolauncher @ master
//
// 所以本包过去那套"主源失败 → 自动回退备用源"的引擎（FallbackOf / Run / Race /
// LogFallback / BothFailedError 与 Source.Fallback 标记）已**整体删除**：主源失败就如实报错，
// 由调用方展示与重试，绝不静默换源。保留下来的是三个仍然有用的小工具：
//
//   - Resolve：把"设置里的源 + 缺省值"规范成一个可用的 Endpoint；
//   - Label / LogUsed：日志里印人读的源名（"fuckworld/115"）而不是整条 URL；
//   - Classify / Issue：把失败分成"HTTP / 限流 / 被拒绝 / 网络 / 解析 / 校验 / 内容"，
//     好让报错说清原因（分类只用于说清原因，不再用于决定要不要换源）。
package sources

import (
	"context"
	"errors"
	"fmt"
	"net"
	"net/url"
	"strings"

	"dfolauncher/internal/logbus"
)

// ErrPackageAbsent 表示"这个源是好的，只是清单里没有我们要的包"——**内容性**结论。
//
// 它是"发布仓库的清单太旧、还没有 server-bin"这类现场的唯一判据（toolchain 的
// ErrPackageNotInManifest 用 %w 包着它，两处的 errors.Is 都能命中）。没有备用源之后它不再
// 触发任何回退，只是让报错能点明"是清单缺包，不是网络坏了"。
var ErrPackageAbsent = errors.New("清单里没有所需的包")

// Endpoint 是一个更新源（仓库地址 + 分支）。
type Endpoint struct {
	Repo   string
	Branch string
}

// Source 是"这次实际由谁提供"的答案。
type Source struct {
	Repo   string // 仓库地址
	Branch string
	// Label 是人读的源名（例如 fuckworld/115）；日志与报错都用它。
	Label string
}

// Label 从仓库地址推导源名（host 之后的 <用户>/<仓库> 两段）。
//
// 为什么日志里不用整条 URL：只印 URL 一眼看不出是哪个仓库；印 "fuckworld/115" 才一眼看得出。
// 路径不足两段（例如单测里的 httptest 替身 http://127.0.0.1:port）时用"主机 + 端口"当名字，
// 非 http(s) 或解析失败时原样返回（日志里至少还能看到地址），空串返回"—"。
func Label(endpoint string) string {
	s := strings.TrimSpace(endpoint)
	if s == "" {
		return "—"
	}
	u, err := url.Parse(s)
	if err != nil || u.Host == "" {
		return s
	}
	segs := strings.Split(strings.Trim(u.Path, "/"), "/")
	if len(segs) < 2 || segs[0] == "" || segs[1] == "" {
		return u.Host
	}
	return segs[0] + "/" + segs[1]
}

// Resolve 解析源配置，返回**唯一**的可用源。
//
// 主源为空或**连 http(s) 地址都不像**时回落到缺省源（defaultPrimary/defaultBranch）——
// 这与既有语义一致：config 的读取方对坏地址一律"忽略并回退缺省"，从不报错。
// 注意判据刻意宽松（只要求 scheme+host）：以前这条路上**根本不校验**，若这里要求
// "host/<用户>/<仓库> 两段路径"，等于凭空收紧，会把本来能用的自建源（含单测里的
// httptest 替身 http://127.0.0.1:port）判死，那是行为回退。
func Resolve(primary, primaryBranch, defaultPrimary, defaultBranch string) Endpoint {
	if !ValidRepoEndpoint(primary) {
		primary, primaryBranch = defaultPrimary, defaultBranch
	}
	p := Endpoint{Repo: strings.TrimRight(strings.TrimSpace(primary), "/"), Branch: strings.TrimSpace(primaryBranch)}
	if p.Branch == "" {
		p.Branch = strings.TrimSpace(defaultBranch)
	}
	return p
}

// AsSource 给一个 Endpoint 配上人读的源名（日志与报错里印 "fuckworld/115" 而不是整条 URL）。
func AsSource(e Endpoint) Source {
	return Source{Repo: e.Repo, Branch: e.Branch, Label: Label(e.Repo)}
}

// ValidRepoEndpoint 校验更新源地址形态：必须是 http(s)://<主机>[，可带仓库路径]。
//
// 判据刻意宽松（scheme + host 即可）：真正"这是不是一个能取东西的仓库"由第一次请求的
// 结果说话 —— 404 / 超时 / 解析失败都会由调用方**如实报错**（没有备用源可换）。
func ValidRepoEndpoint(ep string) bool {
	u, err := url.Parse(strings.TrimSpace(ep))
	if err != nil || u.Host == "" {
		return false
	}
	return u.Scheme == "http" || u.Scheme == "https"
}

// 失败类别（只用于说清原因）。
const (
	// KindHTTP 是 HTTP 非 200（清单缺失的 404 就落在这里）。
	KindHTTP = "HTTP"
	// KindRateLimit 是**限流/配额**：上游回了 403（带配额或 Retry-After 信号）或 429。
	//
	// 为什么单独一类：它与"这个源坏了"完全不同 —— 源是好的，只是这段时间不给未登录的
	// 调用方用；玩家据此知道"稍后重试"才是对策。
	KindRateLimit = "限流"
	// KindBlocked 是**被直接拒绝**：403/451 且响应里没有任何限流信号（WAF/防盗链/需要登录）。
	//
	// 与 KindRateLimit 的区别就是"重试有没有用"：这一类的重试永远不会有不同结果。
	KindBlocked = "被拒绝"
	// KindNetwork 是网络错误（含超时与连接失败）。
	KindNetwork = "网络"
	// KindDecode 是清单解析失败（拿到了响应，但内容不是我们认识的东西）。
	KindDecode = "解析"
	// KindChecksum 是 sha256/大小校验失败（下到了东西但与清单不符）。
	KindChecksum = "校验"
	// KindUnreachable 是源本身不可用（地址非法），只在日志里用。
	KindUnreachable = "不可用"
	// KindContent 是**内容性**结论：这个源是好的，只是它的清单里没有我们要的包。
	KindContent = "内容"
)

// Issue 是一次取源失败的记录（源 + 类别 + 原因）。
type Issue struct {
	Source Source
	Kind   string
	Err    error
}

// NewIssue 构造一条失败记录（err 为 nil 时按"未知失败"处理，绝不返回空原因）。
func NewIssue(s Source, kind string, err error) Issue {
	if strings.TrimSpace(kind) == "" {
		kind = KindUnreachable
	}
	if err == nil {
		err = errors.New("未知失败")
	}
	return Issue{Source: s, Kind: kind, Err: err}
}

// Error 是单条失败的可读形态（不含源名）。
func (i Issue) Error() string {
	return fmt.Sprintf("%s失败：%v", i.Kind, i.Err)
}

// Describe 是"这个源怎么失败的"完整一句话。
func (i Issue) Describe() string {
	return fmt.Sprintf("%s（%s）%s", i.Source.Label, i.Source.Repo, i.Error())
}

// SourceError 把一次取源失败包成**可执行**的报错：说清是哪个源、怎么失败的，并指路
// "怎么改设置里的源"或"怎么手动放文件"。
//
// 没有备用源之后这就是唯一的失败出口（以前两个源的失败会被 BothFailedError 合并）；
// 限流与被拒绝两类各自给一句"重试有没有用"的说明，别的类别给通用的三条。
func SourceError(what string, issue Issue) error {
	action := "① 检查网络后重试；② 或在设置文件 launcher.settings.json 里改 %s 段的 endpoint/branch" +
		"（形如 https://主机/用户/仓库）；③ 或手动放置文件（见下方路径提示）。"
	switch {
	case issue.Kind == KindRateLimit:
		action = "① 等到报错里给出的重置时刻再操作（这期间重试结果一样）；" +
			"② 或换一个**另一个站点**的源（同址的镜像共用同一份配额，换过去没用）；" +
			"③ 不改源就只能等，重试不会更快。"
	case issue.Kind == KindBlocked:
		action = "① 确认代理/安全软件放行该站点；② 或在设置文件 launcher.settings.json 的 %s 段改 endpoint；" +
			"③ 重试不会有不同结果，别反复点。"
	}
	return fmt.Errorf("取不到%s：%s\n  处理："+action, what, issue.Describe(), settingsSection(what))
}

// LogUsed 写"这次是从哪个源取到的"（成功时调用）。
//
// 文案：发布源：<取的是什么>由 <源名>（<URL>）提供。
func LogUsed(log *logbus.Bus, what string, used Source) {
	if log == nil {
		return
	}
	log.Info("发布源：%s由 %s（%s）提供", what, used.Label, used.Repo)
}

// settingsSection 按"取的是什么"给出对应的设置段名（报错里指路用）。
//
// 服务端侧的东西（tools/manifest.json 与各预编译包、服务端源码）读 `update` 段；
// 启动器自更新那几件（version.json 与启动器自身 exe）读 `selfupdate` 段。
// **两端是两个不同的源**，报错必须把玩家指到正确的那一段。
func settingsSection(what string) string {
	switch {
	case strings.Contains(what, "启动器更新"),
		strings.Contains(what, "version.json"):
		return "selfupdate"
	default:
		return "update"
	}
}

// Classify 判断一个失败属于哪一类。
//
// 分类只用于**说清失败原因**（日志与报错里印"HTTP 404 / 校验 / 内容"），不决定任何行为
// （没有备用源可换）：判据刻意保守，拿不准的一律按"网络"处理。
func Classify(err error) string {
	if err == nil {
		return ""
	}
	if errors.Is(err, ErrPackageAbsent) {
		return KindContent
	}
	if errors.Is(err, context.DeadlineExceeded) || errors.Is(err, context.Canceled) {
		return KindNetwork
	}
	var ne net.Error
	if errors.As(err, &ne) {
		return KindNetwork
	}
	msg := err.Error()
	switch {
	case strings.Contains(msg, "HTTP"),
		strings.Contains(msg, "404"),
		strings.Contains(msg, "状态码"):
		return KindHTTP
	case strings.Contains(msg, "校验失败"),
		strings.Contains(msg, "大小不符"),
		strings.Contains(msg, "哈希"):
		return KindChecksum
	case strings.Contains(msg, "格式错误"),
		strings.Contains(msg, "解析"),
		strings.Contains(msg, "缺少 version"),
		strings.Contains(msg, "清单为空"):
		return KindDecode
	case strings.Contains(msg, "无法连接"),
		strings.Contains(msg, "下载失败"),
		strings.Contains(msg, "下载中断"),
		strings.Contains(msg, "超时"),
		strings.Contains(msg, "网络"),
		strings.Contains(msg, "connection"):
		return KindNetwork
	}
	return KindNetwork
}
