package nethealth

import (
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"
	"time"
)

// 客户端要真能发请求（代理、TLS 配置、传输层组装都跑通）。
func TestClientReachesServer(t *testing.T) {
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		w.WriteHeader(http.StatusOK)
	}))
	defer srv.Close()

	resp, err := Client(5 * time.Second).Get(srv.URL)
	if err != nil {
		t.Fatalf("请求应成功：%v", err)
	}
	_ = resp.Body.Close()
	if resp.StatusCode != http.StatusOK {
		t.Fatalf("状态码应为 200，实际 %d", resp.StatusCode)
	}
}

// 分阶段超时必须都配上：只靠 http.Client.Timeout 兜底的话，
// "连上了但不回响应头" 这种会等满整个请求上限。
func TestTransportStageTimeouts(t *testing.T) {
	tr := Transport()
	if tr.DialContext == nil {
		t.Fatal("应配置 DialContext（连接阶段超时）")
	}
	if tr.TLSHandshakeTimeout != tlsTimeout {
		t.Fatalf("TLSHandshakeTimeout 应为 %s，实际 %s", tlsTimeout, tr.TLSHandshakeTimeout)
	}
	if tr.ResponseHeaderTimeout != headerTimeout {
		t.Fatalf("ResponseHeaderTimeout 应为 %s，实际 %s", headerTimeout, tr.ResponseHeaderTimeout)
	}
	if tr.ExpectContinueTimeout != expectContTimeout {
		t.Fatalf("ExpectContinueTimeout 应为 %s，实际 %s", expectContTimeout, tr.ExpectContinueTimeout)
	}
}

// total 为 0 表示不限总时长（大文件下载），但仍要带统一的传输层。
func TestClientZeroTotalKeepsTransport(t *testing.T) {
	c := Client(0)
	if c.Timeout != 0 {
		t.Fatalf("total=0 应表示不限，实际 %s", c.Timeout)
	}
	if c.Transport == nil {
		t.Fatal("应带统一传输层，而不是退到 http.DefaultTransport")
	}
}

// User-Agent 必须是"认得出产品"的固定形态，且**永远非空**（空 UA 就是 GitHub 那个 403）。
func TestUserAgentIsProductIdentifying(t *testing.T) {
	SetAppVersion("1.2.3")
	// 版本号是包级单例：用完复位成缺省值，免得影响同包其它用例的可读性
	//（它们一律拿 UserAgent() 现算，不写死版本号）。
	t.Cleanup(func() { SetAppVersion("dev") })

	got := UserAgent()
	want := "DFO115US-Launcher/1.2.3 (+" + productURL + ")"
	if got != want {
		t.Fatalf("User-Agent 形态不符：%q，期望 %q", got, want)
	}
	if !strings.Contains(got, productURL) {
		t.Error("应带上仓库地址：出问题时对方能据此找到我们")
	}
	// 2026-10-05 上游改名（suiyuxuan64-ship-it/115 → KinkOwO/115，同一个仓库）：UA 里的仓库
	// 地址必须是新名字 —— 旧地址会 301，而那一跳在 api.github.com 上另算一次配额。
	if productURL != "https://github.com/KinkOwO/115" {
		t.Fatalf("UA 里的仓库地址应是改名后的新地址，实际 %q", productURL)
	}
	if strings.Contains(got, "suiyuxuan64-ship-it") {
		t.Error("UA 里不该再出现改名前的仓库名（那是会 301 的旧地址）")
	}
	if strings.Contains(strings.ToLower(got), "mozilla") || strings.Contains(strings.ToLower(got), "chrome") {
		t.Error("不得伪装成浏览器：那既违反上游条款，也解释不了流量来自谁")
	}
	SetAppVersion("")
	if UserAgent() == "" {
		t.Fatal("设空版本时也必须给出非空 UA（空 UA 会被 GitHub 判 403）")
	}
}

// 每一个经过 nethealth.Client 的请求都必须真的带上产品 UA；
// 调用方自己设了 UA 时不覆盖（例如将来某条路径要带更具体的标识）。
func TestClientSendsProductUserAgent(t *testing.T) {
	var seen []string
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		seen = append(seen, r.Header.Get("User-Agent"))
		w.WriteHeader(http.StatusOK)
	}))
	defer srv.Close()

	c := Client(5 * time.Second)
	resp, err := c.Get(srv.URL)
	if err != nil {
		t.Fatalf("请求应成功：%v", err)
	}
	_ = resp.Body.Close()

	req, err := http.NewRequest(http.MethodGet, srv.URL, nil)
	if err != nil {
		t.Fatal(err)
	}
	req.Header.Set("User-Agent", "custom/9")
	resp2, err := c.Do(req)
	if err != nil {
		t.Fatalf("第二个请求应成功：%v", err)
	}
	_ = resp2.Body.Close()

	if len(seen) != 2 {
		t.Fatalf("应记录 2 个请求，实际 %d 个", len(seen))
	}
	if seen[0] != UserAgent() {
		t.Errorf("默认请求的 User-Agent 应为 %q，实际 %q", UserAgent(), seen[0])
	}
	if seen[0] == "" || strings.Contains(seen[0], "Go-http-client") {
		t.Errorf("不能是空值或 Go 的缺省标识（认不出是谁在打接口）：%q", seen[0])
	}
	if seen[1] != "custom/9" {
		t.Errorf("调用方自己设的 UA 不该被覆盖，实际 %q", seen[1])
	}
}

// 系统代理兜底那条路（proxyFallbackDo）另起一个客户端，所以包装函数必须幂等且容忍 nil。
func TestWrapTransportIsIdempotentAndNilSafe(t *testing.T) {
	if _, ok := WrapTransport(Transport()).(userAgentTransport); !ok {
		t.Fatal("WrapTransport 应返回带 UA 的传输层")
	}
	wrapped := WrapTransport(Transport())
	if again := WrapTransport(wrapped); again != wrapped {
		t.Fatal("重复包装应原样返回，避免层层套娃")
	}
	if WrapTransport(nil) == nil {
		t.Fatal("nil 传输层应退到默认传输层，而不是返回 nil")
	}
}
