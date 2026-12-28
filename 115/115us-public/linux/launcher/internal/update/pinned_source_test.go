package update

import (
	"strings"
	"testing"
)

// 唯一源缺省值防漂移（业主 2026-10-07：服务端源固定为 gitgud.io/fuckworld/115 @ main）。
func TestDefaultEndpointIsPinnedMainSource(t *testing.T) {
	const want = "https://gitgud.io/fuckworld/115"
	if DefaultEndpoint != want {
		t.Fatalf("DefaultEndpoint 应为 %q，实际 %q", want, DefaultEndpoint)
	}
	if DefaultBranch != "main" {
		t.Fatalf("DefaultBranch 应为 main，实际 %q", DefaultBranch)
	}
	// 已删除的源不该再出现在缺省值里。
	for _, banned := range []string{"github.com", "RicardoLz", "KinkOwO", "suiyuxuan64-ship-it"} {
		if strings.Contains(DefaultEndpoint, banned) {
			t.Fatalf("缺省源里不该再有已删除的源 %q：%q", banned, DefaultEndpoint)
		}
	}
}

// sameSource 只比地址字符串（忽略大小写与结尾斜杠）：换仓库必须重建基线 —— 不同仓库的
// SHA 不可比。以前那条"同一个仓库改名时基线仍可比"的例外（config.SameUpdateRepo）已随
// "其它源删除"一起删除：它桥接的两个 GitHub 地址现在都是被删掉的源，而换站更是换仓库。
func TestSameSourceIsPlainAddressCompare(t *testing.T) {
	const url = "https://gitgud.io/fuckworld/115"
	const sha = "7ef536d85eaa3746493e5fb9814761e77dd431ce"

	if !sameSource(FollowState{Endpoint: url, Branch: "main", BaselineSHA: sha}, url, "main") {
		t.Fatal("同一个地址的基线必须继续可用")
	}
	if !sameSource(FollowState{Endpoint: url, Branch: "main", BaselineSHA: sha}, url+"/", "main") {
		t.Fatal("结尾斜杠不该影响同源判定")
	}
	if !sameSource(FollowState{Endpoint: "https://GITGUD.IO/FuckWorld/115", BaselineSHA: sha}, url, "main") {
		t.Fatal("大小写不该影响同源判定")
	}
	// 换仓库（含已删除的历史源）一律要求重建基线。
	for _, other := range []string{
		"https://github.com/KinkOwO/115",
		"https://github.com/suiyuxuan64-ship-it/115",
		"https://gitgud.io/yh9/115us-dfolauncher",
	} {
		if sameSource(FollowState{Endpoint: url, BaselineSHA: sha}, other, "main") {
			t.Fatalf("换到另一个仓库必须要求重建基线：%q", other)
		}
		if sameSource(FollowState{Endpoint: other, BaselineSHA: sha}, url, "main") {
			t.Fatalf("反向同样必须要求重建基线：%q", other)
		}
	}
	// 没有基线时照样是"无基线"。
	if sameSource(FollowState{Endpoint: url, BaselineSHA: ""}, url, "main") {
		t.Fatal("没有基线就不该算同源")
	}
}
