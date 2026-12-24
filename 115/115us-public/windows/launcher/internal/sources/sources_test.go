package sources

import (
	"context"
	"errors"
	"fmt"
	"net/http"
	"strings"
	"testing"

	"dfolauncher/internal/logbus"
)

// logText 把日志总线里的行拼成一段可断言的字串。
func logText(b *logbus.Bus) string {
	var sb strings.Builder
	for _, e := range b.Snapshot() {
		fmt.Fprintf(&sb, "%s %s\n", e.Level, e.Text)
	}
	return sb.String()
}

// Resolve：不像 http(s) 地址的源回落到缺省源；合法配置原样保留；分支缺省按缺省值补。
func TestResolve(t *testing.T) {
	def := "https://gitgud.io/fuckworld/115"

	p := Resolve("127.0.0.1:8899", "main", def, "main")
	if p.Repo != def || p.Branch != "main" {
		t.Fatalf("坏源应回落到缺省源，实际 %+v", p)
	}

	// 形态上像 http 地址就照用（以前这条路上根本不校验，凭空收紧会是行为回退）：
	// 单测里的 httptest 替身就是这种形态。
	p = Resolve("http://127.0.0.1:8899", "master", def, "main")
	if p.Repo != "http://127.0.0.1:8899" || p.Branch != "master" {
		t.Fatalf("http 地址不该被改写：%+v", p)
	}

	p = Resolve("https://gitgud.io/yh9/115us-dfolauncher", "master", def, "main")
	if p.Repo != "https://gitgud.io/yh9/115us-dfolauncher" || p.Branch != "master" {
		t.Fatalf("合法配置不该被改写：%+v", p)
	}

	// 分支为空 → 用缺省分支。
	p = Resolve("https://gitgud.io/fuckworld/115", "  ", def, "main")
	if p.Branch != "main" {
		t.Fatalf("空分支应当补缺省分支 main，实际 %+v", p)
	}

	// 结尾斜杠收敛掉（否则同一个源会被拼接成两条不同的 URL）。
	p = Resolve("https://gitgud.io/fuckworld/115/", "main", def, "main")
	if p.Repo != "https://gitgud.io/fuckworld/115" {
		t.Fatalf("结尾斜杠应被收敛，实际 %+v", p)
	}
}

// AsSource：日志与报错里用的是人读的源名，不是整条 URL。
func TestAsSource(t *testing.T) {
	s := AsSource(Endpoint{Repo: "https://gitgud.io/fuckworld/115", Branch: "main"})
	if s.Label != "fuckworld/115" || s.Branch != "main" {
		t.Fatalf("AsSource 不符：%+v", s)
	}
	if s.Repo != "https://gitgud.io/fuckworld/115" {
		t.Fatalf("AsSource 不该改写地址（收敛由 Resolve 负责）：%+v", s)
	}
}

// LogUsed：成功时只有一种说法（"由 <源名>（<URL>）提供"）—— 不再有"已回退备用源"。
func TestLogUsedSingleSourceWording(t *testing.T) {
	log := logbus.New(20)
	LogUsed(log, "依赖清单 tools/manifest.json",
		Source{Repo: "https://gitgud.io/fuckworld/115", Branch: "main", Label: "fuckworld/115"})
	text := logText(log)
	if !strings.Contains(text, "由 fuckworld/115（https://gitgud.io/fuckworld/115）提供") {
		t.Fatalf("日志文案不符：\n%s", text)
	}
	if strings.Contains(text, "回退") || strings.Contains(text, "备用源") {
		t.Fatalf("不该再出现回退/备用源字样：\n%s", text)
	}
}

// SourceError：唯一的失败出口，必须点明**是哪个源、怎么失败的**，并指路怎么改设置。
func TestSourceErrorNamesSourceAndReason(t *testing.T) {
	src := Source{Repo: "https://gitgud.io/fuckworld/115", Branch: "main", Label: "fuckworld/115"}
	raw := errors.New("获取依赖清单失败：HTTP 404（https://x）")
	err := SourceError("依赖清单 tools/manifest.json", NewIssue(src, Classify(raw), raw))
	if err == nil {
		t.Fatal("必须报错")
	}
	msg := err.Error()
	for _, want := range []string{"取不到依赖清单", src.Label, src.Repo, "HTTP 404", "launcher.settings.json", "update 段"} {
		if !strings.Contains(msg, want) {
			t.Fatalf("报错里应当有 %q，实际：\n%s", want, msg)
		}
	}
	if strings.Contains(msg, "备用源") || strings.Contains(msg, "fallback_endpoint") {
		t.Fatalf("报错不该再指路一个不存在的设置项：\n%s", msg)
	}
}

