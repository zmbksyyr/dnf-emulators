// Package nethealth 提供启动器统一的 HTTP 客户端：连接、TLS 握手、响应头各阶段都有
// 超时，避免请求在 TCP 层挂住后无限等待；代理沿用系统环境变量。
//
// 历史上这个包还负责「更新通道探活」——启动时用一次 10 秒探测把"连不上"提前变成结论，
// 并据此静默关闭「服务端更新」「启动器更新」两个入口。2026-10-03 玩家反馈这套自设的
// 超时判定得不偿失：网络正常但稍慢时，启动阶段先白等最多 10 秒，还可能被误判成"连不上"
// 而把更新入口置灰。
//
// 现在不做任何预判：更新相关的网络请求各自按下面的客户端配置超时，成功失败由请求本身
// 说话（超时、域名解析失败、无法连接等错误原样上报给玩家）。
package nethealth

import (
	"net"
	"net/http"
	"strings"
	"sync/atomic"
	"time"
)

// 产品标识（User-Agent）。为什么必须显式给一个、而不是用 Go 的缺省值：
//
//   - GitHub 的接口**要求**请求带 User-Agent，缺了会回 403「Request forbidden by
//     administrative rules. Please make sure your request has a User-Agent header」
//     （2026-10-05 本机实测原文）。Go 的 net/http 会自动补 "Go-http-client/1.1"，所以
//     启动器**没有**踩到这个 403；但那份缺省值认不出是谁在打接口 —— 上游按 IP 限流、
//     封禁或排查滥用时，只能看到一个匿名的 Go 客户端。带上产品名与版本号，出问题时
//     对方（以及我们自己的日志）能一眼看出这是启动器。
//   - 刻意**不伪装浏览器**：伪装 UA 违反上游条款，也无法解释流量来自谁。
const (
	productName = "DFO115US-Launcher"
	// productURL 指向上游源码仓库（2026-10-05 改名：suiyuxuan64-ship-it/115 → KinkOwO/115，
	// 同一个仓库）。这里必须是**新**地址：它是发给上游看的产品标识，指旧地址等于把一个
	// 会 301 的链接印在每个请求上（旧地址那一跳在 api.github.com 上还另算一次配额）。
	productURL = "https://github.com/KinkOwO/115"
)

// appVersion 由启动器在进程启动时写入一次（cmd/launcher/main.go）。
var appVersion atomic.Value // string

// SetAppVersion 设置产品版本号（空串忽略）。
func SetAppVersion(v string) {
	if v = strings.TrimSpace(v); v != "" {
		appVersion.Store(v)
	}
}

// UserAgent 返回统一的产品标识：`DFO115US-Launcher/<版本> (+<仓库地址>)`。
//
// 未设置版本（例如单测、`--help` 之类不经过启动流程的场景）时用 "dev"，
// 保证这一行**永远非空**：空 User-Agent 就是 GitHub 那个 403。
func UserAgent() string {
	v, _ := appVersion.Load().(string)
	if v == "" {
		v = "dev"
	}
	return productName + "/" + v + " (+" + productURL + ")"
}

// userAgentTransport 给每个出站请求补上 User-Agent（调用方自己设了就不覆盖）。
type userAgentTransport struct{ base http.RoundTripper }

func (t userAgentTransport) RoundTrip(req *http.Request) (*http.Response, error) {
	if req.Header.Get("User-Agent") == "" {
		// 克隆：不改调用方手里那个 request（同一个 request 可能被代理兜底重试复用）。
		clone := req.Clone(req.Context())
		clone.Header.Set("User-Agent", UserAgent())
		req = clone
	}
	return t.base.RoundTrip(req)
}

// WrapTransport 给任意传输层套上统一的产品标识。
//
// 更新链路上**每一个** HTTP 请求都必须经过这里：JSON 接口（fetchJSON）、文件清单分页
// （fetchTreePage）、提交订阅（latestCommitAtom）、raw 下载（downloadOnce）、系统代理兜底
// （proxyFallbackDo）与包外调用方（selfupdate / toolchain / sourcecheck 用的 nethealth.Client）。
func WrapTransport(base http.RoundTripper) http.RoundTripper {
	if base == nil {
		base = Transport()
	}
	if _, ok := base.(userAgentTransport); ok {
		return base
	}
	return userAgentTransport{base: base}
}

// 传输层各阶段超时。Git 卡顿时最典型的形态是"连接建立后一直不回响应头"，
// 只有 http.Client.Timeout 兜底的话要等满整个请求上限，所以逐段设限。
const (
	dialTimeout       = 10 * time.Second
	tlsTimeout        = 10 * time.Second
	headerTimeout     = 15 * time.Second
	expectContTimeout = time.Second
	keepAliveInterval = 30 * time.Second

	// 连接池：一次更新要打几十到几百个请求（清单分页 + 每个变更文件一个 raw 请求），
	// 而**每次新建连接的代价实测约 0.36 秒**（TCP 0.18s + TLS 0.18s，gitgud.io 海外直连）。
	// Go 默认 MaxIdleConnsPerHost=2：并发 4~8 时大部分连接用完即关，下一轮又要重新握手，
	// 白付这笔钱。这里按"并发上限 + 余量"放大，让 keep-alive 真正生效。
	//
	// IdleConnTimeout 取默认值（90s）：一次更新里请求是连续发的，不会等到空闲超时。
	maxIdleConns        = 32
	maxIdleConnsPerHost = 16
)

// Transport 返回统一配置的传输层：各阶段都有超时、连接可复用，代理沿用系统环境变量。
func Transport() *http.Transport {
	return &http.Transport{
		Proxy: http.ProxyFromEnvironment,
		DialContext: (&net.Dialer{
			Timeout:   dialTimeout,
			KeepAlive: keepAliveInterval,
		}).DialContext,
		TLSHandshakeTimeout:   tlsTimeout,
		ResponseHeaderTimeout: headerTimeout,
		ExpectContinueTimeout: expectContTimeout,
		ForceAttemptHTTP2:     true,
		MaxIdleConns:          maxIdleConns,
		MaxIdleConnsPerHost:   maxIdleConnsPerHost,
	}
}

// Client 返回带统一传输层的 HTTP 客户端。
//
// total 是整个请求（含读 body）的上限，0 表示不限 —— 大文件下载需要长上限，
// 但连接/握手/响应头仍由 Transport 的分阶段超时保护，不会因为 TCP 层挂住而无限等待。
//
// 传输层统一经 WrapTransport：产品标识（User-Agent）在这一层补齐，调用方无需各自记得设。
func Client(total time.Duration) *http.Client {
	return &http.Client{Timeout: total, Transport: WrapTransport(Transport())}
}
