package update

import (
	"context"
	"errors"
	"net/http"
	"net/url"
	"strings"
	"sync"
	"time"

	"dfolauncher/internal/nethealth"

	"golang.org/x/sys/windows/registry"
)

// 系统代理兜底：更新源（尤其 GitHub 镜像这类海外源）在国内网络下可能直连不通。
// Go 的 http.DefaultTransport 只认环境变量代理（HTTP_PROXY / HTTPS_PROXY），
// 而用户通过 Windows「设置 → 网络 → 代理」开启的系统代理不会写入环境变量 ——
// 于是直连失败时默认 Transport 也不会走系统代理。这里在直连失败后读取
// Windows 系统代理（Internet Settings 注册表）重试一次，能通就继续，不能通则
// 如实报错，行为与原逻辑一致。

// errNoSystemProxy 表示系统代理未启用或不可用（此时不应再尝试代理）。
var errNoSystemProxy = errors.New("系统代理未启用")

// ErrNoSystemProxy 是 errNoSystemProxy 的导出别名：本包之外（自更新、工具链等）在
// 直连失败后做代理兜底时，用它区分"没有系统代理可用"（保持原错误上报）与"代理也失败"。
var ErrNoSystemProxy = errNoSystemProxy

// sysProxyOnce 保证注册表只读一次（代理配置极少变化，无需反复查注册表）。
var (
	sysProxyOnce  sync.Once
	sysProxyMap   map[string]string // 按协议（http/https/socks）→ host:port
	sysProxyPlain string            // 无协议前缀的单一代理 host:port
)

// loadSystemProxy 读取 Windows 系统代理设置（成功且启用时填充缓存）。
func loadSystemProxy() {
	k, err := registry.OpenKey(registry.CURRENT_USER,
		`Software\Microsoft\Windows\CurrentVersion\Internet Settings`, registry.QUERY_VALUE)
	if err != nil {
		return
	}
	defer k.Close()
	enable, _, err := k.GetIntegerValue("ProxyEnable")
	if err != nil || enable == 0 {
		return
	}
	server, _, err := k.GetStringValue("ProxyServer")
	if err != nil || strings.TrimSpace(server) == "" {
		return
	}
	server = strings.TrimSpace(server)
	// ProxyServer 的两种形态：
	//   1) "host:port"                                  —— 全协议同一个代理
	//   2) "http=host:p;https=host:p;socks=host:p"      —— 按协议分别配置
	if !strings.Contains(server, "=") {
		sysProxyPlain = server
		return
	}
	parts := map[string]string{}
	for _, seg := range strings.Split(server, ";") {
		seg = strings.TrimSpace(seg)
		eq := strings.Index(seg, "=")
		if eq <= 0 {
			continue
		}
		proto := strings.ToLower(strings.TrimSpace(seg[:eq]))
		addr := strings.TrimSpace(seg[eq+1:])
		if addr != "" {
			parts[proto] = addr
		}
	}
	sysProxyMap = parts
}

// systemProxyFor 返回给定请求应使用的系统代理 URL；未启用/无匹配协议时返回 nil。
func systemProxyFor(req *http.Request) *url.URL {
	sysProxyOnce.Do(loadSystemProxy)
	addr := sysProxyPlain
	if addr == "" {
		scheme := strings.ToLower(req.URL.Scheme)
		if v, ok := sysProxyMap[scheme]; ok {
			addr = v
		} else if v, ok := sysProxyMap["http"]; ok && scheme == "https" {
			// 只配了 http 段时，https 也走同一个代理（常见配置）
			addr = v
		}
	}
	if addr == "" {
		return nil
	}
	if !strings.Contains(addr, "://") {
		addr = "http://" + addr
	}
	u, err := url.Parse(addr)
	if err != nil {
		return nil
	}
	return u
}

// systemProxyAvailable 判断系统代理是否已启用（供调用方决定是否值得兜底重试）。
func systemProxyAvailable() bool {
	sysProxyOnce.Do(loadSystemProxy)
	return sysProxyPlain != "" || len(sysProxyMap) > 0
}

// proxyFallbackDo 用「直连 + Windows 系统代理」的客户端重试一次请求。
//
// 返回语义：
//   - (resp, nil)             —— 系统代理重试成功
//   - (nil, errNoSystemProxy) —— 系统代理未启用，没有可用的代理（保持原错误上报）
//   - (nil, err)              —— 代理请求本身失败（err 为具体错误）
//
// timeout 与主客户端保持一致（大文件下载走 10 分钟超时，这里不能缩水）。
func proxyFallbackDo(ctx context.Context, req *http.Request, timeout time.Duration) (*http.Response, error) {
	if !systemProxyAvailable() {
		return nil, errNoSystemProxy
	}
	t := nethealth.Transport()
	t.Proxy = func(r *http.Request) (*url.URL, error) {
		if u := systemProxyFor(r); u != nil {
			return u, nil
		}
		return http.ProxyFromEnvironment(r)
	}
	// 同样要带产品标识：代理兜底是"另起一个客户端"，漏了这层就会出现"直连带 UA、
	// 走代理不带"这种只在部分机器上复现的差异。
	c := &http.Client{Timeout: timeout, Transport: nethealth.WrapTransport(t)}
	return c.Do(req.Clone(ctx))
}

// ProxyFallbackDo 是 proxyFallbackDo 的导出入口：供本包之外（启动器自更新、工具链取包等）
// 在直连失败后用 Windows 系统代理重试一次。语义与内部实现完全一致 —— 系统代理未启用时
// 返回 ErrNoSystemProxy，调用方据此保持上报直连那条错误。
func ProxyFallbackDo(ctx context.Context, req *http.Request, timeout time.Duration) (*http.Response, error) {
	return proxyFallbackDo(ctx, req, timeout)
}