// settingsSection：启动器自更新的东西必须指到 selfupdate 段，别的指 update 段。
func TestSourceErrorSettingsSection(t *testing.T) {
	issue := NewIssue(Source{Repo: "https://gitgud.io/yh9/115us-dfolauncher", Label: "yh9/115us-dfolauncher"},
		KindHTTP, errors.New("HTTP 404"))
	msg := SourceError("启动器更新清单 version.json", issue).Error()
	if !strings.Contains(msg, "selfupdate 段") {
		t.Fatalf("启动器自更新的报错应当指到 selfupdate 段：\n%s", msg)
	}
}

// 限流/被拒两类要给出"重试有没有用"的说明（这是玩家此刻唯一能马上解决 403 的信息）。
func TestSourceErrorRateLimitAndBlockedHints(t *testing.T) {
	src := Source{Repo: "https://gitgud.io/fuckworld/115", Label: "fuckworld/115"}
	rate := SourceError("依赖清单", Issue{Source: src, Kind: KindRateLimit, Err: errors.New("HTTP 403 配额")}).Error()
	if !strings.Contains(rate, "重置") {
		t.Fatalf("限流报错应当说清「等到重置再试」：\n%s", rate)
	}
	blocked := SourceError("依赖清单", Issue{Source: src, Kind: KindBlocked, Err: errors.New("HTTP 403 被拒")}).Error()
	if !strings.Contains(blocked, "重试不会有不同结果") {
		t.Fatalf("被拒报错应当说清「重试没用」：\n%s", blocked)
	}
}

// toolchain.ErrPackageNotInManifest 语义等价于本包的 ErrPackageAbsent（errors.Is 可用）。
func TestClassifyTreatsWrappedAbsentAsContent(t *testing.T) {
	wrapped := fmt.Errorf("%w（发布仓库的依赖清单里没有该包）", ErrPackageAbsent)
	if got := Classify(wrapped); got != KindContent {
		t.Fatalf("应当归类为内容性结论，实际 %q", got)
	}
	if !errors.Is(wrapped, ErrPackageAbsent) {
		t.Fatal("errors.Is 应当命中本包的哨兵值")
	}
}

// Classify 的各类判据（只用于把原因说清楚，不决定任何行为）。
func TestClassify(t *testing.T) {
	cases := []struct {
		err  error
		want string
	}{
		{nil, ""},
		{errors.New("无法连接发布仓库：dial tcp 127.0.0.1:1: connectex: 由于目标计算机积极拒绝"), KindNetwork},
		{fmt.Errorf("获取依赖清单失败：%w", context.DeadlineExceeded), KindNetwork},
		{errors.New("获取依赖清单失败：HTTP 403（https://x/y/-/raw/main/tools/manifest.json）"), KindHTTP},
		{errors.New("依赖清单格式错误：invalid character '<' looking for beginning of value"), KindDecode},
		{errors.New("下载 server-bin 失败：校验失败：文件哈希与清单不符"), KindChecksum},
		{fmt.Errorf("%w：server-bin", ErrPackageAbsent), KindContent},
	}
	for _, c := range cases {
		if got := Classify(c.err); got != c.want {
			t.Errorf("Classify(%v) = %q，期望 %q", c.err, got, c.want)
		}
	}
}

// NewIssue：绝不返回空原因、空类别。
func TestNewIssueNeverEmpty(t *testing.T) {
	iss := NewIssue(Source{Repo: "https://x/y"}, "", nil)
	if iss.Kind == "" || iss.Err == nil {
		t.Fatalf("NewIssue 不该给出空类别/空原因：%+v", iss)
	}
	if iss.Kind != KindUnreachable {
		t.Fatalf("空类别应当按不可用处理，实际 %q", iss.Kind)
	}
}

// 源名（日志里用的那个）：gitgud.io 上不同仓库必须显示成不同的名字。
func TestLabel(t *testing.T) {
	cases := map[string]string{
		"https://gitgud.io/yh9/115us-dfolauncher": "yh9/115us-dfolauncher",
		"https://gitgud.io/fuckworld/115":         "fuckworld/115",
		"http://127.0.0.1:8899":                   "127.0.0.1:8899",
		"":                                        "—",
	}
	for in, want := range cases {
		if got := Label(in); got != want {
			t.Errorf("Label(%q) = %q，期望 %q", in, got, want)
		}
	}
}

// ValidRepoEndpoint：只要求 scheme + host（与 internal/config.httpEndpointOK 同口径）。
func TestValidRepoEndpoint(t *testing.T) {
	for _, ok := range []string{
		"https://gitgud.io/fuckworld/115",
		"http://127.0.0.1:8899",
		"https://gitgud.io/only-owner",
	} {
		if !ValidRepoEndpoint(ok) {
			t.Errorf("%q 应当是合法源地址", ok)
		}
	}
	for _, bad := range []string{"", "127.0.0.1:8899", "ftp://gitgud.io/a/b", "/relative/path"} {
		if ValidRepoEndpoint(bad) {
			t.Errorf("%q 不该被认成合法源地址", bad)
		}
	}
}

// 把 net/http 的常识钉一下：httptest 替身是 http（不是 https），所以地址校验不能要求 https。
var _ = http.StatusOK
